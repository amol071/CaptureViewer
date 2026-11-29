using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>Small rounded notification shown at the top of the video. Optional click action.</summary>
internal sealed class Toast : Control
{
    readonly System.Windows.Forms.Timer timer = new();
    readonly Font iconFont = Theme.Icons(13f);
    readonly Font titleFont = Theme.UiBold(10f);
    readonly Font bodyFont = Theme.Ui(9f);
    string glyph = Glyphs.Info, title = "", body = "";
    Color accent = Theme.Accent;
    Action? onClick;

    public Toast()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Visible = false;
        timer.Tick += (_, _) => { timer.Stop(); Visible = false; };
    }

    public void Show(string glyph, string title, string body, Color accent, Action? onClick = null, int ms = 3500)
    {
        this.glyph = glyph; this.title = title; this.body = body; this.accent = accent; this.onClick = onClick;
        Cursor = onClick != null ? Cursors.Hand : Cursors.Default;

        int textW = Math.Max(TextRenderer.MeasureText(title, titleFont).Width, TextRenderer.MeasureText(body, bodyFont).Width);
        int maxW = Math.Min(Theme.S(640), Parent != null ? Parent.ClientSize.Width - Theme.S(40) : Theme.S(640));
        Size = new Size(Math.Min(maxW, Theme.S(16 + 28 + 12 + 18) + textW), Theme.S(body.Length > 0 ? 58 : 44));
        Reposition();
        Visible = true;
        BringToFront();
        Invalidate();
        timer.Stop();
        timer.Interval = ms;
        timer.Start();
    }

    public void Reposition()
    {
        if (Parent == null) return;
        Location = new Point((Parent.ClientSize.Width - Width) / 2, Theme.S(18));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        using var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Theme.S(12));
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bar);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.Border))
        using (var p = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.S(12)))
            g.DrawPath(pen, p);

        int d = Theme.S(28);
        var ic = new Rectangle(Theme.S(14), (Height - d) / 2, d, d);
        using (var b = new SolidBrush(Color.FromArgb(60, accent))) g.FillEllipse(b, ic);
        TextRenderer.DrawText(g, glyph, iconFont, ic, accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int x = ic.Right + Theme.S(12);
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        if (body.Length == 0)
        {
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, 0, Width - x - Theme.S(14), Height), Theme.Text, flags);
        }
        else
        {
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, Theme.S(9), Width - x - Theme.S(14), Theme.S(20)), Theme.Text, flags);
            TextRenderer.DrawText(g, body, bodyFont, new Rectangle(x, Theme.S(29), Width - x - Theme.S(14), Theme.S(20)), Theme.TextDim,
                flags | TextFormatFlags.PathEllipsis);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        var action = onClick;
        Visible = false;
        action?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); iconFont.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>"REC 00:01:23" badge in the top-left corner while recording.</summary>
internal sealed class RecordingBadge : Control
{
    readonly Font font = Theme.UiBold(9f);
    TimeSpan elapsed;

    public RecordingBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Visible = false;
        Size = new Size(Theme.S(14 + 10 + 8) + TextRenderer.MeasureText("REC  00:00:00", font).Width + Theme.S(14), Theme.S(30));
        Location = new Point(Theme.S(16), Theme.S(16));
    }

    public TimeSpan Elapsed
    {
        get => elapsed;
        set
        {
            if ((int)value.TotalSeconds == (int)elapsed.TotalSeconds) return;
            elapsed = value;
            Invalidate();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        using var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Height / 2f);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.FromArgb(20, 20, 24));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Theme.S(10);
        bool on = (int)elapsed.TotalSeconds % 2 == 0;
        using (var b = new SolidBrush(on ? Theme.Live : Color.FromArgb(120, Theme.Live)))
            g.FillEllipse(b, Theme.S(12), (Height - d) / 2, d, d);
        string text = $"REC  {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        TextRenderer.DrawText(g, text, font, new Rectangle(Theme.S(30), 0, Width - Theme.S(34), Height), Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) font.Dispose();
        base.Dispose(disposing);
    }
}
