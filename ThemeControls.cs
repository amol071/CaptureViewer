using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>Clickable swatch for one palette.</summary>
internal sealed class ThemeCard : Control
{
    readonly Font nameFont = Theme.UiBold(9f);
    bool hover, selected;

    public ThemeCard(ThemePalette palette)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Palette = palette;
        Cursor = Cursors.Hand;
        Size = new Size(Theme.S(140), Theme.S(64));
    }

    public ThemePalette Palette { get; }
    public bool Selected { get => selected; set { selected = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Palette;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var outer = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var b = new SolidBrush(p.Background))
        using (var path = Theme.RoundRect(outer, Theme.S(10)))
        {
            g.FillPath(b, path);
            using var pen = new Pen(selected ? p.Accent : hover ? Theme.TextDim : Theme.Border, selected ? 2.5f : 1f);
            g.DrawPath(pen, path);
        }

        // Mini bar with accent dot and two pills
        var bar = new RectangleF(Theme.S(10), Theme.S(10), Width - Theme.S(22), Theme.S(18));
        using (var b = new SolidBrush(p.Bar))
        using (var path = Theme.RoundRect(bar, bar.Height / 2f)) g.FillPath(b, path);
        using (var b = new SolidBrush(p.Accent))
            g.FillEllipse(b, bar.X + Theme.S(3), bar.Y + Theme.S(3), bar.Height - Theme.S(6), bar.Height - Theme.S(6));
        using (var b = new SolidBrush(p.SurfaceRaised))
        using (var path = Theme.RoundRect(new RectangleF(bar.X + Theme.S(22), bar.Y + Theme.S(5), Theme.S(36), Theme.S(8)), Theme.S(4)))
            g.FillPath(b, path);
        using (var b = new SolidBrush(p.Hover))
        using (var path = Theme.RoundRect(new RectangleF(bar.X + Theme.S(64), bar.Y + Theme.S(7), bar.Width - Theme.S(72), Theme.S(4)), Theme.S(2)))
            g.FillPath(b, path);
        using (var b = new SolidBrush(p.Accent))
        using (var path = Theme.RoundRect(new RectangleF(bar.X + Theme.S(64), bar.Y + Theme.S(7), (bar.Width - Theme.S(72)) * 0.6f, Theme.S(4)), Theme.S(2)))
            g.FillPath(b, path);

        TextRenderer.DrawText(g, p.Name, nameFont, new Rectangle(Theme.S(12), Height - Theme.S(28), Width - Theme.S(24), Theme.S(20)),
            p.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) nameFont.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Miniature mock of the app (window, idle screen, control bar and a settings card) drawn in any palette.</summary>
internal sealed class ThemePreview : Control
{
    readonly Font small = Theme.Ui(8f);
    readonly Font smallBold = Theme.UiBold(8f);
    readonly Font title = Theme.UiBold(11f);
    readonly Font icon = Theme.Icons(10f);
    readonly Font bigIcon = Theme.Icons(18f);
    ThemePalette palette = ThemePalette.Midnight;

    public ThemePreview()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
    }

    public ThemePalette Palette { get => palette; set { palette = value; Invalidate(); } }

    const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
    const TextFormatFlags Left = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;

    static void Round(Graphics g, Color c, RectangleF r, float radius)
    {
        using var b = new SolidBrush(c);
        using var p = Theme.RoundRect(r, radius);
        g.FillPath(b, p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = palette;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int S(int v) => Theme.S(v);

        int cardW = Math.Min(S(190), Width / 3);
        var win = new Rectangle(0, 0, Width - cardW - S(14), Height - 1);

        // ---- Window mock ----
        using (var path = Theme.RoundRect(win, S(10)))
        {
            using (var b = new SolidBrush(p.Background)) g.FillPath(b, path);
            g.SetClip(path);

            // Title bar
            TextRenderer.DrawText(g, AppInfo.Name, small, new Rectangle(win.X + S(12), win.Y, win.Width / 2, S(26)), p.TextDim, Left);
            using (var pen = new Pen(p.Border)) g.DrawLine(pen, win.X, win.Y + S(26), win.Right, win.Y + S(26));

            // Idle screen
            int cx = win.X + win.Width / 2, cy = win.Y + S(26) + (win.Height - S(26) - S(52)) / 2 - S(10);
            int glow = Math.Min(win.Width, S(220));
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - glow / 2, cy - glow / 2, glow, glow);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterColor = Color.FromArgb(55, p.Accent),
                    SurroundColors = new[] { Color.FromArgb(0, p.Background) }
                };
                g.FillPath(pgb, gp);
            }
            int d = S(44);
            using (var b = new SolidBrush(p.SurfaceRaised)) g.FillEllipse(b, cx - d / 2, cy - d / 2 - S(10), d, d);
            TextRenderer.DrawText(g, Glyphs.Video, bigIcon, new Rectangle(cx - d / 2, cy - d / 2 - S(10), d, d), p.TextDim, Center);
            TextRenderer.DrawText(g, "Ready when you are", title, new Rectangle(win.X, cy + S(18), win.Width, S(22)), p.Text, Center);
            TextRenderer.DrawText(g, "Press Start or hit Space to begin.", small, new Rectangle(win.X, cy + S(40), win.Width, S(16)), p.TextDim, Center);

            // Control bar
            var bar = new Rectangle(win.X + S(14), win.Bottom - S(50), win.Width - S(28), S(38));
            Round(g, p.Bar, bar, S(10));
            using (var pen = new Pen(p.Border))
            using (var bp = Theme.RoundRect(new RectangleF(bar.X + 0.5f, bar.Y + 0.5f, bar.Width - 1, bar.Height - 1), S(10)))
                g.DrawPath(pen, bp);

            int x = bar.X + S(8), by = bar.Y + bar.Height / 2;
            using (var b = new SolidBrush(p.Accent)) g.FillEllipse(b, x, by - S(13), S(26), S(26));
            TextRenderer.DrawText(g, Glyphs.Play, icon, new Rectangle(x, by - S(13), S(26), S(26)), Color.White, Center);
            x += S(34);

            var pill = new Rectangle(x, by - S(11), S(92), S(22));
            Round(g, p.SurfaceRaised, pill, S(11));
            using (var b = new SolidBrush(p.Live)) g.FillEllipse(b, pill.X + S(9), by - S(3), S(6), S(6));
            TextRenderer.DrawText(g, "LIVE", smallBold, new Rectangle(pill.X + S(20), pill.Y, S(30), pill.Height), p.Text, Left);
            TextRenderer.DrawText(g, "1080p60", small, new Rectangle(pill.X + S(48), pill.Y, S(44), pill.Height), p.TextDim, Left);
            x = pill.Right + S(12);

            foreach (var glyph in new[] { Glyphs.Camera, Glyphs.Record, Glyphs.Volume })
            {
                TextRenderer.DrawText(g, glyph, icon, new Rectangle(x, by - S(11), S(22), S(22)),
                    glyph == Glyphs.Record ? p.Live : p.Text, Center);
                x += S(26);
            }

            int trackW = Math.Max(S(20), bar.Right - x - S(64));
            Round(g, p.Hover, new RectangleF(x, by - S(2), trackW, S(4)), S(2));
            Round(g, p.Accent, new RectangleF(x, by - S(2), trackW * 0.7f, S(4)), S(2));
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x + trackW * 0.7f - S(5), by - S(5), S(10), S(10));
            x += trackW + S(10);

            foreach (var glyph in new[] { Glyphs.Settings, Glyphs.FullScreen })
            {
                TextRenderer.DrawText(g, glyph, icon, new Rectangle(x, by - S(11), S(22), S(22)), p.Text, Center);
                x += S(26);
            }
            g.ResetClip();

            using var border = new Pen(p.Border);
            g.DrawPath(border, path);
        }

        // ---- Settings card mock ----
        var card = new Rectangle(win.Right + S(14), 0, cardW, Height - 1);
        Round(g, p.Surface, card, S(10));
        using (var pen = new Pen(p.Border))
        using (var cp = Theme.RoundRect(new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1, card.Height - 1), S(10)))
            g.DrawPath(pen, cp);

        int y = card.Y + S(14);
        TextRenderer.DrawText(g, "Settings", title, new Rectangle(card.X + S(14), y, card.Width - S(28), S(20)), p.Text, Left);
        y += S(30);

        // Nav item (selected)
        var nav = new Rectangle(card.X + S(8), y, card.Width - S(16), S(26));
        Round(g, p.SurfaceRaised, nav, S(6));
        Round(g, p.Accent, new RectangleF(nav.X, nav.Y + S(6), S(3), nav.Height - S(12)), S(1));
        TextRenderer.DrawText(g, "Appearance", small, new Rectangle(nav.X + S(12), nav.Y, nav.Width - S(16), nav.Height), p.Text, Left);
        y += S(36);

        foreach (var (label, on) in new[] { ("Always on top", true), ("Start fullscreen", false) })
        {
            TextRenderer.DrawText(g, label, small, new Rectangle(card.X + S(14), y, card.Width - S(70), S(20)), p.Text, Left);
            var sw = new Rectangle(card.Right - S(48), y + S(2), S(34), S(18));
            Round(g, on ? p.Accent : p.Hover, sw, S(9));
            using (var b = new SolidBrush(Color.White))
                g.FillEllipse(b, on ? sw.Right - S(16) : sw.X + S(2), sw.Y + S(2), S(14), S(14));
            y += S(30);
        }

        // Buttons
        var save = new Rectangle(card.Right - S(14) - S(64), card.Bottom - S(40), S(64), S(26));
        Round(g, p.Accent, save, S(13));
        TextRenderer.DrawText(g, "Save", smallBold, save, Color.White, Center);
        var cancel = new Rectangle(save.X - S(8) - S(64), save.Y, S(64), S(26));
        Round(g, p.Hover, cancel, S(13));
        TextRenderer.DrawText(g, "Cancel", smallBold, cancel, p.Text, Center);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { small.Dispose(); smallBold.Dispose(); title.Dispose(); icon.Dispose(); bigIcon.Dispose(); }
        base.Dispose(disposing);
    }
}
