using System.IO.Compression;
using System.Text.Json.Nodes;

namespace ArkModZipUploader;

internal sealed class PackDialog : Form
{
    private readonly string devKitRoot;
    private readonly ComboBox localMods = Theme.Combo();
    private readonly TextBox directory = Theme.TextBox();
    private readonly TextBox output = Theme.TextBox();
    private readonly TextBox sdk = Theme.TextBox();
    private readonly ComboBox compression = Theme.Combo();
    private readonly FlatButton chooseDirectory = Theme.Button("选择目录");
    private readonly FlatButton chooseOutput = Theme.Button("选择位置");
    private readonly FlatButton pack = Theme.Button("生成源码 ZIP", true);
    private readonly FlatButton cancel = Theme.Button("关闭");
    private readonly Label status = Theme.Label("生成新的源码包，已有 ZIP 和工程文件会保留。", 10, muted: true);
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    private CancellationTokenSource? cancellation;
    public PackResult? Result { get; private set; }
    public PackDialog(string root, string? sdkHint, long? preferredProjectId)
    {
        devKitRoot = root; Text = "从工程打包源码 ZIP"; ClientSize = new Size(760, 620); MinimumSize = new Size(720, 640);
        StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Background; ForeColor = Theme.Text; Font = Theme.Font(); Padding = new Padding(22);
        var stack = Theme.Stack(); stack.Dock = DockStyle.Fill;
        Theme.Row(stack, Theme.Label("从工程生成源码包", 17, true));
        var help = Theme.Label("先在编辑器中保存修改，再打包。生成完成后自动载入上传区，不会自动上传。", 10, muted: true); help.MaximumSize = new Size(680, 0); Theme.Row(stack, help, 50);
        Theme.Row(stack, Theme.Label("本机模组")); Theme.Row(stack, localMods, 42);
        Theme.Row(stack, Theme.Label("模组工程目录")); Theme.Row(stack, InputRow(directory, chooseDirectory), 44);
        Theme.Row(stack, Theme.Label("输出源码 ZIP（使用新文件名）")); Theme.Row(stack, InputRow(output, chooseOutput), 44);
        var options = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, Height = 76, Margin = Padding.Empty };
        options.ColumnStyles.Add(new(SizeType.Percent, 40)); options.ColumnStyles.Add(new(SizeType.Percent, 60));
        var sdkStack = Theme.Stack(); sdkStack.Padding = new Padding(0, 0, 16, 0); Theme.Row(sdkStack, Theme.Label("SDK 版本")); Theme.Row(sdkStack, sdk, 38);
        var compressionStack = Theme.Stack(); Theme.Row(compressionStack, Theme.Label("压缩方式")); Theme.Row(compressionStack, compression, 38);
        options.Controls.Add(sdkStack, 0, 0); options.Controls.Add(compressionStack, 1, 0); Theme.Row(stack, options, 83);
        status.AutoSize = false; status.Dock = DockStyle.Fill; Theme.Row(stack, status, 59); Theme.Row(stack, progress, 20);
        var buttons = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, Height = 48, Margin = new Padding(0, 12, 0, 0) };
        buttons.ColumnStyles.Add(new(SizeType.Percent, 100)); buttons.ColumnStyles.Add(new(SizeType.Absolute, 130)); pack.Dock = cancel.Dock = DockStyle.Fill;
        buttons.Controls.Add(pack, 0, 0); buttons.Controls.Add(cancel, 1, 0); Theme.Row(stack, buttons, 58); Controls.Add(stack);
        sdk.Text = !string.IsNullOrWhiteSpace(sdkHint) ? sdkHint : SourcePacker.FindSdkVersion(root) ?? "";
        compression.Items.AddRange(["快速（推荐）", "更小体积"]); compression.SelectedIndex = 0;
        var available = SourcePacker.DiscoverModDirectories(root);
        localMods.DataSource = available.Select(p => new LocalMod(p)).ToList();
        localMods.SelectedIndexChanged += (_, _) => { if (localMods.SelectedItem is LocalMod mod) SelectDirectory(mod.Path); };
        LocalMod? preferred = null;
        if (preferredProjectId is not null)
        {
            foreach (var entry in localMods.Items.Cast<LocalMod>())
            {
                try { var desc = Directory.EnumerateFiles(entry.Path, "*.uplugin").Single(); if (JsonNode.Parse(File.ReadAllText(desc))?["CfUgcId"]?.GetValue<long>() == preferredProjectId) { preferred = entry; break; } }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException) { }
            }
        }
        if (preferred is not null) localMods.SelectedItem = preferred;
        if (localMods.SelectedItem is LocalMod selected) SelectDirectory(selected.Path);
        chooseDirectory.Click += (_, _) => { using var dialog = new FolderBrowserDialog { Description = "选择包含 .uplugin 和 Content 的模组根目录", UseDescriptionForTitle = true, SelectedPath = directory.Text }; if (dialog.ShowDialog(this) == DialogResult.OK) SelectDirectory(dialog.SelectedPath); };
        chooseOutput.Click += (_, _) => { using var dialog = new SaveFileDialog { Filter = "模组源码 ZIP|*.zip", FileName = System.IO.Path.GetFileName(output.Text), InitialDirectory = System.IO.Path.GetDirectoryName(output.Text), Title = "选择新的源码 ZIP 文件名", OverwritePrompt = true }; if (dialog.ShowDialog(this) == DialogResult.OK) output.Text = dialog.FileName; };
        pack.Click += async (_, _) => await PackAsync();
        cancel.Click += (_, _) => { if (cancellation is not null) cancellation.Cancel(); else Close(); };
        FormClosing += (_, e) => { if (cancellation is not null) { e.Cancel = true; cancellation.Cancel(); } };
    }
    private static Control InputRow(Control input, Control button)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.Percent, 100)); row.ColumnStyles.Add(new(SizeType.Absolute, 115));
        row.Controls.Add(input, 0, 0); button.Dock = DockStyle.Fill; button.AutoSize = false; button.MinimumSize = Size.Empty; button.Margin = new Padding(10, 0, 0, 8); row.Controls.Add(button, 1, 0); return row;
    }
    private void SelectDirectory(string path)
    {
        directory.Text = path;
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        var folder = Directory.Exists(devKitRoot) ? System.IO.Path.Combine(devKitRoot, "ModTools", "Output") : System.IO.Path.Combine(Directory.GetParent(path)?.FullName ?? path, "SourcePackages");
        output.Text = System.IO.Path.Combine(folder, $"{name}-Source-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
    }
    private async Task PackAsync()
    {
        cancellation = new(); Result = null; SetBusy(true); progress.Value = 0;
        var level = compression.SelectedIndex == 1 ? CompressionLevel.Optimal : CompressionLevel.Fastest;
        var sourcePath = directory.Text; var targetPath = output.Text; var sdkVersion = sdk.Text.Trim();
        try
        {
            var updates = new Progress<PackProgress>(p =>
            {
                progress.Value = p.TotalBytes == 0 ? 0 : Math.Clamp((int)(p.Bytes * 1000 / p.TotalBytes), 0, 1000);
                status.Text = $"正在打包 {p.Files:N0}/{p.TotalFiles:N0} 个文件\n{MainForm.FormatBytes(p.Bytes)} / {MainForm.FormatBytes(p.TotalBytes)} · {p.CurrentFile}";
                status.ForeColor = Theme.Text;
            });
            Result = await Task.Run(() => SourcePacker.PackAsync(sourcePath, targetPath, sdkVersion, level, updates, cancellation.Token));
        }
        catch (OperationCanceledException) { status.Text = "已取消打包，原工程和已有源码包均已保留。"; status.ForeColor = Theme.Accent; }
        catch (Exception ex) { status.Text = ex.Message; status.ForeColor = Theme.Accent; }
        finally { cancellation.Dispose(); cancellation = null; SetBusy(false); }
        if (Result is not null) { DialogResult = DialogResult.OK; Close(); }
    }
    private void SetBusy(bool busy)
    {
        localMods.Enabled = directory.Enabled = output.Enabled = sdk.Enabled = compression.Enabled = chooseDirectory.Enabled = chooseOutput.Enabled = pack.Enabled = !busy;
        cancel.Text = busy ? "取消打包" : "关闭";
    }
    private sealed record LocalMod(string Path) { public override string ToString() => System.IO.Path.GetFileName(Path); }
}
