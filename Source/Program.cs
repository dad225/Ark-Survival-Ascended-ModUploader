using System.Text.Json;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ArkModZipUploader;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            if (args.Length > 0 && args[0] == "--self-test")
            {
                var file = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "self-test-results.json");
                SelfTests.RunAsync(file).GetAwaiter().GetResult(); return 0;
            }
            if (args.Length > 0 && args[0] == "--diagnose")
            {
                var root = args.Length > 1 ? args[1] : @"F:\ARKDevkit";
                var file = args.Length > 2 ? args[2] : Path.Combine(AppContext.BaseDirectory, "diagnostics.json");
                DiagnosticsAsync(root, file).GetAwaiter().GetResult(); return 0;
            }
            if (args.Length >= 4 && args[0] == "--pack-source")
            {
                var result = SourcePacker.PackAsync(args[1], args[2], args[3], System.IO.Compression.CompressionLevel.Fastest, new InlineProgress<PackProgress>(_ => { }), CancellationToken.None).GetAwaiter().GetResult();
                var json = JsonSerializer.Serialize(result, AppStore.JsonOptions);
                AppStore.WriteAtomic(args.Length > 4 ? args[4] : args[2] + ".pack.json", json); Console.WriteLine(json); return 0;
            }
            if (args.Length > 0 && args[0] == "--preview")
            {
                var output = args[1]; var zip = args.Length > 2 ? args[2] : @"F:\ARKDevkit\ModTools\Output\XADL1-Source.zip";
                var temporary = Path.Combine(Path.GetTempPath(), "ArkModUploaderPreview-" + Guid.NewGuid().ToString("N"));
                using var form = new MainForm(new AppStore(temporary), true);
                if (File.Exists(zip)) form.SetPreviewData(SourceZipInfo.Inspect(zip));
                form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-4000, -4000); form.Show(); Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(output);
                form.Close(); return 0;
            }
            if (args.Length > 1 && args[0] == "--preview-pack")
            {
                using var form = new PackDialog(@"F:\ARKDevkit", "838712", 1843501);
                form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-4000, -4000); form.Show(); Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height)); bitmap.Save(args[1]);
                form.Close(); return 0;
            }
            Application.ThreadException += (_, e) => MessageBox.Show(e.Exception.Message, "操作失败");
            using var instance = new Mutex(true, @"Local\ArkModZipUploader-" + WindowsIdentity.GetCurrent().User!.Value, out var firstInstance);
            if (!firstInstance) { ActivateExistingWindow(); return 0; }
            if (ActivateExistingWindow()) return 0;
            Application.Run(new MainForm(new AppStore(), retryDraft: args.Contains("--retry-draft-upload"))); return 0;
        }
        catch (Exception ex)
        {
            if (args.Length > 0)
            {
                var error = Path.Combine(Path.GetTempPath(), "ArkModZipUploader-error.txt"); File.WriteAllText(error, ex.ToString()); Console.Error.WriteLine(ex); return 1;
            }
            MessageBox.Show(ex.Message, "ARK 模组直传启动失败"); return 1;
        }
    }
    private static bool ActivateExistingWindow()
    {
        var existing = FindWindow(null, "ARK 模组直传 · ZIP Uploader");
        if (existing == IntPtr.Zero) return false;
        ShowWindow(existing, 9); SetForegroundWindow(existing); return true;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    private static async Task DiagnosticsAsync(string root, string output)
    {
        using var client = new CurseForgeClient(DevKitConfiguration.ImportApiKey(root));
        var terms = await client.GetTermsAsync(); var version = await client.GetCookingSdkVersionAsync(); var categories = await client.GetCategoriesAsync(classesOnly: true);
        var result = new { Api = CurseForgeClient.OfficialApi.AbsoluteUri, TermsFetched = !string.IsNullOrWhiteSpace(terms.Body), TermsVersion = terms.Version, SdkVersion = version, ModClasses = categories.Select(c => new { c.Id, c.Name }), NoAccountOrUploadRequests = true };
        AppStore.WriteAtomic(output, JsonSerializer.Serialize(result, AppStore.JsonOptions));
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
