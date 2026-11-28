using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace CaptureViewer;

internal sealed record InfoRow(string Key, string Value, string? Link = null);

/// <summary>About window: app, build, git, system and current session details, with Copy info.</summary>
internal sealed class AboutDialog : Form
{
    readonly List<(string Section, List<InfoRow> Rows)> sections;

    public AboutDialog(List<InfoRow> session, List<InfoRow> display)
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

        sections = new()
        {
            ("APPLICATION", new List<InfoRow>
            {
                new("Version", AppInfo.Version),
                new("Build date", AppInfo.BuildDate),
                new("Git commit", AppInfo.GitCommit,
                    AppInfo.GitCommit is "n/a" or "unknown" ? null : $"{AppInfo.RepositoryUrl}/commit/{AppInfo.GitCommit}"),
                new("Git branch", AppInfo.GitBranch),
                new("Repository", AppInfo.RepositoryUrl.Replace("https://", ""), AppInfo.RepositoryUrl),
                new("Developer", AppInfo.Developer, AppInfo.GitHubProfile),
                new("Libraries", $"NAudio {AppInfo.LibraryVersion(typeof(NAudio.Wave.WasapiOut))},  DirectShowLib {AppInfo.LibraryVersion(typeof(DirectShowLib.DsDevice))}")
            }),
            ("SYSTEM", new List<InfoRow>
            {
                new("Runtime", RuntimeInformation.FrameworkDescription),
                new("OS", RuntimeInformation.OSDescription),
                new("Architecture", RuntimeInformation.ProcessArchitecture.ToString()),
                new("Video engine", "DirectShow, VMR9 renderer"),
                new("Audio engine", "WASAPI shared mode (NAudio)")
            }.Concat(display).ToList()),
            ("SESSION", session)
        };

        BuildUi();
    }

    void BuildUi()
    {
        int width = Theme.S(600);
        int pad = Theme.S(28);
        int keyW = Theme.S(140);

        var header = new AboutHeader { Location = Point.Empty, Size = new Size(width, Theme.S(150)) };
        Controls.Add(header);

        int y = header.Bottom + Theme.S(12);
        foreach (var (section, rows) in sections)
        {
            Controls.Add(new Label
            {
                Text = section, AutoSize = true, Font = Theme.UiBold(8f), ForeColor = Theme.Accent,
                Location = new Point(pad, y), BackColor = Color.Transparent
            });
            y += Theme.S(24);

            foreach (var row in rows)
            {
                Controls.Add(new Label
                {
                    Text = row.Key, AutoSize = false, Size = new Size(keyW, Theme.S(22)),
                    Location = new Point(pad, y), ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleLeft
                });

                var valueBounds = new Rectangle(pad + keyW, y, width - pad * 2 - keyW, Theme.S(22));
                if (row.Link != null)
                {
                    var link = new LinkLabel
                    {
                        Text = row.Value, AutoSize = false, Bounds = valueBounds, AutoEllipsis = true,
                        TextAlign = ContentAlignment.MiddleLeft, LinkBehavior = LinkBehavior.HoverUnderline,
                        LinkColor = Theme.AccentHover, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.AccentHover
                    };
                    string target = row.Link;
                    link.LinkClicked += (_, _) => Open(target);
                    Controls.Add(link);
                }
                else
                {
                    Controls.Add(new Label
                    {
                        Text = row.Value, AutoSize = false, Bounds = valueBounds, AutoEllipsis = true,
                        ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleLeft
                    });
                }
                y += Theme.S(24);
            }
            y += Theme.S(12);
        }

        // Footer
        y += Theme.S(4);
        var close = new IconButton(Glyphs.Check, "Close") { Accent = true };
        var github = new IconButton(Glyphs.Link, "GitHub");
        var copy = new IconButton(Glyphs.Copy, "Copy info");

        close.Location = new Point(width - pad - close.Width, y);
        github.Location = new Point(close.Left - Theme.S(8) - github.Width, y);
        copy.Location = new Point(pad - Theme.S(3), y);

        close.Click += (_, _) => Close();
        github.Click += (_, _) => Open(AppInfo.RepositoryUrl);
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(BuildInfoText()); copy.Label = "Copied"; }
            catch { copy.Label = "Copy failed"; }
        };

        Controls.AddRange(new Control[] { close, github, copy });
        ClientSize = new Size(width, y + close.Height + Theme.S(20));
    }

    string BuildInfoText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.Name} {AppInfo.Version}");
        foreach (var (section, rows) in sections)
        {
            sb.AppendLine();
            sb.AppendLine($"[{section}]");
            foreach (var r in rows) sb.AppendLine($"{r.Key}: {r.Value}");
        }
        return sb.ToString();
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

/// <summary>Gradient header with logo, name, version and tagline.</summary>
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

        using (var bg = new LinearGradientBrush(ClientRectangle, Color.FromArgb(40, 34, 86), Theme.Background, 20f))
            g.FillRectangle(bg, ClientRectangle);

        int logoSize = Theme.S(84);
        var lr = new Rectangle(Theme.S(28), (Height - logoSize) / 2, logoSize, logoSize);
        if (logo != null) g.DrawImage(logo, lr);

        int x = lr.Right + Theme.S(20);
        int y = lr.Top + Theme.S(6);
        TextRenderer.DrawText(g, AppInfo.Name, nameFont, new Point(x, y), Theme.Text, TextFormatFlags.NoPadding);

        // Version chip
        string ver = "v" + AppInfo.Version;
        var vs = TextRenderer.MeasureText(ver, versionFont, Size.Empty, TextFormatFlags.NoPadding);
        int nameW = TextRenderer.MeasureText(AppInfo.Name, nameFont, Size.Empty, TextFormatFlags.NoPadding).Width;
        var chip = new Rectangle(x + nameW + Theme.S(12), y + Theme.S(6), vs.Width + Theme.S(16), vs.Height + Theme.S(8));
        using (var cb = new SolidBrush(Color.FromArgb(70, Theme.Accent)))
        using (var p = Theme.RoundRect(chip, chip.Height / 2f))
            g.FillPath(cb, p);
        TextRenderer.DrawText(g, ver, versionFont, chip, Theme.AccentHover,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(g, AppInfo.Tagline, taglineFont, new Point(x, y + Theme.S(40)), Theme.TextDim, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, $"by {AppInfo.Developer}", taglineFont, new Point(x, y + Theme.S(62)), Theme.TextDim, TextFormatFlags.NoPadding);

        using var line = new Pen(Theme.Border);
        g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { logo?.Dispose(); nameFont.Dispose(); versionFont.Dispose(); taglineFont.Dispose(); }
        base.Dispose(disposing);
    }
}
