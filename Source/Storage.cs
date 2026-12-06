using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ArkModZipUploader;

public sealed class AppSettings
{
    public string DevKitPath { get; set; } = "";
    public string ApiKeyEncrypted { get; set; } = "";
    public string TokenEncrypted { get; set; } = "";
    public string Email { get; set; } = "";
    public string LastZip { get; set; } = "";
    public long LastModId { get; set; }
    public string TermsVersion { get; set; } = "";
    public string TermsEmail { get; set; } = "";
    public Dictionary<long, int> NextVersions { get; set; } = new();
    public UploadOptions? Draft { get; set; }
    public string DraftZipPath { get; set; } = "";
    public long DraftAccountId { get; set; }
}

public static class SecretVault
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ArkModZipUploader.LocalAccount.v1");
    public static string Protect(string value) => string.IsNullOrEmpty(value) ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    public static string Unprotect(string value) => string.IsNullOrEmpty(value) ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), Entropy, DataProtectionScope.CurrentUser));
}

public sealed class AppStore
{
    public string Root { get; }
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public AppStore(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArkModZipUploader");
        Directory.CreateDirectory(Root);
    }
    public AppSettings LoadSettings()
    {
        var file = Path.Combine(Root, "settings.json");
        if (!File.Exists(file)) return new();
        return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), JsonOptions) ?? new();
    }
    public void SaveSettings(AppSettings settings) => WriteAtomic(Path.Combine(Root, "settings.json"), JsonSerializer.Serialize(settings, JsonOptions));
    public UploadCheckpoint? LoadCheckpoint()
    {
        var file = Path.Combine(Root, "pending-upload.dat");
        if (!File.Exists(file)) return null;
        return JsonSerializer.Deserialize<UploadCheckpoint>(SecretVault.Unprotect(File.ReadAllText(file)), JsonOptions);
    }
    public void SaveCheckpoint(UploadCheckpoint value) => WriteAtomic(Path.Combine(Root, "pending-upload.dat"), SecretVault.Protect(JsonSerializer.Serialize(value, JsonOptions)));
    public void ClearCheckpoint() { var file = Path.Combine(Root, "pending-upload.dat"); if (File.Exists(file)) File.Delete(file); }
    public string? ArchiveCheckpoint()
    {
        var current = LoadCheckpoint();
        if (current is null || current.Completed) return null;
        var folder = Path.Combine(Root, "paused-uploads"); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{current.ModId}-{current.FileId}-{Guid.NewGuid():N}.dat");
        File.Move(Path.Combine(Root, "pending-upload.dat"), target);
        Log($"已保留旧包暂停记录：项目 {current.ModId}，文件 {current.FileId}，已确认 {current.NextChunk - 1}/{current.TotalChunks} 块。未修改远程文件。");
        return target;
    }
    public List<(string Path, UploadCheckpoint State)> GetPausedUploads()
    {
        var folder = Path.Combine(Root, "paused-uploads");
        if (!Directory.Exists(folder)) return new();
        return Directory.EnumerateFiles(folder, "*.dat").Select(p => (Path: p, State: JsonSerializer.Deserialize<UploadCheckpoint>(SecretVault.Unprotect(File.ReadAllText(p)), JsonOptions)!)).Where(x => x.State is not null).OrderByDescending(x => x.State.CreatedAt).ToList();
    }
    public void AppendHistory(object value) => File.AppendAllText(Path.Combine(Root, "upload-history.jsonl"), JsonSerializer.Serialize(value) + Environment.NewLine, Encoding.UTF8);
    public void Log(string text)
    {
        var clean = Regex.Replace(text, @"\$2[aby]\$\d\d\$[./A-Za-z0-9]{53}|eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", "<已隐藏>");
        File.AppendAllText(Path.Combine(Root, "uploader.log"), $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} {clean}{Environment.NewLine}", Encoding.UTF8);
    }
    public static void WriteAtomic(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, file, true);
    }
}

public static class DevKitConfiguration
{
    // Only the SDK's game connection is imported. No editor account/session files are read.
    public static string ImportApiKey(string root)
    {
        var file = File.Exists(root) ? root : Path.Combine(root, "Projects", "ShooterGame", "Config", "DefaultGame.ini");
        if (!File.Exists(file)) throw new InvalidOperationException("找不到 DevKit 的 DefaultGame.ini，请选择 ARK DevKit 根目录。");
        bool inSection = false;
        string key = "";
        long gameId = 0;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { inSection = line.Equals("[/Script/cfcore.CFCoreEditorSettings]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSection || line.StartsWith(';')) continue;
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var name = line[..eq].Trim(); var value = line[(eq + 1)..].Trim().Trim('"');
            if (name.Equals("apiKey", StringComparison.OrdinalIgnoreCase)) key = value;
            if (name.Equals("gameId", StringComparison.OrdinalIgnoreCase)) long.TryParse(value, out gameId);
        }
        if (gameId != 83374 || string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("该配置不是有效的 ARK: Survival Ascended DevKit 连接配置。");
        return key;
    }
    public static IEnumerable<string> DiscoverRoots()
    {
        yield return @"F:\ARKDevkit";
        yield return @"E:\ARKdevkit\ARKDevkit";
        var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) yield break;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            string? location = null;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                if (json.RootElement.TryGetProperty("DisplayName", out var name) && name.GetString()?.Contains("ARK", StringComparison.OrdinalIgnoreCase) == true && name.GetString()?.Contains("Dev", StringComparison.OrdinalIgnoreCase) == true)
                    location = json.RootElement.GetProperty("InstallLocation").GetString();
            }
            catch (JsonException) { }
            if (!string.IsNullOrEmpty(location)) yield return location;
        }
    }
}
