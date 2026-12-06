using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace ArkModZipUploader;

public sealed class CurseForgeException : Exception
{
    public HttpStatusCode Status { get; }
    public int ErrorCode { get; }
    public bool NeedsLogin => Status == HttpStatusCode.Unauthorized || ErrorCode == 1005;
    public CurseForgeException(HttpStatusCode status, int code, string description) : base($"{description}  [HTTP {(int)status}, API {code}]") { Status = status; ErrorCode = code; }
}

public sealed class CurseForgeClient : IDisposable
{
    public const long GameId = 83374;
    public static readonly Uri OfficialApi = new("https://83374.api.curseforge.com/");
    public static readonly Uri OfficialChunks = new("https://chunk-uploads.curseforge.com/");
    private readonly HttpClient http;
    private readonly string apiKey;
    private readonly Uri apiBase;
    private readonly Uri chunkBase;
    public string Token { get; set; } = "";
    public CurseForgeClient(string key, HttpMessageHandler? handler = null, Uri? api = null, Uri? chunks = null)
    {
        apiKey = key;
        apiBase = api ?? OfficialApi; chunkBase = chunks ?? OfficialChunks;
        http = handler is null ? new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) : new HttpClient(handler, false);
        http.Timeout = Timeout.InfiniteTimeSpan;
    }
    public void Dispose() => http.Dispose();
    private HttpRequestMessage Request(HttpMethod method, string path, bool authenticated, bool chunk = false)
    {
        if (authenticated && string.IsNullOrWhiteSpace(Token)) throw new InvalidOperationException("请先登录自己的 CurseForge 账号。");
        var req = new HttpRequestMessage(method, new Uri(chunk ? chunkBase : apiBase, path.TrimStart('/')));
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.UserAgent.ParseAdd("ArkModZipUploader/1.0");
        req.Headers.TryAddWithoutValidation("x-platform", "windows");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (authenticated) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return req;
    }
    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct, TimeSpan? timeout = null)
    {
        using (request)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var text = await response.Content.ReadAsStringAsync(deadline.Token);
            JsonNode? json = null;
            if (!string.IsNullOrWhiteSpace(text)) { try { json = JsonNode.Parse(text); } catch (System.Text.Json.JsonException) { } }
            if (!response.IsSuccessStatusCode)
            {
                var error = json is JsonObject root && root["error"] is JsonObject nested ? nested : null;
                var code = ReadInt(json is JsonObject objectRoot ? objectRoot["errorCode"] ?? error?["code"] ?? error?["errorCode"] : null);
                var message = json is JsonObject errorRoot ? errorRoot["errorMessage"]?.ToString() ?? errorRoot["message"]?.ToString() ?? errorRoot["description"]?.ToString() ?? error?["description"]?.ToString() ?? error?["message"]?.ToString() ?? "CurseForge 请求失败" : "CurseForge 请求失败";
                if (response.StatusCode == HttpStatusCode.Unauthorized) message = "登录已过期，请重新登录";
                if (response.StatusCode == HttpStatusCode.Forbidden && code == 0) message = "CurseForge 拒绝访问，请检查账号项目权限及连接配置";
                throw new CurseForgeException(response.StatusCode, code, message);
            }
            if (json is null && !string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("CurseForge 返回了无法识别的响应。");
            return json is JsonObject obj && obj.ContainsKey("data") ? obj["data"]?.DeepClone() : json;
        }
    }
    private static int ReadInt(JsonNode? node) => int.TryParse(node?.ToString(), out var n) ? n : 0;
    public async Task<Terms> GetTermsAsync(CancellationToken ct = default)
    {
        var data = await SendAsync(Request(HttpMethod.Get, "/v1/auth/terms?lang=en", false), ct) ?? throw new InvalidDataException("条款响应为空。");
        var content = data["content"] ?? throw new InvalidDataException("缺少官方条款正文。");
        var links = new List<(string, string)>();
        foreach (var item in content["links"]?.AsObject() ?? new JsonObject())
        {
            if (item.Value?["url"]?.GetValue<string>() is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https")
                links.Add((item.Value?["text"]?.ToString() ?? item.Key, url));
        }
        return new(data["updateDate"]?.ToString() ?? "", content["plainText"]?.ToString() ?? throw new InvalidDataException("条款正文为空。"), content["buttons"]?["agree"]?["text"]?.ToString() ?? "I Agree", content["buttons"]?["disagree"]?["text"]?.ToString() ?? "I Disagree", links);
    }
    public Task<JsonNode?> SendCodeAsync(string email, CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, "/v1/auth/passwordless/init", false);
        req.Content = JsonContent.Create(new { email });
        return SendAsync(req, ct);
    }
    public async Task<string> LoginAsync(string email, int otp, CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, "/v1/auth/passwordless/token", false);
        req.Content = JsonContent.Create(new { email, otp });
        var data = await SendAsync(req, ct);
        return data?["token"]?.GetValue<string>() is { Length: > 0 } token ? token : throw new InvalidDataException("登录响应没有账号令牌。");
    }
    public async Task<Account> GetMeAsync(CancellationToken ct = default)
    {
        var data = await SendAsync(Request(HttpMethod.Get, "/v1/users/me", true), ct) ?? throw new InvalidDataException("个人资料为空。");
        return new(data["id"]!.GetValue<long>(), data["displayName"]?.ToString() ?? data["username"]?.ToString() ?? "CurseForge 用户", data["email"]?.ToString() ?? "");
    }
    public async Task<List<ModProject>> GetMyModsAsync(CancellationToken ct = default)
    {
        var data = await SendAsync(Request(HttpMethod.Get, "/v1/users/me/mods", true), ct);
        var list = data is JsonArray array ? array : data?["mods"]?.AsArray() ?? throw new InvalidDataException("模组列表响应格式不正确。");
        return list.OfType<JsonObject>().Where(d => d["gameId"] is null || d["gameId"]!.GetValue<long>() == GameId)
            .Select(d => new ModProject(d["id"]!.GetValue<long>(), d["name"]?.ToString() ?? "未命名", d["slug"]?.ToString() ?? "", d)).OrderBy(m => m.Name).ToList();
    }
    public async Task<string> GetCookingSdkVersionAsync(CancellationToken ct = default)
    {
        var data = await SendAsync(Request(HttpMethod.Get, "/v1/cooking/sdk-version", false), ct);
        return data?["build"]?.ToString() ?? throw new InvalidDataException("缺少云构建版本。");
    }
    public async Task<List<Category>> GetCategoriesAsync(long? classId = null, bool classesOnly = false, CancellationToken ct = default)
    {
        var route = $"/v1/categories?gameId={GameId}&classesOnly={classesOnly.ToString().ToLowerInvariant()}" + (classId is null ? "" : $"&classId={classId}");
        var data = await SendAsync(Request(HttpMethod.Get, route, false), ct);
        return data?.AsArray().OfType<JsonObject>().Select(d => new Category(d["id"]!.GetValue<long>(), d["name"]!.ToString(), d["isClass"]?.GetValue<bool>() ?? false, d["classId"]?.GetValue<long>())).ToList() ?? new();
    }
    public async Task<JsonObject> CreateModAsync(long classId, string name, string summary, string description, long primaryCategory, IEnumerable<long> categories, bool experimental, string avatarPath, CancellationToken ct)
    {
        var req = Request(HttpMethod.Post, "/v2/mods", true);
        var form = MetadataForm(classId, name, summary, description, primaryCategory, categories, experimental);
        var image = new StreamContent(File.OpenRead(avatarPath));
        image.Headers.ContentType = new MediaTypeHeaderValue(avatarPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
        form.Add(image, "file", Path.GetFileName(avatarPath)); req.Content = form;
        return (await SendAsync(req, ct, TimeSpan.FromMinutes(3)))?.AsObject() ?? throw new InvalidDataException("新项目响应为空。");
    }
    public async Task<string> GetDescriptionAsync(long id, CancellationToken ct = default)
    {
        var data = await SendAsync(Request(HttpMethod.Get, $"/v1/mods/{id}/description?markupType=PlainText", false), ct);
        return data?.ToString() ?? "";
    }
    public async Task<JsonObject> UpdateModAsync(long id, long classId, string name, string summary, string description, long primaryCategory, IEnumerable<long> categories, bool experimental, string? avatarPath, CancellationToken ct)
    {
        var req = Request(HttpMethod.Put, $"/v2/mods/{id}", true);
        var form = MetadataForm(classId, name, summary, description, primaryCategory, categories, experimental);
        if (!string.IsNullOrEmpty(avatarPath)) form.Add(new StreamContent(File.OpenRead(avatarPath)), "file", Path.GetFileName(avatarPath));
        req.Content = form;
        return (await SendAsync(req, ct, TimeSpan.FromMinutes(3)))?.AsObject() ?? throw new InvalidDataException("更新项目响应为空。");
    }
    private static MultipartFormDataContent MetadataForm(long classId, string name, string summary, string description, long primaryCategory, IEnumerable<long> categories, bool experimental)
    {
        var form = new MultipartFormDataContent();
        foreach (var pair in new Dictionary<string, string> { ["classId"] = classId.ToString(), ["name"] = name, ["summary"] = summary, ["descriptionType"] = "PlainText", ["description"] = description, ["primaryCategoryId"] = primaryCategory.ToString(), ["isExperimental"] = experimental.ToString().ToLowerInvariant() }) AddField(form, pair.Key, pair.Value);
        foreach (var category in categories) AddField(form, "gameCategoryIds", category.ToString());
        return form;
    }
    internal static void AddField(MultipartFormDataContent form, string name, string value) => form.Add(new StringContent(value, Encoding.UTF8), name);
    public async Task<UploadCheckpoint> BeginUploadAsync(UploadOptions options, long length, CancellationToken ct)
    {
        var req = Request(HttpMethod.Post, $"/v2/mods/{options.ModId}/files/chunked-upload", true);
        // Official WWWForm uses URL encoding when it contains no binary fields.
        // This endpoint does not run the multipart file parser used by chunk uploads.
        req.Content = new FormUrlEncodedContent(options.ToFields(length));
        var data = await SendAsync(req, ct) ?? throw new InvalidDataException("上传会话响应为空。");
        var uploadId = data["uploadId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(uploadId)) throw new InvalidDataException("服务器没有返回 uploadId，未开始传输。");
        return new() { UploadId = uploadId, FileId = data["fileId"]!.GetValue<long>(), ModId = options.ModId, FileLength = length, OptionsFingerprint = options.Fingerprint, Options = options };
    }
    public async Task SendChunkAsync(UploadCheckpoint checkpoint, Stream source, long offset, long count, IProgress<long>? progress, CancellationToken ct)
    {
        var req = Request(HttpMethod.Post, "/v1/uploads/chunked-upload", true, true);
        var form = new MultipartFormDataContent();
        AddField(form, "chunkedUploadId", checkpoint.UploadId);
        AddField(form, "chunkIndex", checkpoint.NextChunk.ToString());
        AddField(form, "totalChunks", checkpoint.TotalChunks.ToString());
        var data = new StreamSliceContent(source, offset, count, progress);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(data, "file", "chunk"); req.Content = form;
        var response = await SendAsync(req, ct, TimeSpan.FromMinutes(30));
        if (response is not JsonValue value || !value.TryGetValue<bool>(out var ok) || !ok)
            throw new InvalidDataException("服务器未确认当前分块成功，已保留会话供重试。");
    }
}

internal sealed class StreamSliceContent(Stream source, long offset, long count, IProgress<long>? progress) : HttpContent
{
    protected override bool TryComputeLength(out long length) { length = count; return true; }
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => CopyAsync(stream, CancellationToken.None);
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) => CopyAsync(stream, ct);
    private async Task CopyAsync(Stream target, CancellationToken ct)
    {
        source.Position = offset;
        var buffer = new byte[128 * 1024];
        long sent = 0;
        while (sent < count)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count - sent)), ct);
            if (read == 0) throw new EndOfStreamException("ZIP 在上传期间被截断。");
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            sent += read; progress?.Report(sent);
        }
    }
}
