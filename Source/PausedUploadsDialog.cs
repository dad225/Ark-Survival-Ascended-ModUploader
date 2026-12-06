namespace ArkModZipUploader;

internal sealed class PausedUploadsDialog : Form
{
    public UploadCheckpoint? Selected { get; private set; }
    public PausedUploadsDialog(List<(string Path, UploadCheckpoint State)> paused)
    {
        Text = "历史暂停上传"; ClientSize = new Size(730, 380); StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background; ForeColor = Theme.Text; Font = Theme.Font(); Padding = new Padding(20);
        var stack = Theme.Stack(); stack.Dock = DockStyle.Fill;
        Theme.Row(stack, Theme.Label("选择要继续的原源码包", 15, true));
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Font(), BorderStyle = BorderStyle.FixedSingle };
        foreach (var item in paused) list.Items.Add(new Item(item.State));
        Theme.Row(stack, list, 150);
        var details = Theme.Label("", 9, muted: true); details.AutoSize = false; details.Dock = DockStyle.Fill; Theme.Row(stack, details, 85);
        list.SelectedIndexChanged += (_, _) => { if (list.SelectedItem is Item item) details.Text = item.State.FilePath + $"\n{item.State.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm} · 需要使用原账号，原 ZIP 的字节必须保持一致。"; };
        var restore = Theme.Button("载入此记录（不自动上传）", true); restore.Dock = DockStyle.Fill;
        restore.Click += (_, _) => { if (list.SelectedItem is Item item) { Selected = item.State; DialogResult = DialogResult.OK; Close(); } };
        Theme.Row(stack, restore, 48); Controls.Add(stack); if (list.Items.Count > 0) list.SelectedIndex = 0;
    }
    private sealed record Item(UploadCheckpoint State)
    {
        public override string ToString() => $"项目 {State.ModId} · 文件 {State.FileId} · 已确认 {State.NextChunk - 1}/{State.TotalChunks} 块";
    }
}
