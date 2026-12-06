using System.Drawing.Drawing2D;

namespace ArkModZipUploader;

internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(15, 19, 27);
    public static readonly Color Surface = Color.FromArgb(24, 30, 42);
    public static readonly Color Input = Color.FromArgb(32, 40, 55);
    public static readonly Color Text = Color.FromArgb(233, 238, 246);
    public static readonly Color Muted = Color.FromArgb(150, 165, 188);
    public static readonly Color Accent = Color.FromArgb(255, 111, 69);
    public static readonly Color Green = Color.FromArgb(95, 211, 163);
    public static readonly Color Border = Color.FromArgb(49, 62, 81);
    public static Font Font(float size = 10, FontStyle style = FontStyle.Regular) => new("Microsoft YaHei UI", size, style);
    public static Label Label(string text, float size = 10, bool bold = false, bool muted = false) => new() { Text = text, AutoSize = true, ForeColor = muted ? Muted : Text, Font = Font(size, bold ? FontStyle.Bold : FontStyle.Regular), Margin = new Padding(0, 0, 0, 9) };
    public static TextBox TextBox(bool multiline = false) => new() { BackColor = Input, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle, Font = Font(), Multiline = multiline, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 12) };
    public static FlatButton Button(string text, bool primary = false) => new() { Text = text, Primary = primary, Height = 38, AutoSize = true, MinimumSize = new Size(85, 36), Margin = new Padding(0, 0, 8, 8), Font = Font(9.5f, primary ? FontStyle.Bold : FontStyle.Regular) };
    public static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Input, ForeColor = Text, Font = Font(), FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill, IntegralHeight = false, DropDownHeight = 300, Margin = new Padding(0, 0, 0, 12) };
    public static TableLayoutPanel Stack() => new() { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty, Padding = Padding.Empty };
    public static void Row(TableLayoutPanel stack, Control control, int height = 0)
    {
        var row = stack.RowCount++;
        stack.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height) : new RowStyle(SizeType.AutoSize));
        stack.Controls.Add(control, 0, row);
    }
    public static Panel Card() => new() { BackColor = Surface, Padding = new Padding(20), Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 16) };
    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new InvalidOperationException("无效的网页地址。");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}

internal sealed class FlatButton : Button
{
    public bool Primary { get; set; }
    private bool hovered;
    public FlatButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; ForeColor = Theme.Text; DoubleBuffered = true; Padding = new Padding(12, 3, 12, 3); }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? Theme.Surface);
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var color = !Enabled ? Color.FromArgb(48, 56, 70) : Primary ? (hovered ? Color.FromArgb(255, 134, 91) : Theme.Accent) : (hovered ? Color.FromArgb(54, 67, 87) : Theme.Input);
        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath();
        var rect = new Rectangle(0, 0, Width - 1, Height - 1); const int r = 10;
        path.AddArc(rect.Left, rect.Top, r, r, 180, 90); path.AddArc(rect.Right - r, rect.Top, r, r, 270, 90);
        path.AddArc(rect.Right - r, rect.Bottom - r, r, r, 0, 90); path.AddArc(rect.Left, rect.Bottom - r, r, r, 90, 90); path.CloseFigure();
        e.Graphics.FillPath(brush, path);
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, Enabled ? (Primary ? Color.FromArgb(30, 25, 23) : Theme.Text) : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (Focused) { using var pen = new Pen(Theme.Muted); e.Graphics.DrawPath(pen, path); }
    }
}
