using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>About window: logo, name, version, developer and links.</summary>
internal sealed class AboutDialog : Form
{
    public AboutDialog(Action<IWin32Window>? checkUpdates = null, string? availableVersion = null)
    {
        Text = "About " + AppInfo.Name;
        Icon = AppInfo.LoadIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        KeyPreview = true;

        int pad = Theme.S(28);
        int gap = Theme.S(8);

        // Buttons first, so the window is always wide enough for all of them
        var close = new IconButton(Glyphs.Check, "Close") { Accent = availableVersion == null };
        var github = new IconButton(Glyphs.Link, "View on GitHub");
        IconButton? update = checkUpdates == null ? null
            : availableVersion != null
                ? new IconButton(Glyphs.Download, "Update to " + availableVersion) { Accent = true }
                : new IconButton(Glyphs.Refresh, "Check for updates");
        int buttonsW = close.Width + gap + github.Width + (update != null ? Theme.S(24) + update.Width : 0);
        int width = Math.Max(Theme.S(460), buttonsW + pad * 2);

        var header = new AboutHeader { Location = Point.Empty, Size = new Size(width, Theme.S(244)) };
        Controls.Add(header);

        int y = header.Bottom + Theme.S(14);
        y = AddRow("Version", AppInfo.Version, null, y, width, pad);
        y = AddRow("Developer", AppInfo.Developer, AppInfo.GitHubProfile, y, width, pad);
        y = AddRow("Project", AppInfo.RepositoryUrl.Replace("https://", ""), AppInfo.RepositoryUrl, y, width, pad);

        y += Theme.S(16);
        close.Location = new Point(width - pad - close.Width, y);
        github.Location = new Point(close.Left - gap - github.Width, y);
        close.Click += (_, _) => Close();
        github.Click += (_, _) => Open(AppInfo.RepositoryUrl);
        Controls.Add(close);
        Controls.Add(github);
        if (update != null)
        {
            update.Location = new Point(pad - Theme.S(3), y);
            update.Click += (_, _) => checkUpdates!(this);
            Controls.Add(update);
        }

        ClientSize = new Size(width, y + close.Height + Theme.S(22));
    }

    int AddRow(string key, string value, string? link, int y, int width, int pad)
    {
        int keyW = Theme.S(110);
        Controls.Add(new Label
        {
            Text = key, AutoSize = false, Size = new Size(keyW, Theme.S(26)), Location = new Point(pad, y),
            ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleLeft
        });
        var bounds = new Rectangle(pad + keyW, y, width - pad * 2 - keyW, Theme.S(26));
        if (link != null)
        {
            var l = new LinkLabel
            {
                Text = value, AutoSize = false, Bounds = bounds, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Text,
                VisitedLinkColor = Theme.Accent
            };
            l.LinkClicked += (_, _) => Open(link);
            Controls.Add(l);
        }
        else
        {
            Controls.Add(new Label
            {
                Text = value, AutoSize = false, Bounds = bounds, ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft
            });
        }
        return y + Theme.S(28);
    }

    static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}

/// <summary>Centred logo, name, version chip and tagline over a soft accent glow.</summary>
internal sealed class AboutHeader : Control
{
    readonly Image? logo = AppInfo.LoadLogo();
    readonly Font nameFont = Theme.UiBold(18f);
    readonly Font versionFont = Theme.UiBold(9f);
    readonly Font taglineFont = Theme.Ui(10f);

    public AboutHeader()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Theme.Background);

        int logoSize = Theme.S(88);
        var lr = new Rectangle((Width - logoSize) / 2, Theme.S(26), logoSize, logoSize);

        int glow = Theme.S(260);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(Width / 2 - glow / 2, lr.Top + logoSize / 2 - glow / 2, glow, glow);
            using var pgb = new PathGradientBrush(path)
            {
                CenterColor = Color.FromArgb(60, Theme.Accent),
                SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) }
            };
            g.FillPath(pgb, path);
        }
        if (logo != null) g.DrawImage(logo, lr);

        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPadding;
        int y = lr.Bottom + Theme.S(14);
        TextRenderer.DrawText(g, AppInfo.Name, nameFont, new Rectangle(0, y, Width, Theme.S(34)), Theme.Text, center);

        string ver = "Version " + AppInfo.Version;
        var vs = TextRenderer.MeasureText(ver, versionFont, Size.Empty, TextFormatFlags.NoPadding);
        var chip = new Rectangle((Width - vs.Width - Theme.S(18)) / 2, y + Theme.S(38), vs.Width + Theme.S(18), vs.Height + Theme.S(8));
        using (var cb = new SolidBrush(Color.FromArgb(55, Theme.Accent)))
        using (var p = Theme.RoundRect(chip, chip.Height / 2f))
            g.FillPath(cb, p);
        TextRenderer.DrawText(g, ver, versionFont, chip, Theme.IsDark ? Theme.AccentHover : Theme.AccentPressed,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(g, AppInfo.Tagline, taglineFont, new Rectangle(0, chip.Bottom + Theme.S(10), Width, Theme.S(22)), Theme.TextDim, center);

        using var line = new Pen(Theme.Border);
        g.DrawLine(line, Theme.S(28), Height - 1, Width - Theme.S(28), Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { logo?.Dispose(); nameFont.Dispose(); versionFont.Dispose(); taglineFont.Dispose(); }
        base.Dispose(disposing);
    }
}
