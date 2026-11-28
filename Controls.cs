using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>Borderless floating window with rounded corners (DWM on Win11, region fallback on Win10).</summary>
internal class FloatingPanel : Form
{
    readonly bool noActivate;
    bool dwmRounded;

    public FloatingPanel(bool noActivate)
    {
        this.noActivate = noActivate;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        DoubleBuffered = true;
        KeyPreview = true;
    }

    protected override bool ShowWithoutActivation => noActivate;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080;                 // WS_EX_TOOLWINDOW (not in Alt+Tab)
            if (noActivate) cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE (main window keeps focus)
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        dwmRounded = Native.RoundCorners(Handle);
        if (dwmRounded) Native.BorderColor(Handle, Theme.Border);
        ApplyRegion();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyRegion();
        Invalidate();
    }

    void ApplyRegion()
    {
        if (!IsHandleCreated || dwmRounded || Width <= 0 || Height <= 0) return;
        using var p = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Theme.S(12));
        Region = new Region(p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (dwmRounded) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Border);
        using var p = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Theme.S(12));
        e.Graphics.DrawPath(pen, p);
    }
}

/// <summary>Rounded pill button with an icon glyph and optional label.</summary>
internal sealed class IconButton : Control
{
    readonly Font iconFont = Theme.Icons(12f);
    string glyph;
    string? label;
    bool hover, down, active;

    public IconButton(string glyph, string? label = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        this.glyph = glyph;
        this.label = label;
        Font = Theme.UiBold(9.5f);
        Cursor = Cursors.Hand;
        Margin = new Padding(Theme.S(3));
        Height = Theme.S(38);
        Fit();
    }

    public string Glyph { get => glyph; set { glyph = value; Invalidate(); } }
    public string? Label { get => label; set { label = value; Fit(); Invalidate(); } }
    public bool Accent { get; set; }
    public bool Active { get => active; set { active = value; Invalidate(); } }

    void Fit()
    {
        if (string.IsNullOrEmpty(label)) { Width = Theme.S(38); return; }
        int text = TextRenderer.MeasureText(label, Font).Width;
        Width = Theme.S(14 + 18 + 8 + 16) + text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color bg = Accent
            ? (down ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent)
            : (down ? Theme.Pressed : (hover || active) ? Theme.Hover : Color.Empty);

        if (bg != Color.Empty)
        {
            using var b = new SolidBrush(bg);
            using var p = Theme.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f);
            g.FillPath(b, p);
        }

        var fg = Enabled ? Theme.Text : Theme.TextDim;
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;

        if (string.IsNullOrEmpty(label))
        {
            TextRenderer.DrawText(g, glyph, iconFont, ClientRectangle, fg, center);
        }
        else
        {
            TextRenderer.DrawText(g, glyph, iconFont, new Rectangle(Theme.S(14), 0, Theme.S(18), Height), fg, center);
            int x = Theme.S(14 + 18 + 8);
            TextRenderer.DrawText(g, label, Font, new Rectangle(x, 0, Width - x, Height), fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) iconFont.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Flat slider with an accent fill and a thin live level meter underneath.</summary>
internal sealed class Slider : Control
{
    int value;
    float level;
    bool hover, dragging;

    public Slider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Size = new Size(Theme.S(110), Theme.S(38));
        Margin = new Padding(Theme.S(2), Theme.S(3), Theme.S(6), Theme.S(3));
        Cursor = Cursors.Hand;
    }

    public event EventHandler? ValueChanged;
    public int Maximum { get; set; } = 100;

    public int Value
    {
        get => value;
        set
        {
            int v = Math.Clamp(value, 0, Maximum);
            if (v == this.value) return;
            this.value = v;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Audio level 0..1 shown as a thin bar under the track.</summary>
    public float Level
    {
        get => level;
        set { float v = Math.Clamp(value, 0f, 1f); if (Math.Abs(v - level) > 0.005f) { level = v; Invalidate(); } }
    }

    Rectangle Track => new(Theme.S(8), Height / 2 - Theme.S(2), Width - Theme.S(16), Theme.S(4));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var t = Track;
        using (var b = new SolidBrush(Theme.Hover))
        using (var p = Theme.RoundRect(t, t.Height / 2f)) g.FillPath(b, p);

        float fill = t.Width * value / (float)Math.Max(1, Maximum);
        if (fill > 0)
        {
            using var b = new SolidBrush(Theme.Accent);
            using var p = Theme.RoundRect(new RectangleF(t.X, t.Y, fill, t.Height), t.Height / 2f);
            g.FillPath(b, p);
        }

        if (level > 0)
        {
            var mr = new RectangleF(t.X, t.Bottom + Theme.S(5), t.Width * level, Theme.S(2));
            using var b = new SolidBrush(Color.FromArgb(200, Theme.Meter));
            g.FillRectangle(b, mr);
        }

        float r = Theme.S(hover || dragging ? 7 : 6);
        float cx = t.X + fill, cy = t.Y + t.Height / 2f;
        using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
    }

    void SetFromX(int x) => Value = (int)Math.Round((x - Track.X) / (float)Track.Width * Maximum);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { dragging = true; Capture = true; SetFromX(e.X); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging) SetFromX(e.X);
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        dragging = false; Capture = false; Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        Value += Math.Sign(e.Delta) * 5;
        base.OnMouseWheel(e);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
}

/// <summary>Status pill: coloured dot, bold state text, dim detail text.</summary>
internal sealed class StatusPill : Control
{
    readonly Font bold = Theme.UiBold(9.5f);
    readonly Font regular = Theme.Ui(9.5f);
    string text = "Idle", detail = "";
    Color dot = Theme.TextDim;

    public StatusPill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Margin = new Padding(Theme.S(3));
        Height = Theme.S(38);
        Fit();
    }

    public void Set(string text, string detail, Color dot)
    {
        this.text = text; this.detail = detail; this.dot = dot;
        Fit();
        Invalidate();
    }

    void Fit()
    {
        int w = Theme.S(14 + 8 + 8 + 14) + TextRenderer.MeasureText(text, bold).Width;
        if (detail.Length > 0) w += Theme.S(8) + TextRenderer.MeasureText(detail, regular).Width;
        Width = w;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using (var b = new SolidBrush(Theme.SurfaceRaised))
        using (var p = Theme.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), Height / 2f)) g.FillPath(b, p);

        float d = Theme.S(8);
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, Theme.S(14), (Height - d) / 2f, d, d);

        const TextFormatFlags f = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding;
        int x = Theme.S(14 + 8 + 8);
        TextRenderer.DrawText(g, text, bold, new Rectangle(x, 0, Width - x, Height), Theme.Text, f);
        if (detail.Length > 0)
        {
            x += TextRenderer.MeasureText(text, bold).Width + Theme.S(8);
            TextRenderer.DrawText(g, detail, regular, new Rectangle(x, 0, Width - x, Height), Theme.TextDim, f);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { bold.Dispose(); regular.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Dark owner-drawn dropdown.</summary>
internal sealed class DarkCombo : ComboBox
{
    public DarkCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.SurfaceRaised;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        ItemHeight = Theme.S(26);
        Margin = new Padding(0, Theme.S(4), 0, Theme.S(12));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkControl(Handle, "DarkMode_CFD");
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var b = new SolidBrush(selected ? Theme.Accent : Theme.SurfaceRaised)) e.Graphics.FillRectangle(b, e.Bounds);
        if (e.Index < 0) return;
        var r = new Rectangle(e.Bounds.X + Theme.S(8), e.Bounds.Y, e.Bounds.Width - Theme.S(8), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

/// <summary>Full-window surface behind the video. Shows an idle/empty state when not running.</summary>
internal sealed class VideoSurface : Panel
{
    readonly Font iconFont = Theme.Icons(30f);
    readonly Font titleFont = Theme.UiBold(17f);
    readonly Font bodyFont = Theme.Ui(10.5f);

    public VideoSurface()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Background;
    }

    public bool ShowIdle { get; set; } = true;
    public bool HasDevice { get; set; } = true;
    public string? Error { get; set; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!ShowIdle) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int cx = Width / 2, cy = Height / 2 - Theme.S(40);

        // Soft accent glow
        int glow = Theme.S(320);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(cx - glow / 2, cy - glow / 2, glow, glow);
            using var pgb = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(45, Error != null ? Theme.Live : Theme.Accent),
                SurroundColors = new[] { Color.FromArgb(0, Theme.Background) }
            };
            g.FillPath(pgb, path);
        }

        int d = Theme.S(84);
        using (var b = new SolidBrush(Theme.SurfaceRaised)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
        using (var pen = new Pen(Theme.Border)) g.DrawEllipse(pen, cx - d / 2, cy - d / 2, d, d);
        TextRenderer.DrawText(g, Glyphs.Video, iconFont, new Rectangle(cx - d / 2, cy - d / 2, d, d),
            Error != null ? Theme.Live : Theme.TextDim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        string title, body;
        if (Error != null)
        {
            title = "Couldn't start preview";
            body = Error + "\nClose Streamlabs, OBS or any other app using the capture card, then try again.";
        }
        else if (!HasDevice)
        {
            title = "No capture device found";
            body = "Connect your capture card, then open Settings and click Refresh devices.";
        }
        else
        {
            title = "Ready when you are";
            body = "Press Start or hit Space to begin.";
        }

        int w = Math.Min(Width - Theme.S(40), Theme.S(560));
        int y = cy + d / 2 + Theme.S(22);
        TextRenderer.DrawText(g, title, titleFont, new Rectangle(cx - w / 2, y, w, Theme.S(36)), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
        TextRenderer.DrawText(g, body, bodyFont, new Rectangle(cx - w / 2, y + Theme.S(40), w, Theme.S(80)), Theme.TextDim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { iconFont.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); }
        base.Dispose(disposing);
    }
}
