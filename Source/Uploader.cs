using System.Diagnostics;
using System.Net;

namespace ArkModZipUploader;

public sealed class Uploader(CurseForgeClient client, AppStore store, int chunkSize = 100 * 1024 * 1024)
{
    public static (long Offset, long Count) ChunkRange(long length, int index, int size)
    {
        if (length <= 0 || size <= 0 || index < 1) throw new ArgumentOutOfRangeException(nameof(index));
        long offset = checked((long)(index - 1) * size);
        if (offset >= length) throw new ArgumentOutOfRangeException(nameof(index));
        return (offset, Math.Min(size, length - offset));
    }
    public async Task<UploadResult> UploadAsync(SourceZipInfo info, UploadOptions options, long accountId, IProgress<UploadProgress> progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Changelog)) throw new InvalidOperationException("请填写更新说明。");
        if (options.Version < 1 || options.ModId <= 0 || accountId <= 0) throw new InvalidOperationException("模组或账号信息不完整。");
        await using var file = SourceZipInfo.OpenRead(info.Path);
        var current = SourceZipInfo.Inspect(file, info.Path);
        if (current.Length != info.Length || current.ModName != info.ModName || current.SdkVersion != info.SdkVersion) throw new InvalidOperationException("ZIP 已变化，请重新选择文件。");
        progress.Report(new(0, file.Length, 0, 0, 0, "核对 ZIP 指纹…"));
        var hash = await SourceZipInfo.HashAsync(file, ct);
        var checkpoint = store.LoadCheckpoint();
        var resumed = checkpoint is { Completed: false };
        if (resumed)
        {
            if (checkpoint!.AccountId != accountId || checkpoint.ModId != options.ModId || checkpoint.OptionsFingerprint != options.Fingerprint || checkpoint.ContentSha256 != hash || checkpoint.FileLength != file.Length)
                throw new InvalidOperationException("存在另一项未完成上传。请使用原账号、同一 ZIP 和原上传选项继续，或在“上传记录”中明确结束旧会话后重新开始。");
            if (checkpoint.TotalChunks != checked((int)((file.Length + chunkSize - 1) / chunkSize)) || checkpoint.NextChunk < 1 || checkpoint.NextChunk > checkpoint.TotalChunks)
                throw new InvalidDataException("保存的分块会话状态异常，未发送文件。");
            store.Log($"继续上传：项目 {options.ModId}，分块 {checkpoint.NextChunk}/{checkpoint.TotalChunks}。");
        }
        else
        {
            var sdk = await client.GetCookingSdkVersionAsync(ct);
            if (sdk != info.SdkVersion) throw new InvalidOperationException($"源码 SDK {info.SdkVersion} 与当前云构建版本 {sdk} 不一致。请先确认对应 DevKit 与云构建版本。");
            checkpoint = await client.BeginUploadAsync(options, file.Length, ct);
            checkpoint.AccountId = accountId;
            checkpoint.ContentSha256 = hash;
            checkpoint.FilePath = info.Path;
            checkpoint.TotalChunks = checked((int)((file.Length + chunkSize - 1) / chunkSize));
            store.SaveCheckpoint(checkpoint);
            store.Log($"已创建上传会话：项目 {options.ModId}，文件 {checkpoint.FileId}，{checkpoint.TotalChunks} 个分块。");
        }
        var watch = Stopwatch.StartNew();
        long initial = (long)(checkpoint!.NextChunk - 1) * chunkSize;
        while (checkpoint.NextChunk <= checkpoint.TotalChunks)
        {
            ct.ThrowIfCancellationRequested();
            var (offset, count) = ChunkRange(file.Length, checkpoint.NextChunk, chunkSize);
            var index = checkpoint.NextChunk;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (index == checkpoint.TotalChunks) { checkpoint.FinalChunkUncertain = true; store.SaveCheckpoint(checkpoint); }
                    var localProgress = new InlineProgress<long>(sent => progress.Report(new(offset + sent, file.Length, index, checkpoint.TotalChunks, Math.Max(0, offset + sent - initial) / Math.Max(0.1, watch.Elapsed.TotalSeconds), $"上传分块 {index}/{checkpoint.TotalChunks}")));
                    await client.SendChunkAsync(checkpoint, file, offset, count, localProgress, ct);
                    checkpoint.NextChunk++;
                    checkpoint.FinalChunkUncertain = false;
                    checkpoint.Completed = checkpoint.NextChunk > checkpoint.TotalChunks;
                    store.SaveCheckpoint(checkpoint);
                    break;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && attempt < 3 && IsRetryable(ex))
                {
                    store.Log($"分块 {index} 网络错误，重试 {attempt}/2：{ex.Message}");
                    progress.Report(new(offset, file.Length, index, checkpoint.TotalChunks, 0, $"网络中断，重试当前分块（{attempt}/2）…"));
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
                }
            }
        }
        store.AppendHistory(new { CompletedAt = DateTimeOffset.UtcNow, options.ModId, checkpoint.FileId, options.Version, options.CrossPlatform, options.ManualRelease, File = info.Path, Sha256 = hash });
        store.Log($"上传完成：项目 {options.ModId}，源码文件 {checkpoint.FileId}。云构建状态请在项目页面查看。");
        progress.Report(new(file.Length, file.Length, checkpoint.TotalChunks, checkpoint.TotalChunks, 0, "上传完成，已交给 CurseForge 云构建。"));
        return new(checkpoint.FileId, checkpoint.TotalChunks, resumed);
    }
    private static bool IsRetryable(Exception ex) => ex is HttpRequestException or TaskCanceledException || ex is CurseForgeException { Status: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout };
}
internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
