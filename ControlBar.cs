using System.Drawing.Drawing2D;

namespace CaptureViewer;

internal enum BarZone { None, Play, Screenshot, Record, Mute, Volume, Minus, Plus, Pin, Settings, Info, FullScreen }

/// <summary>
/// The whole control bar drawn as one surface: play/stop, status, volume with level meter,
/// audio sync, always-on-top, settings, about and fullscreen. Scales with DPI via <see cref="UiScale"/>.
/// </summary>
internal sealed class BarSurface : Control
{
    public static Color Background => Theme.Bar;

    readonly Dictionary<BarZone, Rectangle> zones = new();
    readonly List<int> dividers = new();
    readonly ToolTip tip = new() { ShowAlways = true, OwnerDraw = true, UseAnimation = false, UseFading = false };
    readonly System.Windows.Forms.Timer tipTimer = new() { Interval = 450 };

    Font uiFont = null!, boldFont = null!, iconFont = null!, smallIconFont = null!;
    float scale = 1f;
    Rectangle statusRect, delayRect, syncLabelRect;
    int contentWidth, contentHeight;
    BarZone hover, pressed;
    bool dragging;

    bool running, muted, pinned, fullScreen, recording;
    TimeSpan recordingTime;
    Func<HotkeyAction, string>? hotkeyText;
    int volume = 100, delayMs;
    float level;
    string statusText = "READY", statusDetail = "";
    Color statusColor = Theme.TextDim;

    public event EventHandler? ScreenshotClicked, RecordClicked;
    public event EventHandler? PlayClicked, MuteClicked, DelayMinusClicked, DelayPlusClicked,
        PinClicked, SettingsClicked, InfoClicked, FullScreenClicked, VolumeChanged, LayoutChanged;

    public BarSurface()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Background;
        CreateFonts();
        tip.Draw += DrawTip;
        tipTimer.Tick += (_, _) => ShowTip();
        Relayout();
    }

    // ---------------- State ----------------

    public float UiScale
    {
        get => scale;
        set
        {
            float v = Math.Clamp(value, 0.75f, 4f);
            if (Math.Abs(v - scale) < 0.01f) return;
            scale = v;
            CreateFonts();
            Relayout();
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool Running { get => running; set { running = value; Invalidate(); } }
    public bool Muted { get => muted; set { muted = value; Invalidate(); } }
    public bool Pinned { get => pinned; set { pinned = value; Invalidate(); } }

    /// <summary>Shows a small accent dot on the About button when a new version is available.</summary>
    public bool UpdateDot { get => updateDot; set { updateDot = value; Invalidate(); } }
    bool updateDot;
    public bool FullScreen { get => fullScreen; set { fullScreen = value; Invalidate(); } }
    public int DelayMs { get => delayMs; set { delayMs = value; Invalidate(); } }

    /// <summary>Supplies the current shortcut text for tooltips.</summary>
    public Func<HotkeyAction, string>? HotkeyText { get => hotkeyText; set => hotkeyText = value; }

    public bool Recording
    {
        get => recording;
        set
        {
            if (recording == value) return;
            recording = value;
            Relayout();
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public TimeSpan RecordingTime
    {
        get => recordingTime;
        set
        {
            if ((int)value.TotalSeconds == (int)recordingTime.TotalSeconds) return;
            recordingTime = value;
            if (zones.TryGetValue(BarZone.Record, out var r)) Invalidate(r);
        }
    }
    public int Volume { get => volume; set { volume = Math.Clamp(value, 0, 100); Invalidate(); } }

    public float Level
    {
        get => level;
        set
        {
            float v = Math.Clamp(value, 0f, 1f);
            if (Math.Abs(v - level) < 0.005f) return;
            level = v;
            if (zones.TryGetValue(BarZone.Volume, out var r)) Invalidate(Rectangle.Inflate(r, 0, P(8)));
        }
    }

    /// <summary>True while the user is dragging the volume or holding a button.</summary>
    public bool IsInteracting => dragging || pressed != BarZone.None;

    public void SetStatus(string text, string detail, Color dot)
    {
        if (text == statusText && detail == statusDetail && dot == statusColor) return;
        statusText = text; statusDetail = detail; statusColor = dot;
        Relayout();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public Size MeasureContent() => new(contentWidth, contentHeight);

    // ---------------- Layout ----------------

    int P(float v) => (int)Math.Round(v * scale);

    static int TextWidth(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;

    void CreateFonts()
    {
        uiFont?.Dispose(); boldFont?.Dispose(); iconFont?.Dispose(); smallIconFont?.Dispose();
        uiFont = new Font(Theme.UiFamily, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        boldFont = new Font(Theme.BoldFamily, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        iconFont = new Font(Theme.IconFamily, 16f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        smallIconFont = new Font(Theme.IconFamily, 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    void Relayout()
    {
        ComputeLayout(0);
        int offset = Math.Max(0, (Width - contentWidth) / 2); // centre if the window ends up wider than needed
        if (offset > 0) ComputeLayout(offset);
        Invalidate();
    }

    void ComputeLayout(int offset)
    {
        zones.Clear();
        dividers.Clear();

        int h = P(60);
        int cy = Math.Max(h, Height) / 2;
        int x = offset + P(12);

        zones[BarZone.Play] = Square(P(40)); x += P(10);

        int textW = TextWidth(statusText, boldFont);
        int detailW = statusDetail.Length > 0 ? TextWidth(statusDetail, uiFont) + P(10) : 0;
        statusRect = new Rectangle(x, cy - P(16), P(14 + 8 + 8) + textW + detailW + P(14), P(32));
        x = statusRect.Right;

        Divider();
        zones[BarZone.Screenshot] = Square(P(36)); x += P(2);
        if (recording)
        {
            int w = P(36 + 6 + 12) + TextWidth("00:00:00", boldFont);
            zones[BarZone.Record] = new Rectangle(x, cy - P(18), w, P(36));
            x += w;
        }
        else zones[BarZone.Record] = Square(P(36));

        Divider();
        zones[BarZone.Mute] = Square(P(36)); x += P(4);
        zones[BarZone.Volume] = new Rectangle(x, cy - P(12), P(104), P(24)); x += P(104);

        Divider();
        syncLabelRect = new Rectangle(x, cy - P(12), TextWidth("Sync", uiFont) + P(8), P(24));
        x = syncLabelRect.Right;
        zones[BarZone.Minus] = Square(P(32));
        delayRect = new Rectangle(x + P(2), cy - P(14), P(60), P(28)); x += P(64);
        zones[BarZone.Plus] = Square(P(32));

        Divider();
        zones[BarZone.Pin] = Square(P(36)); x += P(2);
        zones[BarZone.Settings] = Square(P(36)); x += P(2);
        zones[BarZone.Info] = Square(P(36)); x += P(2);
        zones[BarZone.FullScreen] = Square(P(36));
        x += P(12);

        contentWidth = x - offset;
        contentHeight = h;

        Rectangle Square(int size)
        {
            var r = new Rectangle(x, cy - size / 2, size, size);
            x += size;
            return r;
        }

        void Divider()
        {
            x += P(14);
            dividers.Add(x);
            x += 1 + P(14);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Relayout();
        UpdateRegion();
    }

    float Radius => P(14);

    /// <summary>Clips the control to a rounded rectangle so the video shows around the corners.</summary>
    void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0) return;
        using var path = Theme.RoundRect(new RectangleF(0, 0, Width, Height), Radius);
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    // ---------------- Painting ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (zones.Count == 0) return;
        int cy = Math.Max(P(60), Height) / 2;

        using (var border = new Pen(Theme.Border))
        using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            g.DrawPath(border, path);

        // Play / stop
        var play = zones[BarZone.Play];
        Color pc = running ? Theme.Live : Theme.Accent;
        if (pressed == BarZone.Play) pc = ColorUtil.Blend(pc, Color.Black, 0.18f);
        else if (hover == BarZone.Play) pc = ColorUtil.Blend(pc, Color.White, 0.14f);
        FillCircle(g, play, pc);
        DrawGlyph(g, running ? Glyphs.Stop : Glyphs.Play, play, Color.White, iconFont);

        // Status pill
        FillRound(g, statusRect, Theme.SurfaceRaised, statusRect.Height / 2f);
        int dot = P(8);
        using (var b = new SolidBrush(statusColor))
            g.FillEllipse(b, statusRect.X + P(14), statusRect.Y + (statusRect.Height - dot) / 2, dot, dot);
        if (running)
        {
            using var halo = new SolidBrush(Color.FromArgb(60, statusColor));
            int hd = dot + P(6);
            g.FillEllipse(halo, statusRect.X + P(14) - P(3), statusRect.Y + (statusRect.Height - hd) / 2, hd, hd);
        }
        int tx = statusRect.X + P(14 + 8 + 8);
        DrawText(g, statusText, boldFont, new Rectangle(tx, statusRect.Y, statusRect.Right - tx, statusRect.Height), Theme.Text);
        if (statusDetail.Length > 0)
        {
            int dx = tx + TextWidth(statusText, boldFont) + P(10);
            DrawText(g, statusDetail, uiFont, new Rectangle(dx, statusRect.Y, statusRect.Right - dx, statusRect.Height), Theme.TextDim);
        }

        // Dividers
        using (var b = new SolidBrush(Theme.Border))
            foreach (var d in dividers) g.FillRectangle(b, d, cy - P(12), 1, P(24));

        // Capture
        IconButton(g, BarZone.Screenshot, Glyphs.Camera, false, iconFont);
        DrawRecordButton(g);

        // Volume
        IconButton(g, BarZone.Mute, muted || volume == 0 ? Glyphs.Mute : Glyphs.Volume, false, iconFont);
        DrawSlider(g);

        // Sync
        DrawText(g, "Sync", uiFont, syncLabelRect, Theme.TextDim);
        IconButton(g, BarZone.Minus, Glyphs.Minus, false, smallIconFont);
        FillRound(g, delayRect, Theme.SurfaceRaised, delayRect.Height / 2f);
        DrawText(g, $"{delayMs} ms", boldFont, delayRect, Theme.Text, center: true);
        IconButton(g, BarZone.Plus, Glyphs.Plus, false, smallIconFont);

        // Right cluster
        IconButton(g, BarZone.Pin, Glyphs.Pin, pinned, iconFont);
        IconButton(g, BarZone.Settings, Glyphs.Settings, false, iconFont);
        IconButton(g, BarZone.Info, Glyphs.Info, false, iconFont);
        if (updateDot)
        {
            var ir = zones[BarZone.Info];
            int d = Math.Max(6, ir.Width / 4);
            var udot = new Rectangle(ir.Right - d - ir.Width / 10, ir.Top + ir.Height / 10, d, d);
            using (var ring = new SolidBrush(Theme.Bar)) g.FillEllipse(ring, Rectangle.Inflate(udot, 2, 2));
            FillCircle(g, udot, Theme.Accent);
        }
        IconButton(g, BarZone.FullScreen, fullScreen ? Glyphs.BackToWindow : Glyphs.FullScreen, false, iconFont);
    }

    void DrawRecordButton(Graphics g)
    {
        var r = zones[BarZone.Record];
        if (!recording)
        {
            var bg = pressed == BarZone.Record ? Theme.Pressed : hover == BarZone.Record ? Theme.Hover : (Color?)null;
            if (bg.HasValue) FillCircle(g, r, bg.Value);
            int d = P(14);
            using var b = new SolidBrush(Theme.Live);
            g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            using var ring = new Pen(Theme.Text, Math.Max(1, P(2)));
            int rd = P(20);
            g.DrawEllipse(ring, r.X + (r.Width - rd) / 2, r.Y + (r.Height - rd) / 2, rd, rd);
            return;
        }

        // Recording: red pill with a stop square and the elapsed time
        Color pill = Theme.Live;
        if (pressed == BarZone.Record) pill = ColorUtil.Blend(pill, Color.Black, 0.18f);
        else if (hover == BarZone.Record) pill = ColorUtil.Blend(pill, Color.White, 0.12f);
        FillRound(g, r, pill, r.Height / 2f);

        int sq = P(10);
        bool blink = DateTime.Now.Millisecond < 500;
        using (var b = new SolidBrush(blink ? Color.White : Color.FromArgb(200, Color.White)))
            g.FillRectangle(b, r.X + P(14), r.Y + (r.Height - sq) / 2, sq, sq);

        string time = $"{(int)recordingTime.TotalHours:00}:{recordingTime.Minutes:00}:{recordingTime.Seconds:00}";
        var tr = new Rectangle(r.X + P(32), r.Y, r.Width - P(40), r.Height);
        DrawText(g, time, boldFont, tr, Color.White);
    }

    void DrawSlider(Graphics g)
    {
        var r = zones[BarZone.Volume];
        var track = new Rectangle(r.X + P(6), r.Y + r.Height / 2 - P(2), r.Width - P(12), P(4));
        FillRound(g, track, Theme.Hover, track.Height / 2f);

        // Muted shows as 0 %; the real level is kept and comes back on unmute
        float fill = track.Width * (muted ? 0 : volume) / 100f;
        if (fill > 0)
            FillRound(g, new RectangleF(track.X, track.Y, fill, track.Height), Theme.Accent, track.Height / 2f);

        if (level > 0.002f)
        {
            using var mb = new SolidBrush(Color.FromArgb(210, Theme.Meter));
            g.FillRectangle(mb, track.X, track.Bottom + P(5), track.Width * level, Math.Max(1, P(2)));
        }

        float rad = P(hover == BarZone.Volume || dragging ? 7 : 6);
        float cx = track.X + fill, cy = track.Y + track.Height / 2f;
        using var tb = new SolidBrush(Color.White);
        g.FillEllipse(tb, cx - rad, cy - rad, rad * 2, rad * 2);
        using var tp = new Pen(Theme.Border);
        g.DrawEllipse(tp, cx - rad, cy - rad, rad * 2, rad * 2);
    }

    void IconButton(Graphics g, BarZone z, string glyph, bool active, Font font)
    {
        var r = zones[z];
        Color? bg = pressed == z ? Theme.Pressed
                  : hover == z ? Theme.Hover
                  : active ? Color.FromArgb(70, Theme.Accent)
                  : null;
        if (bg.HasValue) FillCircle(g, r, bg.Value);
        DrawGlyph(g, glyph, r, active ? Theme.AccentHover : Theme.Text, font);
    }

    static void FillCircle(Graphics g, Rectangle r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillEllipse(b, r);
    }

    static void FillRound(Graphics g, RectangleF r, Color c, float radius)
    {
        using var b = new SolidBrush(c);
        using var p = Theme.RoundRect(r, radius);
        g.FillPath(b, p);
    }

    static void DrawGlyph(Graphics g, string glyph, Rectangle r, Color c, Font font) =>
        TextRenderer.DrawText(g, glyph, font, r, c,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

    static void DrawText(Graphics g, string text, Font font, Rectangle r, Color c, bool center = false) =>
        TextRenderer.DrawText(g, text, font, r, c,
            (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left) |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

    // ---------------- Input ----------------

    BarZone HitTest(Point p)
    {
        foreach (var kv in zones)
        {
            var r = kv.Key == BarZone.Volume ? Rectangle.Inflate(kv.Value, P(4), P(6)) : kv.Value;
            if (r.Contains(p)) return kv.Key;
        }
        return BarZone.None;
    }

    void SetVolumeFromX(int x)
    {
        var r = zones[BarZone.Volume];
        int left = r.X + P(6), width = r.Width - P(12);
        Volume = (int)Math.Round((x - left) / (float)width * 100f);
        VolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging) { SetVolumeFromX(e.X); return; }

        var z = HitTest(e.Location);
        if (z == hover) return;
        hover = z;
        Cursor = z == BarZone.None ? Cursors.Default : Cursors.Hand;
        tipTimer.Stop();
        tip.Hide(this);
        if (z != BarZone.None) tipTimer.Start();
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (dragging) return;
        hover = BarZone.None;
        tipTimer.Stop();
        tip.Hide(this);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        pressed = HitTest(e.Location);
        tipTimer.Stop();
        tip.Hide(this);
        if (pressed == BarZone.Volume)
        {
            dragging = true;
            Capture = true;
            SetVolumeFromX(e.X);
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (dragging)
        {
            dragging = false;
            Capture = false;
        }
        else
        {
            var z = HitTest(e.Location);
            if (z != BarZone.None && z == pressed) Fire(z);
        }
        pressed = BarZone.None;
        hover = HitTest(e.Location);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var z = HitTest(e.Location);
        if (z != BarZone.Volume && z != BarZone.Mute) return;
        Volume += Math.Sign(e.Delta) * 5;
        VolumeChanged?.Invoke(this, EventArgs.Empty);
    }

    void Fire(BarZone z)
    {
        var handler = z switch
        {
            BarZone.Play => PlayClicked,
            BarZone.Screenshot => ScreenshotClicked,
            BarZone.Record => RecordClicked,
            BarZone.Mute => MuteClicked,
            BarZone.Minus => DelayMinusClicked,
            BarZone.Plus => DelayPlusClicked,
            BarZone.Pin => PinClicked,
            BarZone.Settings => SettingsClicked,
            BarZone.Info => InfoClicked,
            BarZone.FullScreen => FullScreenClicked,
            _ => null
        };
        handler?.Invoke(this, EventArgs.Empty);
    }

    // ---------------- Tooltips ----------------

    string Key(HotkeyAction a)
    {
        string k = hotkeyText?.Invoke(a) ?? "";
        return k.Length == 0 || k == "Not set" ? "" : $"  ({k})";
    }

    string TipFor(BarZone z) => z switch
    {
        BarZone.Play => (running ? "Stop" : "Start") + Key(HotkeyAction.StartStop),
        BarZone.Screenshot => "Screenshot" + Key(HotkeyAction.Screenshot),
        BarZone.Record => (recording ? "Stop recording" : "Start recording") + Key(HotkeyAction.Record),
        BarZone.Mute => (muted ? "Unmute" : "Mute") + Key(HotkeyAction.Mute),
        BarZone.Volume => $"Volume {volume}%",
        BarZone.Minus => "Audio delay -10 ms" + Key(HotkeyAction.DelayDown),
        BarZone.Plus => "Audio delay +10 ms" + Key(HotkeyAction.DelayUp),
        BarZone.Pin => (pinned ? "Always on top: On" : "Always on top: Off") + Key(HotkeyAction.AlwaysOnTop),
        BarZone.Settings => "Settings" + Key(HotkeyAction.Settings),
        BarZone.Info => (updateDot ? "Update available - About" : "About") + Key(HotkeyAction.About),
        BarZone.FullScreen => fullScreen ? "Exit fullscreen  (Esc)" : "Fullscreen" + Key(HotkeyAction.Fullscreen),
        _ => ""
    };

    void ShowTip()
    {
        tipTimer.Stop();
        if (hover == BarZone.None || !zones.TryGetValue(hover, out var r)) return;
        tip.Show(TipFor(hover), this, r.X, -P(34), 2500);
    }

    static void DrawTip(object? sender, DrawToolTipEventArgs e)
    {
        using (var b = new SolidBrush(Theme.SurfaceRaised)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, e.Bounds, Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tipTimer.Dispose();
            tip.Dispose();
            uiFont.Dispose(); boldFont.Dispose(); iconFont.Dispose(); smallIconFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
