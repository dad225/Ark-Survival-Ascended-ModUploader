using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ArkModZipUploader;

public sealed record ModProject(long Id, string Name, string Slug, JsonObject Data)
{
    public override string ToString() => $"{Name}  ·  {Id}";
    public string WebsiteUrl => Data["links"]?["websiteUrl"]?.GetValue<string>() ?? $"https://www.curseforge.com/ark-survival-ascended/mods/{Slug}";
}
public sealed record Category(long Id, string Name, bool IsClass, long? ClassId)
{
    public override string ToString() => Name;
}
public sealed record Account(long Id, string DisplayName, string Email);
public sealed record Terms(string Version, string Body, string Agree, string Disagree, List<(string Text, string Url)> Links);

public sealed record SourceZipInfo(string Path, string ModName, string FriendlyName, long? LinkedModId, string SdkVersion, int NextVersion, bool CrossPlatform, int Entries, long Length)
{
    public static SourceZipInfo Inspect(string path)
    {
        using var file = OpenRead(path);
        return Inspect(file, path);
    }
    public static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
    public static SourceZipInfo Inspect(Stream stream, string path)
    {
        if (!stream.CanSeek || stream.Length == 0) throw new InvalidDataException("ZIP 文件为空或无法读取。");
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        var descriptors = zip.Entries.Where(e => e.FullName.EndsWith(".uplugin", StringComparison.OrdinalIgnoreCase)).ToList();
        if (descriptors.Count != 1 || descriptors[0].FullName.Replace('\\', '/').Contains('/'))
            throw new InvalidDataException("需要 DevKit 生成的源码 ZIP：根目录应直接包含唯一的 .uplugin 和 Content 文件夹。");
        var descriptor = descriptors[0];
        if (descriptor.Length > 2 * 1024 * 1024) throw new InvalidDataException("模组描述文件异常大。");
        using var reader = new StreamReader(descriptor.Open(), detectEncodingFromByteOrderMarks: true);
        var data = JsonNode.Parse(reader.ReadToEnd())?.AsObject() ?? throw new InvalidDataException("模组描述不是有效 JSON。");
        if (!zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith("Content/", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("ZIP 内没有 Content 内容，不能作为模组源码包上传。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!names.Add(name) || name.StartsWith('/') || name.Split('/').Contains("..")) throw new InvalidDataException("ZIP 中存在重复或异常路径。");
        }
        var sdk = data["SDKVersion"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(sdk)) throw new InvalidDataException("源码包缺少 SDKVersion，请使用 DevKit 生成的 -Source.zip。");
        int version = 1;
        bool cross = data["AutoCookingType"]?.ToString() == "All";
        var settings = zip.GetEntry("settings.cfg");
        if (settings is not null && settings.Length < 1024 * 1024)
        {
            using var settingsStream = settings.Open(); using var memory = new MemoryStream(); settingsStream.CopyTo(memory);
            var bytes = memory.ToArray();
            var encoding = bytes.Length > 1 && (bytes[1] == 0 || bytes[0] == 0xff && bytes[1] == 0xfe) ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8;
            var cfg = JsonNode.Parse(encoding.GetString(bytes).TrimStart('\uFEFF'));
            version = Math.Max(1, (cfg?["Version"]?.GetValue<int>() ?? 0) + 1);
            cross = cfg?["IsCrossPlatform"]?.GetValue<bool>() ?? cross;
        }
        return new(path, System.IO.Path.GetFileNameWithoutExtension(descriptor.FullName), data["FriendlyName"]?.ToString() ?? System.IO.Path.GetFileNameWithoutExtension(descriptor.FullName), data["CfUgcId"]?.GetValue<long>(), sdk, version, cross, zip.Entries.Count, stream.Length);
    }
    public static async Task<string> HashAsync(Stream stream, CancellationToken ct)
    {
        stream.Position = 0;
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }
}

public sealed record UploadOptions(long ModId, string ModName, int Version, string Changelog, bool CrossPlatform, bool ManualRelease, string DisplayName = "")
{
    [JsonIgnore] public string Filename => $"{ModName}-Source {Version}.zip";
    [JsonIgnore] public string Fingerprint => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this))));
    public IEnumerable<KeyValuePair<string, string>> ToFields(long length)
    {
        yield return new("changelogType", "Text");
        yield return new("changelog", Changelog);
        yield return new("filename", Filename);
        if (!string.IsNullOrEmpty(DisplayName)) yield return new("displayName", DisplayName);
        yield return new("releaseType", "Release");
        yield return new("gameVersionIds", "-1");
        yield return new("cookingOptions", JsonSerializer.Serialize(new { isSourceFile = true, autoCookingType = CrossPlatform ? "All" : "PCOnly", cookerVersion = "" }));
        yield return new("fileLength", length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        yield return new("isMarkedForManualRelease", ManualRelease ? "true" : "false");
    }
}

public sealed class UploadCheckpoint
{
    public long AccountId { get; set; }
    public long ModId { get; set; }
    public string FilePath { get; set; } = "";
    public string ContentSha256 { get; set; } = "";
    public string OptionsFingerprint { get; set; } = "";
    public string UploadId { get; set; } = "";
    public long FileId { get; set; }
    public int NextChunk { get; set; } = 1;
    public int TotalChunks { get; set; }
    public long FileLength { get; set; }
    public bool Completed { get; set; }
    public bool FinalChunkUncertain { get; set; }
    public UploadOptions? Options { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
public sealed record UploadProgress(long Sent, long Total, int ChunkIndex, int TotalChunks, double BytesPerSecond, string Message);
public sealed record UploadResult(long FileId, int Chunks, bool Resumed);
