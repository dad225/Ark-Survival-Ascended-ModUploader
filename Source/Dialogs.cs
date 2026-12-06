using System.Text.Json.Nodes;

namespace ArkModZipUploader;

internal sealed class TermsDialog : Form
{
    public TermsDialog(Terms terms)
    {
        Text = "CurseForge 使用条款"; ClientSize = new Size(650, 380); StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background; ForeColor = Theme.Text; Font = Theme.Font(); MinimizeBox = false; MaximizeBox = false;
        var body = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, Text = terms.Body, Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Font(11) };
        var links = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8) };
        foreach (var (text, url) in terms.Links)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, LinkColor = Theme.Accent, Margin = new Padding(6, 4, 18, 4) };
            link.LinkClicked += (_, _) => Theme.OpenUrl(url); links.Controls.Add(link);
        }
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 58, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var accept = Theme.Button(terms.Agree, true); accept.DialogResult = DialogResult.OK;
        var decline = Theme.Button(terms.Disagree); decline.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(accept); actions.Controls.Add(decline); CancelButton = decline; AcceptButton = accept;
        Padding = new Padding(20); Controls.Add(body); Controls.Add(links); Controls.Add(actions);
    }
}

internal sealed record ModMetadata(long ClassId, string Name, string Summary, string Description, long PrimaryCategory, List<long> Categories, bool Experimental, string Avatar);

internal sealed class MetadataDialog : Form
{
    private readonly CurseForgeClient client;
    private readonly ComboBox classes = Theme.Combo();
    private readonly ComboBox primary = Theme.Combo();
    private readonly TextBox name = Theme.TextBox();
    private readonly TextBox summary = Theme.TextBox();
    private readonly TextBox description = Theme.TextBox(true);
    private readonly TextBox avatar = Theme.TextBox();
    private readonly CheckBox experimental = new() { Text = "实验性模组", AutoSize = true, ForeColor = Theme.Text };
    private readonly CheckedListBox categories = new() { Dock = DockStyle.Fill, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, CheckOnClick = true, Font = Theme.Font() };
    private readonly FlatButton save;
    private readonly ModProject? existing;
    public ModMetadata? Result { get; private set; }
    public MetadataDialog(CurseForgeClient api, ModProject? project = null, string initialName = "")
    {
        client = api; existing = project;
        Text = project is null ? "新建 CurseForge 项目" : "编辑 CurseForge 项目";
        ClientSize = new Size(700, 760); StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Background; ForeColor = Theme.Text; Font = Theme.Font(); Padding = new Padding(22);
        var stack = Theme.Stack(); stack.AutoScroll = true; stack.Dock = DockStyle.Fill;
        Theme.Row(stack, Theme.Label(project is null ? "创建一个模组项目" : $"编辑 {project.Name}", 16, true));
        Theme.Row(stack, Theme.Label("项目名称")); Theme.Row(stack, name, 42);
        Theme.Row(stack, Theme.Label("简介")); Theme.Row(stack, summary, 42);
        Theme.Row(stack, Theme.Label("详细说明")); Theme.Row(stack, description, 130);
        var pair = new TableLayoutPanel { Dock = DockStyle.Top, Height = 68, ColumnCount = 2, Margin = Padding.Empty };
        pair.ColumnStyles.Add(new(SizeType.Percent, 50)); pair.ColumnStyles.Add(new(SizeType.Percent, 50));
        var a = Theme.Stack(); Theme.Row(a, Theme.Label("类型")); Theme.Row(a, classes, 36);
        var b = Theme.Stack(); Theme.Row(b, Theme.Label("主要分类")); Theme.Row(b, primary, 36); b.Padding = new Padding(12, 0, 0, 0);
        pair.Controls.Add(a, 0, 0); pair.Controls.Add(b, 1, 0); Theme.Row(stack, pair, 78);
        Theme.Row(stack, Theme.Label("分类（可多选）")); Theme.Row(stack, categories, 90);
        Theme.Row(stack, Theme.Label(project is null ? "项目封面（PNG / JPG，必选）" : "替换封面（留空保留原图）"));
        var imageRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 42, ColumnCount = 2, Margin = Padding.Empty };
        imageRow.ColumnStyles.Add(new(SizeType.Percent, 100)); imageRow.ColumnStyles.Add(new(SizeType.Absolute, 100));
        var choose = Theme.Button("选择图片"); choose.Click += (_, _) => { using var d = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg" }; if (d.ShowDialog(this) == DialogResult.OK) avatar.Text = d.FileName; };
        imageRow.Controls.Add(avatar, 0, 0); imageRow.Controls.Add(choose, 1, 0); Theme.Row(stack, imageRow, 46);
        Theme.Row(stack, experimental, 32);
        save = Theme.Button(project is null ? "创建项目" : "保存项目", true); save.Dock = DockStyle.Fill; save.Enabled = false; save.Click += SaveClicked;
        Theme.Row(stack, save, 46); Controls.Add(stack);
        name.Text = project?.Name ?? initialName; summary.Text = project?.Data["summary"]?.ToString() ?? "";
        classes.SelectedIndexChanged += async (_, _) => await LoadCategories();
        Shown += async (_, _) =>
        {
            try
            {
                var list = await client.GetCategoriesAsync(classesOnly: true);
                classes.DataSource = list;
                if (project?.Data["classId"] is JsonNode classNode) classes.SelectedItem = list.FirstOrDefault(x => x.Id == classNode.GetValue<long>()) ?? classes.SelectedItem;
                if (project is not null) description.Text = await client.GetDescriptionAsync(project.Id);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "读取项目失败"); }
        };
    }
    private async Task LoadCategories()
    {
        if (classes.SelectedItem is not Category selected) return;
        save.Enabled = false;
        try
        {
            var list = (await client.GetCategoriesAsync(selected.Id)).Where(x => !x.IsClass).ToList();
            primary.DataSource = list; categories.Items.Clear();
            var selectedIds = existing?.Data["categories"]?.AsArray().OfType<JsonObject>().Select(x => x["id"]!.GetValue<long>()).ToHashSet() ?? new();
            foreach (var c in list) categories.Items.Add(c, selectedIds.Contains(c.Id));
            if (existing?.Data["primaryCategoryId"] is JsonNode node) primary.SelectedItem = list.FirstOrDefault(x => x.Id == node.GetValue<long>()) ?? primary.SelectedItem;
            save.Enabled = list.Count > 0;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "读取分类失败"); }
    }
    private void SaveClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(summary.Text) || string.IsNullOrWhiteSpace(description.Text) || classes.SelectedItem is not Category cls || primary.SelectedItem is not Category main)
        { MessageBox.Show(this, "请填写名称、简介、详细说明并选择分类。"); return; }
        if ((existing is null || !string.IsNullOrWhiteSpace(avatar.Text)) && !File.Exists(avatar.Text)) { MessageBox.Show(this, "请选择有效的封面图片。"); return; }
        var ids = categories.CheckedItems.Cast<Category>().Select(x => x.Id).Append(main.Id).Distinct().ToList();
        Result = new(cls.Id, name.Text.Trim(), summary.Text.Trim(), description.Text, main.Id, ids, experimental.Checked, avatar.Text);
        DialogResult = DialogResult.OK; Close();
    }
}
