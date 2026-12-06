using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ArkModZipUploader;

internal sealed class MainForm : Form
{
    private readonly AppStore store;
    private readonly AppSettings settings;
    private CurseForgeClient? client;
    private Account? account;
    private SourceZipInfo? source;
    private CancellationTokenSource? uploadCancellation;
    private bool busy;
    private readonly bool preview;
    private bool restoring;
    private readonly TextBox email = Theme.TextBox();
    private readonly TextBox code = Theme.TextBox();
    private readonly CheckBox remember = new() { Text = "记住登录（本机加密）", Checked = true, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 12) };
    private readonly FlatButton sendCode = Theme.Button("发送验证码");
    private readonly FlatButton login = Theme.Button("登录", true);
    private readonly FlatButton signOut = Theme.Button("退出账号");
    private readonly Label accountLabel = Theme.Label("尚未登录", 11, true);
    private readonly Label connectionLabel = Theme.Label("读取连接配置…", 9.5f, muted: true);
    private readonly FlatButton importConfig = Theme.Button("选择 DevKit 配置…");
    private readonly FlatButton refresh = Theme.Button("刷新");
    private readonly FlatButton newMod = Theme.Button("新建项目");
    private readonly FlatButton openMod = Theme.Button("项目页面 ↗");
    private readonly ComboBox mods = Theme.Combo();
    private readonly Label zipLabel = Theme.Label("拖入源码 ZIP，或点击选择文件", 12, true);
    private readonly Label zipDetails = Theme.Label("直接使用 DevKit 生成的 -Source.zip", 9.5f, muted: true);
    private readonly FlatButton chooseZip = Theme.Button("选择 ZIP");
    private readonly FlatButton packSource = Theme.Button("打包源码");
    private readonly RadioButton pc = new() { Text = "PC Only", Checked = true, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 30, 8) };
    private readonly RadioButton cross = new() { Text = "Cross-Platform", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 30, 8) };
    private readonly NumericUpDown version = new() { Minimum = 1, Maximum = 1000000, Value = 1, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Font(), Width = 92 };
    private readonly TextBox changelog = Theme.TextBox(true);
    private readonly RadioButton manual = new() { Text = "审核通过后手动发布", Checked = true, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 4, 30, 4) };
    private readonly RadioButton automatic = new() { Text = "审核通过后自动发布", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 4, 30, 4) };
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Fill, Maximum = 1000, Height = 8, Style = ProgressBarStyle.Continuous };
    private readonly Label status = Theme.Label("选择 ZIP 并登录后即可上传。", 10, muted: true);
    private readonly Label transfer = Theme.Label("", 9, muted: true);
    private readonly FlatButton upload = Theme.Button("上传现成 ZIP", true);
    private readonly FlatButton cancel = Theme.Button("停止上传");
    private readonly FlatButton pending = Theme.Button("上传记录 / 未完成会话");
    private readonly FlatButton logs = Theme.Button("打开日志");
    private readonly Label sdkLabel = Theme.Label("", 9, muted: true);
    private readonly System.Windows.Forms.Timer cooldown = new() { Interval = 1000 };
    private int cooldownSeconds;
    private DateTime lastProgressUi = DateTime.MinValue;
    private readonly ToolTip zipTip = new();

    public MainForm(AppStore appStore, bool isPreview = false, bool retryDraft = false)
    {
        store = appStore; settings = store.LoadSettings(); preview = isPreview;
        Text = "ARK 模组直传 · ZIP Uploader";
        ClientSize = new Size(1240, 900); MinimumSize = new Size(1080, 860); StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Font(); ForeColor = Theme.Text; BackColor = Theme.Background; AutoScaleMode = AutoScaleMode.Dpi;
        BuildLayout(); WireEvents();
        email.Text = settings.Email;
        if (!isPreview) Shown += async (_, _) =>
        {
            await InitializeAsync();
            if (retryDraft && account?.Id == settings.DraftAccountId && source?.Path.Equals(settings.DraftZipPath, StringComparison.OrdinalIgnoreCase) == true && mods.SelectedItem is ModProject selected && selected.Id == settings.Draft?.ModId)
                await StartUploadAsync();
        };
        else { connectionLabel.Text = "连接配置已导入 · 可独立运行"; sdkLabel.Text = "云构建 SDK 838712"; }
        UpdateEnabled();
    }
    private void BuildLayout()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 84, Padding = new Padding(26, 16, 26, 12), BackColor = Theme.Background };
        var title = Theme.Label("ARK 模组直传", 21, true); title.Dock = DockStyle.Top; header.Controls.Add(title);
        var subtitle = Theme.Label("现成 ZIP 直接上传   /   自己的 CurseForge 账号   /   无需启动编辑器", 9.5f, muted: true); subtitle.Dock = DockStyle.Bottom; header.Controls.Add(subtitle);
        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(22, 0, 22, 22), BackColor = Theme.Background };
        body.ColumnStyles.Add(new(SizeType.Absolute, 292)); body.ColumnStyles.Add(new(SizeType.Percent, 100));
        var left = Theme.Stack(); left.Padding = new Padding(0, 0, 16, 0);
        var accountCard = Theme.Card(); var accountStack = Theme.Stack();
        Theme.Row(accountStack, Theme.Label("CurseForge 账号", 13, true));
        Theme.Row(accountStack, accountLabel);
        Theme.Row(accountStack, Theme.Label("账号邮箱", 9.5f, muted: true)); Theme.Row(accountStack, email, 40);
        sendCode.Dock = DockStyle.Fill; Theme.Row(accountStack, sendCode, 44);
        Theme.Row(accountStack, Theme.Label("邮件验证码", 9.5f, muted: true)); code.MaxLength = 10; Theme.Row(accountStack, code, 40);
        Theme.Row(accountStack, remember, 34);
        var loginRow = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, Height = 44, Margin = Padding.Empty };
        loginRow.ColumnStyles.Add(new(SizeType.Percent, 50)); loginRow.ColumnStyles.Add(new(SizeType.Percent, 50)); login.Dock = signOut.Dock = DockStyle.Fill;
        loginRow.Controls.Add(login, 0, 0); loginRow.Controls.Add(signOut, 1, 0); Theme.Row(accountStack, loginRow, 44);
        var help = Theme.Label("使用绑定 CurseForge 账号的 QQ、Gmail 等邮箱，验证码由官方发送。", 9, muted: true); help.MaximumSize = new Size(220, 0); help.AutoSize = true; Theme.Row(accountStack, help);
        accountCard.Controls.Add(accountStack); Theme.Row(left, accountCard);
        var configCard = Theme.Card(); var configStack = Theme.Stack();
        Theme.Row(configStack, Theme.Label("连接", 12, true)); connectionLabel.MaximumSize = new Size(220, 0); Theme.Row(configStack, connectionLabel);
        importConfig.Dock = DockStyle.Fill; Theme.Row(configStack, importConfig, 46); Theme.Row(configStack, sdkLabel);
        var configHelp = Theme.Label("首次导入 DevKit 的官方连接配置。导入后可关闭编辑器，账号在本工具中单独登录。", 9, muted: true); configHelp.MaximumSize = new Size(220, 0); Theme.Row(configStack, configHelp);
        configCard.Controls.Add(configStack); Theme.Row(left, configCard);
        pending.Dock = logs.Dock = DockStyle.Fill; Theme.Row(left, pending, 46); Theme.Row(left, logs, 46);
        var footer = Theme.Label("QQ：1907976915\nQQ交流群：390440289", 9, muted: true); Theme.Row(left, footer);

        var card = Theme.Card(); card.Dock = DockStyle.Fill; card.AutoSize = false; card.AutoScroll = true;
        var stack = Theme.Stack();
        var modHeader = new TableLayoutPanel { ColumnCount = 2, Height = 42, Dock = DockStyle.Top, Margin = Padding.Empty };
        modHeader.ColumnStyles.Add(new(SizeType.Percent, 100)); modHeader.ColumnStyles.Add(new(SizeType.AutoSize));
        modHeader.Controls.Add(Theme.Label("上传到 CurseForge", 15, true), 0, 0);
        var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Right, WrapContents = false, Margin = Padding.Empty };
        tools.Controls.Add(refresh); tools.Controls.Add(newMod); tools.Controls.Add(openMod); modHeader.Controls.Add(tools, 1, 0); Theme.Row(stack, modHeader, 46);
        Theme.Row(stack, mods, 45);
        var drop = new Panel { BackColor = Theme.Input, Dock = DockStyle.Fill, Padding = new Padding(16, 13, 14, 9), AllowDrop = true };
        var dropText = Theme.Stack(); dropText.Dock = DockStyle.Fill; zipLabel.AutoEllipsis = true; zipLabel.AutoSize = false; zipLabel.Dock = DockStyle.Fill;
        Theme.Row(dropText, zipLabel, 34); zipDetails.AutoEllipsis = true; zipDetails.AutoSize = false; zipDetails.Dock = DockStyle.Fill; Theme.Row(dropText, zipDetails, 27);
        var sourceActions = new TableLayoutPanel { Dock = DockStyle.Right, Width = 126, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty };
        sourceActions.RowStyles.Add(new(SizeType.Percent, 50)); sourceActions.RowStyles.Add(new(SizeType.Percent, 50));
        packSource.Primary = true;
        chooseZip.Dock = packSource.Dock = DockStyle.Fill; chooseZip.AutoSize = packSource.AutoSize = false;
        chooseZip.MinimumSize = packSource.MinimumSize = new Size(0, 0); chooseZip.Margin = new Padding(6, 0, 0, 5); packSource.Margin = new Padding(6, 0, 0, 0);
        sourceActions.Controls.Add(chooseZip, 0, 0); sourceActions.Controls.Add(packSource, 0, 1);
        drop.Controls.Add(dropText); drop.Controls.Add(sourceActions); Theme.Row(stack, drop, 94);
        drop.DragEnter += (_, e) => { if (!busy && e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
        drop.DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) await LoadZipAsync(files[0]); };
        var platform = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, Height = 68, Margin = new Padding(0, 10, 0, 8) };
        platform.ColumnStyles.Add(new(SizeType.Percent, 100)); platform.ColumnStyles.Add(new(SizeType.Absolute, 155));
        var platformStack = Theme.Stack(); Theme.Row(platformStack, Theme.Label("目标平台", 9.5f, muted: true));
        var radios = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false, Margin = Padding.Empty }; radios.Controls.Add(pc); radios.Controls.Add(cross); Theme.Row(platformStack, radios);
        var versionStack = Theme.Stack(); Theme.Row(versionStack, Theme.Label("本次上传版本", 9.5f, muted: true)); Theme.Row(versionStack, version, 35);
        platform.Controls.Add(platformStack, 0, 0); platform.Controls.Add(versionStack, 1, 0); Theme.Row(stack, platform, 82);
        Theme.Row(stack, Theme.Label("更新说明  Changelog", 10, true)); changelog.ScrollBars = ScrollBars.Vertical; changelog.AcceptsReturn = true; Theme.Row(stack, changelog, 145);
        Theme.Row(stack, Theme.Label("发布选项", 10, true));
        var release = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Top, WrapContents = false, Margin = new Padding(0, 0, 0, 10) }; release.Controls.Add(manual); release.Controls.Add(automatic); Theme.Row(stack, release, 76);
        status.AutoSize = false; status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.TopLeft; Theme.Row(stack, status, 47);
        Theme.Row(stack, progressBar, 17); transfer.Dock = DockStyle.Fill; transfer.AutoSize = false; Theme.Row(stack, transfer, 32);
        var actions = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, Height = 50, Margin = Padding.Empty };
        actions.ColumnStyles.Add(new(SizeType.Percent, 100)); actions.ColumnStyles.Add(new(SizeType.Absolute, 125)); upload.Dock = cancel.Dock = DockStyle.Fill; cancel.Margin = new Padding(8, 0, 0, 0); upload.Margin = Padding.Empty;
        actions.Controls.Add(upload, 0, 0); actions.Controls.Add(cancel, 1, 0); Theme.Row(stack, actions, 50);
        card.Controls.Add(stack); body.Controls.Add(left, 0, 0); body.Controls.Add(card, 1, 0);
        Controls.Add(body); Controls.Add(header);
    }
    private void WireEvents()
    {
        importConfig.Click += async (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "选择 ARK DevKit 根目录（包含 Engine 和 Projects）", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await GuardAsync(async () => { ImportConnection(dialog.SelectedPath); await RefreshConnectionAsync(); });
        };
        sendCode.Click += async (_, _) => await GuardAsync(SendCodeAsync);
        login.Click += async (_, _) => await GuardAsync(LoginAsync);
        signOut.Click += (_, _) => { if (busy) return; account = null; client!.Token = ""; settings.TokenEncrypted = ""; store.SaveSettings(settings); accountLabel.Text = "尚未登录"; mods.DataSource = null; UpdateEnabled(); };
        refresh.Click += async (_, _) => await GuardAsync(RefreshProjectsAsync);
        newMod.Click += async (_, _) => await GuardAsync(CreateProjectAsync);
        openMod.Click += (_, _) => { if (mods.SelectedItem is ModProject m) Theme.OpenUrl(m.WebsiteUrl); };
        mods.SelectedIndexChanged += (_, _) => { if (!restoring) SetSuggestedVersion(); UpdateEnabled(); };
        chooseZip.Click += async (_, _) => { using var dialog = new OpenFileDialog { Filter = "DevKit 源码 ZIP|*.zip", Title = "选择现成的模组源码 ZIP", InitialDirectory = Path.GetDirectoryName(settings.LastZip) }; if (dialog.ShowDialog(this) == DialogResult.OK) await LoadZipAsync(dialog.FileName); };
        packSource.Click += async (_, _) => await GuardAsync(PackSourceAsync);
        upload.Click += async (_, _) => await StartUploadAsync();
        cancel.Click += (_, _) => uploadCancellation?.Cancel();
        logs.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", store.Root) { UseShellExecute = true });
        pending.Click += async (_, _) => await GuardAsync(ShowPendingAsync);
        cooldown.Tick += (_, _) => { if (--cooldownSeconds <= 0) { cooldown.Stop(); sendCode.Text = "发送验证码"; UpdateEnabled(); } else sendCode.Text = $"{cooldownSeconds} 秒后重发"; };
        FormClosing += (_, e) =>
        {
            if (uploadCancellation is not null)
            {
                if (MessageBox.Show(this, "正在上传，停止并退出？未完成会话会保留。", "退出工具", MessageBoxButtons.YesNo) != DialogResult.Yes) { e.Cancel = true; return; }
                uploadCancellation.Cancel();
            }
            cooldown.Stop();
        };
        FormClosed += (_, _) => { client?.Dispose(); cooldown.Dispose(); zipTip.Dispose(); };
    }
    private async Task InitializeAsync()
    {
        await GuardAsync(async () =>
        {
            if (!string.IsNullOrEmpty(settings.ApiKeyEncrypted)) client = new(SecretVault.Unprotect(settings.ApiKeyEncrypted));
            else
            {
                foreach (var root in DevKitConfiguration.DiscoverRoots().Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try { ImportConnection(root); break; } catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
                }
            }
            if (client is not null) await RefreshConnectionAsync();
            else connectionLabel.Text = "请先导入 DevKit 连接配置。";
            var checkpoint = store.LoadCheckpoint();
            var initialZip = checkpoint is { Completed: false } && File.Exists(checkpoint.FilePath) ? checkpoint.FilePath : settings.LastZip;
            if (string.IsNullOrEmpty(initialZip) && File.Exists(@"F:\ARKDevkit\ModTools\Output\XADL1-Source.zip")) initialZip = @"F:\ARKDevkit\ModTools\Output\XADL1-Source.zip";
            if (File.Exists(initialZip)) await LoadZipCoreAsync(initialZip);
            if (checkpoint is { Completed: false, Options: not null }) RestoreOptions(checkpoint.Options);
            else RestoreSavedDraft();
            if (client is not null && !string.IsNullOrEmpty(settings.TokenEncrypted))
            {
                client.Token = SecretVault.Unprotect(settings.TokenEncrypted);
                try { await CompleteSignInAsync(); }
                catch (CurseForgeException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized) { client.Token = ""; settings.TokenEncrypted = ""; store.SaveSettings(settings); SetStatus("登录已过期，请重新获取邮件验证码。", false); }
            }
        });
    }
    private void ImportConnection(string root)
    {
        var key = DevKitConfiguration.ImportApiKey(root);
        if (account is not null) throw new InvalidOperationException("更换连接配置前请先退出账号。");
        client?.Dispose(); client = new(key);
        settings.DevKitPath = root; settings.ApiKeyEncrypted = SecretVault.Protect(key); store.SaveSettings(settings);
        connectionLabel.Text = "已导入官方连接配置\n可关闭 DevKit 独立使用";
        connectionLabel.ForeColor = Theme.Green;
    }
    private async Task RefreshConnectionAsync()
    {
        connectionLabel.Text = "连接配置已就绪"; connectionLabel.ForeColor = Theme.Green;
        sdkLabel.Text = "云构建 SDK " + await client!.GetCookingSdkVersionAsync();
    }
    private async Task SendCodeAsync()
    {
        if (client is null) throw new InvalidOperationException("请先选择 DevKit 配置。");
        if (!MailAddress.TryCreate(email.Text.Trim(), out var address) || address.Address != email.Text.Trim()) throw new InvalidOperationException("请输入绑定 CurseForge 账号的有效邮箱。");
        var terms = await client.GetTermsAsync();
        if (settings.TermsVersion != terms.Version || !email.Text.Trim().Equals(settings.TermsEmail, StringComparison.OrdinalIgnoreCase))
        {
            using var dialog = new TermsDialog(terms);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            settings.TermsVersion = terms.Version;
            settings.TermsEmail = address.Address;
        }
        await client.SendCodeAsync(address.Address);
        settings.Email = address.Address; store.SaveSettings(settings);
        code.Clear(); code.Focus(); cooldownSeconds = 60; cooldown.Start(); sendCode.Text = "60 秒后重发";
        SetStatus("验证码已由 CurseForge 发送，请查看收件箱和垃圾邮件。", true);
    }
    private async Task LoginAsync()
    {
        if (client is null) throw new InvalidOperationException("请先导入连接配置。");
        if (account is not null) throw new InvalidOperationException("切换账号前请先退出当前账号。");
        if (string.IsNullOrEmpty(settings.Email) || !email.Text.Trim().Equals(settings.Email, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("请先为这个邮箱发送验证码。");
        if (!int.TryParse(code.Text.Trim(), out var otp) || otp < 0) throw new InvalidOperationException("请输入邮件中的数字验证码。");
        var terms = await client.GetTermsAsync();
        if (settings.TermsVersion != terms.Version || !email.Text.Trim().Equals(settings.TermsEmail, StringComparison.OrdinalIgnoreCase)) { using var dialog = new TermsDialog(terms); if (dialog.ShowDialog(this) != DialogResult.OK) return; settings.TermsVersion = terms.Version; settings.TermsEmail = email.Text.Trim(); }
        client.Token = await client.LoginAsync(email.Text.Trim(), otp);
        try { account = await client.GetMeAsync(); }
        catch { client.Token = ""; account = null; throw; }
        settings.TokenEncrypted = remember.Checked ? SecretVault.Protect(client.Token) : "";
        store.SaveSettings(settings); code.Clear();
        store.Log($"账号登录成功（用户 ID {account.Id}），使用本工具独立邮箱登录。");
        accountLabel.Text = account.DisplayName; accountLabel.ForeColor = Theme.Green;
        SetStatus("已登录自己的 CurseForge 账号。", true);
        await RefreshProjectsAsync();
    }
    private async Task CompleteSignInAsync()
    {
        account = await client!.GetMeAsync();
        accountLabel.Text = account.DisplayName; accountLabel.ForeColor = Theme.Green;
        await RefreshProjectsAsync();
    }
    private async Task RefreshProjectsAsync()
    {
        if (account is null) throw new InvalidOperationException("请先登录账号。");
        var list = await client!.GetMyModsAsync();
        store.Log($"读取本人可管理项目成功，共 {list.Count} 个 ARK 项目。");
        var wanted = source?.LinkedModId ?? settings.LastModId;
        restoring = true;
        try { mods.DataSource = list; mods.SelectedItem = list.FirstOrDefault(m => m.Id == wanted) ?? (source?.LinkedModId is null ? list.FirstOrDefault() : null); }
        finally { restoring = false; }
        SetSuggestedVersion();
        var checkpoint = store.LoadCheckpoint();
        if (checkpoint is { Completed: false, Options: not null } && checkpoint.AccountId == account.Id) RestoreOptions(checkpoint.Options);
        else RestoreSavedDraft();
        if (list.Count == 0) SetStatus("当前账号没有可上传的 ARK 模组，可点击“新建项目”。", false);
    }
    private async Task CreateProjectAsync()
    {
        if (account is null || client is null) throw new InvalidOperationException("请先登录。");
        using var dialog = new MetadataDialog(client, initialName: source?.FriendlyName ?? "");
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } meta) return;
        var project = await client.CreateModAsync(meta.ClassId, meta.Name, meta.Summary, meta.Description, meta.PrimaryCategory, meta.Categories, meta.Experimental, meta.Avatar, CancellationToken.None);
        settings.LastModId = project["id"]!.GetValue<long>(); store.SaveSettings(settings);
        await RefreshProjectsAsync();
        if (mods.DataSource is List<ModProject> list) mods.SelectedItem = list.FirstOrDefault(m => m.Id == settings.LastModId);
        SetStatus("项目已创建，可直接上传选中的源码 ZIP。", true);
    }
    private Task LoadZipAsync(string path) => GuardAsync(() => LoadZipCoreAsync(path));
    private async Task PackSourceAsync()
    {
        var previousCross = cross.Checked; var previousManual = manual.Checked; var previousVersion = (int)version.Value;
        var previousModId = (mods.SelectedItem as ModProject)?.Id;
        using var dialog = new PackDialog(settings.DevKitPath, source?.SdkVersion, previousModId);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } result) return;
        // New content needs a new upload session; keep the old session encrypted in history.
        var paused = store.ArchiveCheckpoint();
        await LoadZipCoreAsync(result.Path);
        if ((mods.SelectedItem as ModProject)?.Id == previousModId)
        {
            cross.Checked = previousCross; pc.Checked = !previousCross; manual.Checked = previousManual; automatic.Checked = !previousManual;
            version.Value = Math.Max(version.Value, previousVersion);
        }
        if (account is not null && mods.SelectedItem is ModProject project)
        {
            settings.Draft = new(project.Id, source!.ModName, (int)version.Value, changelog.Text, cross.Checked, manual.Checked);
            settings.DraftZipPath = result.Path; settings.DraftAccountId = account.Id;
        }
        store.SaveSettings(settings);
        upload.Text = "上传新源码 ZIP";
        store.Log($"打包源码完成：{result.Files} 个文件，{result.ZipBytes} 字节，{result.Seconds:0.0} 秒，路径 {result.Path}。工程只读，未启动上传。");
        SetStatus($"源码包已生成并载入：{result.Files:N0} 个文件，{FormatBytes(result.ZipBytes)}。" + (paused is null ? "" : "旧包暂停记录已保留。"), true);
    }
    private async Task LoadZipCoreAsync(string path)
    {
        source = await Task.Run(() => SourceZipInfo.Inspect(path));
        zipLabel.Text = Path.GetFileName(path);
        zipDetails.Text = $"{FormatBytes(source.Length)}  ·  {source.Entries:N0} 个文件  ·  SDK {source.SdkVersion}  ·  关联项目 {source.LinkedModId?.ToString() ?? "未关联"}";
        zipTip.SetToolTip(zipLabel, path); zipTip.SetToolTip(zipDetails, zipDetails.Text);
        pc.Checked = !source.CrossPlatform; cross.Checked = source.CrossPlatform;
        settings.LastZip = path; store.SaveSettings(settings);
        if (mods.DataSource is List<ModProject> list)
        {
            if (source.LinkedModId is long id) mods.SelectedItem = list.FirstOrDefault(m => m.Id == id);
            else
            {
                var matches = list.Where(m => m.Name.Equals(source.ModName, StringComparison.OrdinalIgnoreCase) || m.Name.Equals(source.FriendlyName, StringComparison.OrdinalIgnoreCase)).ToList();
                mods.SelectedItem = matches.Count == 1 ? matches[0] : null;
            }
        }
        SetSuggestedVersion();
        SetStatus("源码 ZIP 已就绪，上传和重试均复用这个文件。", true);
    }
    private void SetSuggestedVersion()
    {
        var suggested = source?.NextVersion ?? 1;
        if (mods.SelectedItem is ModProject project && settings.NextVersions.TryGetValue(project.Id, out var next)) suggested = Math.Max(suggested, next);
        version.Value = Math.Clamp(suggested, 1, (int)version.Maximum);
    }
    private void RestoreOptions(UploadOptions options)
    {
        restoring = true;
        try
        {
            if (mods.DataSource is List<ModProject> list) mods.SelectedItem = list.FirstOrDefault(m => m.Id == options.ModId) ?? mods.SelectedItem;
            version.Value = Math.Clamp(options.Version, 1, (int)version.Maximum);
            changelog.Text = options.Changelog; cross.Checked = options.CrossPlatform; pc.Checked = !options.CrossPlatform;
            manual.Checked = options.ManualRelease; automatic.Checked = !options.ManualRelease;
            upload.Text = "继续上传同一 ZIP";
        }
        finally { restoring = false; }
    }
    private void RestoreSavedDraft()
    {
        if (settings.Draft is { } draft && source?.Path.Equals(settings.DraftZipPath, StringComparison.OrdinalIgnoreCase) == true && (account is null || account.Id == settings.DraftAccountId))
        {
            RestoreOptions(draft);
            upload.Text = "上传现成 ZIP";
        }
    }
    private async Task StartUploadAsync()
    {
        if (busy || client is null || account is null || source is null || mods.SelectedItem is not ModProject project) return;
        if (source.LinkedModId is long linked && linked != project.Id)
        {
            if (MessageBox.Show(this, $"此 ZIP 原关联项目 {linked}，当前目标为 {project.Name}（{project.Id}）。确认改用当前目标上传？原 ZIP 不会被修改。", "更换上传目标", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        }
        var options = new UploadOptions(project.Id, source.ModName, (int)version.Value, changelog.Text, cross.Checked, manual.Checked);
        settings.LastModId = project.Id; settings.Draft = options; settings.DraftZipPath = source.Path; settings.DraftAccountId = account.Id; store.SaveSettings(settings);
        uploadCancellation = new(); busy = true; progressBar.Value = 0; lastProgressUi = DateTime.MinValue; UpdateEnabled();
        try
        {
            var uiProgress = new Progress<UploadProgress>(p =>
            {
                if (DateTime.UtcNow - lastProgressUi < TimeSpan.FromMilliseconds(120) && p.Sent < p.Total && p.BytesPerSecond > 0) return;
                lastProgressUi = DateTime.UtcNow;
                progressBar.Value = p.Total == 0 ? 0 : Math.Clamp((int)(p.Sent * 1000 / p.Total), 0, 1000);
                status.Text = p.Message; status.ForeColor = Theme.Text;
                transfer.Text = $"{FormatBytes(p.Sent)} / {FormatBytes(p.Total)}" + (p.BytesPerSecond > 0 ? $"    {FormatBytes((long)p.BytesPerSecond)}/s    预计 {TimeSpan.FromSeconds(Math.Max(0, p.Total - p.Sent) / p.BytesPerSecond):hh\\:mm\\:ss}" : "");
            });
            var result = await new Uploader(client, store).UploadAsync(source, options, account.Id, uiProgress, uploadCancellation.Token);
            settings.NextVersions[project.Id] = options.Version + 1; settings.Draft = null; settings.DraftZipPath = ""; settings.DraftAccountId = 0; store.SaveSettings(settings);
            SetStatus($"上传成功 · 源码文件 ID {result.FileId}。请到项目页面查看云构建进度。", true);
            upload.Text = "再次上传现成 ZIP";
            SetSuggestedVersion();
        }
        catch (OperationCanceledException) { SetStatus("上传已停止，原 ZIP 与已确认分块均已保留。", false); upload.Text = "继续上传同一 ZIP"; }
        catch (Exception ex)
        {
            ReportError(ex);
            var saved = store.LoadCheckpoint();
            if (saved is { Completed: false }) upload.Text = "重试 / 继续上传";
        }
        finally { uploadCancellation.Dispose(); uploadCancellation = null; busy = false; UpdateEnabled(); }
    }
    private async Task ShowPendingAsync()
    {
        try
        {
            var cp = store.LoadCheckpoint();
            if (cp is null || cp.Completed)
            {
                var paused = store.GetPausedUploads();
                if (paused.Count > 0)
                {
                    using var history = new PausedUploadsDialog(paused);
                    if (history.ShowDialog(this) == DialogResult.OK && history.Selected is { } selected)
                    {
                        if (account?.Id != selected.AccountId) throw new InvalidOperationException("请先登录这条上传记录对应的原账号，再恢复会话。");
                        if (!File.Exists(selected.FilePath)) throw new FileNotFoundException("原 ZIP 不在记录的位置，请先恢复该文件。", selected.FilePath);
                        await LoadZipCoreAsync(selected.FilePath);
                        store.SaveCheckpoint(selected);
                        if (selected.Options is not null) RestoreOptions(selected.Options);
                        SetStatus("已载入原 ZIP 和暂停会话，点击继续上传才会开始传输。", true);
                    }
                    return;
                }
                var last = cp is null ? "暂无未完成会话。" : $"最近成功文件 ID：{cp.FileId}";
                MessageBox.Show(this, last + "\n完整记录保存在日志目录的 upload-history.jsonl。", "上传记录"); return;
            }
            var text = $"项目：{cp.ModId}\n源码文件：{cp.FileId}\n下一分块：{cp.NextChunk}/{cp.TotalChunks}\n文件：{cp.FilePath}\n\n";
            if (cp.FinalChunkUncertain) text += "最后一个分块的结果尚未确认，请先在项目页面检查文件，避免重复创建。\n\n";
            text += "要将当前会话保留到历史暂停记录，并允许重新开始吗？服务器上的文件不会因此删除。";
            if (MessageBox.Show(this, text, "未完成上传", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            { store.ArchiveCheckpoint(); upload.Text = "上传现成 ZIP"; }
        }
        catch (Exception ex) { ReportError(ex); }
    }
    private async Task GuardAsync(Func<Task> work)
    {
        if (busy) return;
        busy = true; UpdateEnabled();
        try { await work(); }
        catch (Exception ex) { ReportError(ex); }
        finally { busy = false; UpdateEnabled(); }
    }
    private void ReportError(Exception ex)
    {
        var message = ex is OperationCanceledException ? "请求超时，请检查网络后重试。" : ex.Message;
        store.Log(message); SetStatus(message, false);
        if (ex is CurseForgeException { NeedsLogin: true }) { account = null; if (client is not null) client.Token = ""; accountLabel.Text = "登录已过期"; settings.TokenEncrypted = ""; store.SaveSettings(settings); }
    }
    private void SetStatus(string text, bool ok) { status.Text = text; status.ForeColor = ok ? Theme.Green : Theme.Accent; }
    private void UpdateEnabled()
    {
        var signed = account is not null;
        importConfig.Enabled = !busy && !signed;
        email.Enabled = code.Enabled = !busy && !signed;
        remember.Enabled = !busy && !signed;
        sendCode.Enabled = !busy && !signed && client is not null && cooldownSeconds <= 0;
        login.Enabled = !busy && !signed && client is not null;
        signOut.Enabled = !busy && signed;
        refresh.Enabled = newMod.Enabled = !busy && signed;
        openMod.Enabled = mods.SelectedItem is ModProject;
        mods.Enabled = !busy && signed;
        chooseZip.Enabled = packSource.Enabled = !busy; pc.Enabled = cross.Enabled = version.Enabled = changelog.Enabled = manual.Enabled = automatic.Enabled = !busy;
        upload.Enabled = !busy && signed && source is not null && mods.SelectedItem is ModProject;
        cancel.Enabled = uploadCancellation is not null && !uploadCancellation.IsCancellationRequested;
        pending.Enabled = !busy;
    }
    internal void SetPreviewData(SourceZipInfo info)
    {
        source = info; zipLabel.Text = Path.GetFileName(info.Path); zipDetails.Text = $"{FormatBytes(info.Length)}  ·  {info.Entries:N0} 个文件  ·  SDK {info.SdkVersion}  ·  项目 {info.LinkedModId}";
        accountLabel.Text = "登录自己的 CurseForge 账号"; mods.Items.Add("登录后显示自己的模组项目"); mods.SelectedIndex = 0;
        version.Value = info.NextVersion; pc.Checked = !info.CrossPlatform; cross.Checked = info.CrossPlatform; changelog.Text = "";
        SetStatus("现成源码包已就绪。登录后即可上传，无需再次压缩。", true);
    }
    internal static string FormatBytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"]; double number = value; var n = 0;
        while (number >= 1024 && n < units.Length - 1) { number /= 1024; n++; }
        return $"{number:0.##} {units[n]}";
    }
}
