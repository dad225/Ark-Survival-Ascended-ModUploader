using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ArkModZipUploader;

public sealed record PackProgress(long Bytes, long TotalBytes, int Files, int TotalFiles, string CurrentFile);
public sealed record PackResult(string Path, int Files, long SourceBytes, long ZipBytes, double Seconds, string SdkVersion);
internal sealed record SourceFile(string Path, string Relative, long Length, DateTime LastWriteUtc);

public static class SourcePacker
{
    public static string? FindSdkVersion(string? devKitRoot)
    {
        if (string.IsNullOrEmpty(devKitRoot)) return null;
        var logs = System.IO.Path.Combine(devKitRoot, "Projects", "ShooterGame", "Saved", "Logs");
        if (!Directory.Exists(logs)) return null;
        foreach (var file in new DirectoryInfo(logs).EnumerateFiles("ShooterGame*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(5))
        {
            // Read only the recent tail; do not load credentials or account state.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            stream.Position = Math.Max(0, stream.Length - 2 * 1024 * 1024);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var matches = Regex.Matches(reader.ReadToEnd(), "SDKVersion[=\\\\\" ]+([0-9]{5,12})");
            if (matches.Count > 0) return matches[^1].Groups[1].Value;
        }
        return null;
    }
    public static List<string> DiscoverModDirectories(string? devKitRoot)
    {
        if (string.IsNullOrEmpty(devKitRoot)) return new();
        var mods = System.IO.Path.Combine(devKitRoot, "Projects", "ShooterGame", "Mods");
        if (!Directory.Exists(mods)) return new();
        return Directory.EnumerateDirectories(mods).Where(d => !new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint) && Directory.EnumerateFiles(d, "*.uplugin", SearchOption.TopDirectoryOnly).Any()).OrderBy(d => d).ToList();
    }
    public static async Task<PackResult> PackAsync(string modDirectory, string outputPath, string sdkVersion, CompressionLevel compression, IProgress<PackProgress> progress, CancellationToken ct)
    {
        if (!Regex.IsMatch(sdkVersion, @"^\d{5,12}$")) throw new InvalidOperationException("请填写实际 DevKit SDK 版本号。");
        var root = System.IO.Path.GetFullPath(modDirectory).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        var output = System.IO.Path.GetFullPath(outputPath);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("所选模组目录不存在。");
        if (new DirectoryInfo(root).Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException("请选择实际模组目录，不能使用目录链接。");
        if (output.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("输出 ZIP 请选择模组工程目录之外，避免把压缩包再次包进自身。");
        if (File.Exists(output)) throw new IOException("输出文件已存在，请使用新文件名；现有源码 ZIP 会保留。");
        var descriptors = Directory.EnumerateFiles(root, "*.uplugin", SearchOption.TopDirectoryOnly).ToList();
        if (descriptors.Count != 1 || !Directory.Exists(System.IO.Path.Combine(root, "Content"))) throw new InvalidDataException("请选择同时包含唯一 .uplugin 与 Content 文件夹的模组根目录。");
        var files = CaptureFiles(root, ct);
        var total = files.Sum(f => f.Length);
        if (!files.Any(f => f.Relative.StartsWith("Content/", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("模组 Content 目录内没有可打包的文件。");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output)!);
        var partial = output + ".partial-" + Guid.NewGuid().ToString("N");
        var watch = Stopwatch.StartNew();
        long copied = 0; int completed = 0;
        progress.Report(new(0, total, 0, files.Count, "扫描工程完成"));
        try
        {
            await using (var destination = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
            {
                using var zip = new ZipArchive(destination, ZipArchiveMode.Create, true, Encoding.UTF8);
                var buffer = new byte[1024 * 1024];
                var lastUpdate = Stopwatch.StartNew();
                foreach (var item in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = new FileInfo(item.Path);
                    if (before.Length != item.Length || before.LastWriteTimeUtc != item.LastWriteUtc) throw new IOException($"打包期间文件发生变化，请保存工程后重新打包：{item.Relative}");
                    await using var input = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    var entry = zip.CreateEntry(item.Relative, compression);
                    var date = new DateTimeOffset(item.LastWriteUtc, TimeSpan.Zero);
                    if (date.Year is >= 1980 and <= 2107) entry.LastWriteTime = date;
                    await using var target = entry.Open();
                    if (item.Path.Equals(descriptors[0], StringComparison.OrdinalIgnoreCase))
                    {
                        using var reader = new StreamReader(input, Encoding.UTF8, true, leaveOpen: true);
                        var descriptor = JsonNode.Parse(await reader.ReadToEndAsync(ct))?.AsObject() ?? throw new InvalidDataException(".uplugin 不是有效 JSON。");
                        descriptor["SDKVersion"] = long.Parse(sdkVersion);
                        using var writer = new StreamWriter(target, new UTF8Encoding(false), leaveOpen: true);
                        await writer.WriteAsync(descriptor.ToJsonString(AppStore.JsonOptions).AsMemory(), ct);
                        await writer.FlushAsync(ct);
                        copied += item.Length;
                    }
                    else
                    {
                        long count = 0;
                        while (true)
                        {
                            var read = await input.ReadAsync(buffer, ct);
                            if (read == 0) break;
                            await target.WriteAsync(buffer.AsMemory(0, read), ct);
                            count += read; copied += read;
                            if (lastUpdate.ElapsedMilliseconds > 150) { progress.Report(new(copied, total, completed, files.Count, item.Relative)); lastUpdate.Restart(); }
                        }
                        if (count != item.Length) throw new IOException($"文件在读取期间变化：{item.Relative}");
                    }
                    completed++;
                    if (lastUpdate.ElapsedMilliseconds > 150 || completed == files.Count) { progress.Report(new(copied, total, completed, files.Count, item.Relative)); lastUpdate.Restart(); }
                }
            }
            ct.ThrowIfCancellationRequested();
            var after = CaptureFiles(root, ct);
            if (!files.SequenceEqual(after)) throw new IOException("打包期间工程文件有增删或修改。已保留原工程，请保存修改后重新打包。");
            var info = SourceZipInfo.Inspect(partial);
            if (info.SdkVersion != sdkVersion || info.Entries != files.Count) throw new InvalidDataException("生成的源码 ZIP 校验未通过。");
            ct.ThrowIfCancellationRequested();
            File.Move(partial, output);
            return new(output, files.Count, total, new FileInfo(output).Length, watch.Elapsed.TotalSeconds, sdkVersion);
        }
        finally
        {
            // This exact, uniquely named temporary file was created by this operation.
            if (File.Exists(partial)) File.Delete(partial);
        }
    }
    private static List<SourceFile> CaptureFiles(string root, CancellationToken ct)
    {
        var files = new List<SourceFile>(); var directories = new Stack<string>(); directories.Push(root);
        while (directories.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = directories.Pop();
            foreach (var path in Directory.EnumerateFileSystemEntries(dir))
            {
                var relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
                if (relative.Equals("Saved", StringComparison.OrdinalIgnoreCase) || relative.Equals("Archive", StringComparison.OrdinalIgnoreCase)) continue;
                var attr = File.GetAttributes(path);
                if (attr.HasFlag(FileAttributes.ReparsePoint)) throw new IOException($"工程包含目录或文件链接，请先处理后打包：{relative}");
                if (attr.HasFlag(FileAttributes.Directory)) directories.Push(path);
                else { var f = new FileInfo(path); files.Add(new(f.FullName, relative, f.Length, f.LastWriteTimeUtc)); }
            }
        }
        return files.OrderBy(f => f.Relative, StringComparer.Ordinal).ToList();
    }
}
