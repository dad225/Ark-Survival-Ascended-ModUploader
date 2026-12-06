using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArkModZipUploader;

internal static class SelfTests
{
    public static async Task RunAsync(string output)
    {
        var root = Path.Combine(Path.GetTempPath(), "ArkModZipUploaderTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var results = new List<object>();
        void Pass(string name) => results.Add(new { Name = name, Passed = true });
        var zipPath = Path.Combine(root, "TestMod-Source.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var text = new StreamWriter(zip.CreateEntry("TestMod.uplugin").Open())) await text.WriteAsync("{\"FileVersion\":3,\"FriendlyName\":\"Test Mod\",\"SDKVersion\":838712,\"CfUgcId\":1843501,\"Plugins\":[{\"Name\":\"XADL3\",\"Enabled\":true}]}");
            using (var cfg = zip.CreateEntry("settings.cfg").Open()) await cfg.WriteAsync(Encoding.Unicode.GetBytes("{\"Version\":3,\"IsCrossPlatform\":false}"));
            using var payload = zip.CreateEntry("Content/fixture.uasset", CompressionLevel.NoCompression).Open();
            await payload.WriteAsync(RandomNumberGenerator.GetBytes(330123));
        }
        var original = await File.ReadAllBytesAsync(zipPath); var time = File.GetLastWriteTimeUtc(zipPath);
        var info = SourceZipInfo.Inspect(zipPath);
        Check(info.LinkedModId == 1843501 && info.SdkVersion == "838712" && info.NextVersion == 4 && !info.CrossPlatform && info.Entries == 3, "Source ZIP metadata");
        Pass("读取官方 ZIP 结构、UTF-16 settings.cfg 和版本号");
        var range = Uploader.ChunkRange(6_078_951_868, 31, 100 * 1024 * 1024);
        Check(range.Offset == 3_145_728_000 && range.Count == 104_857_600, "64-bit chunk offsets");
        var tail = Uploader.ChunkRange(6_078_951_868, 58, 100 * 1024 * 1024);
        Check(tail.Offset + tail.Count == 6_078_951_868, "Last chunk byte boundary");
        Pass("超过 2 GB 和 4 GB 的分块边界、末块长度");
        const string secret = "mock-account-token-never-store-plain";
        var encrypted = SecretVault.Protect(secret);
        Check(!encrypted.Contains(secret) && SecretVault.Unprotect(encrypted) == secret, "DPAPI storage");
        Pass("账号数据使用 Windows 当前用户 DPAPI 加密");

        var options = new UploadOptions(1843501, "TestMod", 4, "修复\n中文更新说明", false, true);
        var server = new FakeServer(original, 64 * 1024) { NetworkFailureOnceAt = 2 };
        using (var api = new CurseForgeClient("mock-client-key", server))
        {
            var terms = await api.GetTermsAsync(); Check(terms.Agree == "I Agree" && terms.Links.Count == 1, "Official consent");
            await api.SendCodeAsync("creator@example.test");
            api.Token = await api.LoginAsync("creator@example.test", 123456);
            var account = await api.GetMeAsync(); var mods = await api.GetMyModsAsync();
            Check(account.Id == 88 && mods.Single().Id == 1843501, "Login and author mods");
            Pass("官方邮箱验证码请求、账号资料和本人项目列表");
            var store = new AppStore(Path.Combine(root, "upload-a"));
            var result = await new Uploader(api, store, 64 * 1024).UploadAsync(info, options, account.Id, new InlineProgress<UploadProgress>(_ => { }), CancellationToken.None);
            Check(result.FileId == 1234567 && !result.Resumed && server.BeginCount == 1 && server.Attempts[2] == 2 && server.ConfirmedBytes.SequenceEqual(original), "Chunk retry and byte identity");
            Check(server.LastFields["filename"] == "TestMod-Source 4.zip" && server.LastFields["changelog"] == options.Changelog && server.LastFields["gameVersionIds"] == "-1" && server.LastFields["isMarkedForManualRelease"] == "true" && server.LastFields["releaseType"] == "Release", "Official wire format");
            var cooking = JsonNode.Parse(server.LastFields["cookingOptions"]);
            Check(cooking?["isSourceFile"]?.GetValue<bool>() == true && cooking["autoCookingType"]!.ToString() == "PCOnly", "PC source cooking flags");
            Check(store.LoadCheckpoint()?.Completed == true, "Confirmed final chunk");
            Pass("源码提交字段与编辑器一致：PC、更新说明、手动发布和上传文件名");
            Pass("网络失败只重试当前分块，所有传输字节与原 ZIP 完全相同");
        }
        var resumeServer = new FakeServer(original, 64 * 1024) { PermissionFailureAt = 2 };
        var resumeStore = new AppStore(Path.Combine(root, "upload-resume"));
        using (var api = new CurseForgeClient("mock-client-key", resumeServer) { Token = "mock-token" })
        {
            try { await new Uploader(api, resumeStore, 64 * 1024).UploadAsync(info, options, 88, new InlineProgress<UploadProgress>(_ => { }), CancellationToken.None); throw new Exception("Expected permission failure"); }
            catch (CurseForgeException ex) { Check(ex.Status == HttpStatusCode.Forbidden, "Permission failure surfaced"); }
        }
        Check(resumeStore.LoadCheckpoint()?.NextChunk == 2, "Checkpoint after first confirmed chunk");
        using (var api = new CurseForgeClient("mock-client-key", resumeServer) { Token = "mock-token" })
        {
            try { await new Uploader(api, resumeStore, 64 * 1024).UploadAsync(info, options, 89, new InlineProgress<UploadProgress>(_ => { }), CancellationToken.None); throw new Exception("Expected different-account guard"); }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains("同一"), "Wrong account cannot resume"); }
            try { await new Uploader(api, resumeStore, 64 * 1024).UploadAsync(info, options with { CrossPlatform = true }, 88, new InlineProgress<UploadProgress>(_ => { }), CancellationToken.None); throw new Exception("Expected different-options guard"); }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains("同一"), "Changed options cannot mix with pending chunks"); }
            Check(resumeServer.BeginCount == 1 && resumeServer.Attempts[2] == 1, "Resume guard sends no remote writes");
        }
        Pass("换账号或改变发布选项时拒绝混用旧上传会话，且不发送远程写入");
        resumeServer.PermissionFailureAt = -1;
        using (var api = new CurseForgeClient("mock-client-key", resumeServer) { Token = "mock-token" })
        {
            var result = await new Uploader(api, new AppStore(resumeStore.Root), 64 * 1024).UploadAsync(info, options, 88, new InlineProgress<UploadProgress>(_ => { }), CancellationToken.None);
            Check(result.Resumed && resumeServer.BeginCount == 1 && resumeServer.Attempts[1] == 1 && resumeServer.ConfirmedBytes.SequenceEqual(original), "Resume without creating a duplicate source file");
        }
        Pass("进程重建后从已确认分块继续，不新建重复文件或重发第一块");
        var crossFields = new UploadOptions(1, "A", 1, "x", true, false).ToFields(99).ToDictionary(x => x.Key, x => x.Value);
        Check(JsonNode.Parse(crossFields["cookingOptions"])!["autoCookingType"]!.ToString() == "All" && crossFields["isMarkedForManualRelease"] == "false", "Cross platform auto publish");
        Pass("跨平台与自动发布字段");
        Check((await File.ReadAllBytesAsync(zipPath)).SequenceEqual(original) && File.GetLastWriteTimeUtc(zipPath) == time, "Original archive not modified");
        Pass("上传及重试全过程不修改、不重新压缩原 ZIP");
        var projectRoot = Path.Combine(root, "mod-project"); Directory.CreateDirectory(Path.Combine(projectRoot, "Content"));
        using (var fixtureZip = ZipFile.OpenRead(zipPath)) fixtureZip.ExtractToDirectory(projectRoot);
        Directory.CreateDirectory(Path.Combine(projectRoot, "Saved")); Directory.CreateDirectory(Path.Combine(projectRoot, "Archive"));
        await File.WriteAllTextAsync(Path.Combine(projectRoot, "Saved", "keep-local.txt"), "keep saved local data");
        await File.WriteAllTextAsync(Path.Combine(projectRoot, "Archive", "keep-old-output.txt"), "keep old archive");
        var beforePack = Directory.EnumerateFiles(projectRoot, "*", SearchOption.AllDirectories).ToDictionary(p => p, p => (Hash: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))), Modified: File.GetLastWriteTimeUtc(p)));
        var packedPath = Path.Combine(root, "packed-source.zip");
        var packResult = await SourcePacker.PackAsync(projectRoot, packedPath, "838712", CompressionLevel.Fastest, new InlineProgress<PackProgress>(_ => { }), CancellationToken.None);
        Check(packResult.Files == 3 && SourceZipInfo.Inspect(packedPath).NextVersion == 4, "Source package can be loaded directly for upload");
        using (var generated = ZipFile.OpenRead(packedPath))
        {
            foreach (var entry in generated.Entries)
            {
                if (entry.Name.EndsWith(".uplugin"))
                {
                    using var text = new StreamReader(entry.Open()); var desc = JsonNode.Parse(await text.ReadToEndAsync());
                    Check(desc?["SDKVersion"]?.GetValue<long>() == 838712 && desc["Plugins"]?[0]?["Name"]?.ToString() == "XADL3", "SDK metadata and XADL3 dependency preserved");
                }
                else
                {
                    using var memory = new MemoryStream(); using var packed = entry.Open(); await packed.CopyToAsync(memory);
                    Check(memory.ToArray().SequenceEqual(await File.ReadAllBytesAsync(Path.Combine(projectRoot, entry.FullName.Replace('/', Path.DirectorySeparatorChar)))), "Pack payload byte identity");
                }
            }
        }
        Check(beforePack.All(p => p.Value.Hash == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key))) && p.Value.Modified == File.GetLastWriteTimeUtc(p.Key)), "Packing does not touch source files, Saved or Archive");
        Pass("从工程生成可直传源码 ZIP，保留资源字节、依赖及配置，不修改原工程");
        try { await SourcePacker.PackAsync(projectRoot, Path.Combine(projectRoot, "recursive.zip"), "838712", CompressionLevel.Fastest, new InlineProgress<PackProgress>(_ => { }), CancellationToken.None); throw new Exception("Expected recursive output guard"); }
        catch (InvalidOperationException ex) { Check(ex.Message.Contains("目录之外"), "Cannot package output into itself"); }
        Pass("拒绝把输出 ZIP 放进工程自身");
        using (var cancelled = new CancellationTokenSource())
        {
            var cancelledPath = Path.Combine(root, "cancelled-source.zip");
            try { await SourcePacker.PackAsync(projectRoot, cancelledPath, "838712", CompressionLevel.Fastest, new InlineProgress<PackProgress>(p => { if (p.Bytes > 0) cancelled.Cancel(); }), cancelled.Token); throw new Exception("Expected pack cancellation"); }
            catch (OperationCanceledException) { }
            Check(!File.Exists(cancelledPath) && !Directory.EnumerateFiles(root, "*.partial-*").Any(), "Cancelled package is not committed");
        }
        Pass("取消打包只清理本次临时包，保留原 ZIP 与工程");
        var contentFile = Path.Combine(projectRoot, "Content", "fixture.uasset"); var changedPath = Path.Combine(root, "changed-source.zip");
        try
        {
            await SourcePacker.PackAsync(projectRoot, changedPath, "838712", CompressionLevel.Fastest, new InlineProgress<PackProgress>(p => { if (p.Files == p.TotalFiles) File.AppendAllText(contentFile, "simulated external edit"); }), CancellationToken.None);
            throw new Exception("Expected source edit detection");
        }
        catch (IOException ex) { Check(ex.Message.Contains("工程文件"), "Detect source changes while packaging"); }
        Check(!File.Exists(changedPath), "No inconsistent package committed");
        Pass("打包期间文件被外部修改时拒绝生成不一致源码包");
        var pausedState = resumeStore.LoadCheckpoint()!; pausedState.Completed = false; pausedState.NextChunk = 2; resumeStore.SaveCheckpoint(pausedState);
        var archived = resumeStore.ArchiveCheckpoint();
        Check(archived is not null && File.Exists(archived) && resumeStore.LoadCheckpoint() is null, "Archive old upload before using a new package");
        var restored = resumeStore.GetPausedUploads().Single().State;
        Check(restored.FileId == pausedState.FileId && restored.Options == options && !File.ReadAllText(archived!).Contains("mock-upload-session"), "Encrypted pause history can restore original metadata");
        Pass("新源码包与旧会话分离，旧分块和参数加密保留并可恢复");
        AppStore.WriteAtomic(output, JsonSerializer.Serialize(new { Passed = results.Count, Failed = 0, Tests = results, EvidenceDirectory = root, RemoteUploadsPerformed = false }, AppStore.JsonOptions));
        Console.WriteLine($"PASS {results.Count} meaningful checks. Results: {output}");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Self-test failed: " + message); }

    private sealed class FakeServer(byte[] archive, int chunkSize) : HttpMessageHandler
    {
        public int BeginCount;
        public int NetworkFailureOnceAt = -1;
        public int PermissionFailureAt = -1;
        public Dictionary<int, int> Attempts { get; } = new();
        public Dictionary<string, string> LastFields { get; } = new();
        public List<byte> ConfirmedBytes { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Check(req.Headers.GetValues("x-api-key").Single() == "mock-client-key", "Client API key header");
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/v1/auth/terms") return Ok(new { updateDate = "2022-12-08", content = new { plainText = "Official terms", buttons = new { agree = new { text = "I Agree" }, disagree = new { text = "I Disagree" } }, links = new { terms = new { text = "Terms", url = "https://legal.overwolf.com/terms" } } } });
            if (path == "/v1/auth/passwordless/init") { var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct)); Check(body?["email"]?.ToString() == "creator@example.test", "OTP email field"); return Ok(true); }
            if (path == "/v1/auth/passwordless/token") { var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct)); Check(body?["otp"]?.GetValue<int>() == 123456, "Integer OTP"); return Ok(new { token = "mock-token" }); }
            if (path == "/v1/cooking/sdk-version") return Ok(new { build = "838712" });
            Check(req.Headers.Authorization?.Scheme == "Bearer" && req.Headers.Authorization.Parameter == "mock-token", "Own account bearer token");
            if (path == "/v1/users/me") return Ok(new { id = 88L, displayName = "Creator", email = "creator@example.test" });
            if (path == "/v1/users/me/mods") return Ok(new[] { new { id = 1843501L, gameId = 83374, name = "Test", slug = "test" } });
            if (path == "/v2/mods/1843501/files/chunked-upload")
            {
                Check(req.Method == HttpMethod.Post, "Chunked init method"); BeginCount++;
                Check(req.Content!.Headers.ContentType?.MediaType == "application/x-www-form-urlencoded", "Official SDK URL-encoded session metadata, not multipart");
                foreach (var pair in (await req.Content.ReadAsStringAsync(ct)).Split('&'))
                {
                    var parts = pair.Split('=', 2);
                    LastFields[WebUtility.UrlDecode(parts[0])] = WebUtility.UrlDecode(parts.Length > 1 ? parts[1] : "");
                }
                Check(long.Parse(LastFields["fileLength"]) == archive.LongLength, "Actual long file length");
                return Ok(new { uploadId = "mock-upload-session", fileId = 1234567L, fileName = LastFields["filename"], directory = "test" });
            }
            if (path == "/v1/uploads/chunked-upload")
            {
                Check(req.RequestUri.Host == "chunk-uploads.curseforge.com", "Official dedicated chunk host");
                var form = (MultipartFormDataContent)req.Content!;
                var fields = new Dictionary<string, string>(); byte[]? bytes = null;
                foreach (var part in form) { var name = part.Headers.ContentDisposition!.Name!.Trim('"'); if (name == "file") bytes = await part.ReadAsByteArrayAsync(ct); else fields[name] = await part.ReadAsStringAsync(ct); }
                var index = int.Parse(fields["chunkIndex"]); var total = (archive.Length + chunkSize - 1) / chunkSize;
                Check(fields["chunkedUploadId"] == "mock-upload-session" && int.Parse(fields["totalChunks"]) == total, "Chunk metadata");
                Attempts[index] = Attempts.GetValueOrDefault(index) + 1;
                if (index == NetworkFailureOnceAt && Attempts[index] == 1) throw new HttpRequestException("Simulated interrupted connection");
                if (index == PermissionFailureAt) return new(HttpStatusCode.Forbidden) { Content = new StringContent("{\"errorCode\":1105,\"message\":\"permission denied\"}") };
                var (offset, count) = Uploader.ChunkRange(archive.Length, index, chunkSize);
                Check(bytes is not null && bytes.AsSpan().SequenceEqual(archive.AsSpan((int)offset, (int)count)), "Chunk byte range");
                Check(ConfirmedBytes.Count == offset, "One-based sequential chunks"); ConfirmedBytes.AddRange(bytes!);
                return Ok(true);
            }
            throw new Exception("Unexpected remote request in test: " + path);
        }
        private static HttpResponseMessage Ok(object data) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json") };
    }
}
