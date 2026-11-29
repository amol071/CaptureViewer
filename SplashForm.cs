using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>Startup splash: logo, name, version, live status text and an animated progress strip.</summary>
internal sealed class SplashForm : Form
{
    readonly Image? logo = AppInfo.LoadLogo();
    readonly Font titleFont = Theme.UiBold(20f);
    readonly Font taglineFont = Theme.Ui(10f);
    readonly Font smallFont = Theme.Ui(8.5f);
    readonly System.Windows.Forms.Timer anim = new() { Interval = 16 };
    string status = "Starting...";
    float phase;
    DateTime shownAt = DateTime.Now;

    public SplashForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        Size = new Size(Theme.S(520), Theme.S(320));
        Icon = AppInfo.LoadIcon();
        Text = AppInfo.Name;

        anim.Tick += (_, _) =>
        {
            phase += 0.011f;
            if (phase > 1f) phase -= 1f;
            Invalidate(ProgressTrack);
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (Native.RoundCorners(Handle)) Native.BorderColor(Handle, Theme.Border);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        shownAt = DateTime.Now;
        anim.Start();
    }

    public void SetStatus(string text)
    {
        status = text;
        Invalidate();
        Update();
    }

    /// <summary>Keeps the splash up for at least <paramref name="minimumMs"/>, then fades it out and closes it.</summary>
    public async Task FinishAsync(int minimumMs)
    {
        int remain = minimumMs - (int)(DateTime.Now - shownAt).TotalMilliseconds;
        if (remain > 0) await Task.Delay(remain);
        for (double o = 1.0; o > 0.05; o -= 0.1)
        {
            Opacity = o;
            await Task.Delay(15);
        }
        Close();
    }

    Rectangle ProgressTrack => new(Theme.S(32), Height - Theme.S(26), Width - Theme.S(64), Theme.S(3));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        using (var bg = new LinearGradientBrush(ClientRectangle, ColorUtil.Blend(Theme.Background, Theme.Accent, 0.16f), Theme.Background, 50f))
            g.FillRectangle(bg, ClientRectangle);

        int logoSize = Theme.S(92);
        var logoRect = new Rectangle((Width - logoSize) / 2, Theme.S(42), logoSize, logoSize);

        int glow = Theme.S(300);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(Width / 2 - glow / 2, logoRect.Top + logoSize / 2 - glow / 2, glow, glow);
            using var pgb = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(70, Theme.Accent),
                SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) }
            };
            g.FillPath(pgb, path);
        }

        if (logo != null) g.DrawImage(logo, logoRect);

        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding;
        int y = logoRect.Bottom + Theme.S(18);
        TextRenderer.DrawText(g, AppInfo.Name, titleFont, new Rectangle(0, y, Width, Theme.S(40)), Theme.Text, center);
        TextRenderer.DrawText(g, AppInfo.Tagline, taglineFont, new Rectangle(0, y + Theme.S(40), Width, Theme.S(24)), Theme.TextDim, center);

        var track = ProgressTrack;
        TextRenderer.DrawText(g, status, smallFont, new Rectangle(track.X, track.Y - Theme.S(24), track.Width / 2, Theme.S(18)),
            Theme.TextDim, TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, "v" + AppInfo.Version, smallFont, new Rectangle(track.X, track.Y - Theme.S(24), track.Width, Theme.S(18)),
            Theme.TextDim, TextFormatFlags.Right | TextFormatFlags.NoPadding);

        using (var tb = new SolidBrush(Theme.Hover)) g.FillRectangle(tb, track);
        int seg = track.Width / 3;
        int sx = track.X + (int)((track.Width + seg) * phase) - seg;
        var segRect = new Rectangle(sx, track.Y, seg, track.Height);
        g.SetClip(track);
        using (var sb = new LinearGradientBrush(new Rectangle(sx - 1, track.Y, seg + 2, track.Height),
                   Color.FromArgb(0, Theme.Accent), Theme.AccentHover, LinearGradientMode.Horizontal))
        {
            sb.SetBlendTriangularShape(0.5f);
            g.FillRectangle(sb, segRect);
        }
        g.ResetClip();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            anim.Dispose();
            logo?.Dispose();
            titleFont.Dispose(); taglineFont.Dispose(); smallFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
