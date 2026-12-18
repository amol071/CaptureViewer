using System.Drawing.Drawing2D;

namespace CaptureViewer;

/// <summary>
/// "Update available" popup: what's new, then download and install, open the download page,
/// remind later or skip this version.
/// </summary>
internal sealed class UpdateDialog : Form
{
    readonly UpdateInfo info;
    readonly ProgressStrip progress = new() { Visible = false };
    readonly Label status = new();
    readonly IconButton install, later, skip;
    CancellationTokenSource? cts;

    /// <summary>Set when the installer was downloaded and the app should exit so it can run.</summary>
    public string? InstallerPath { get; private set; }

    /// <summary>True when the user chose "Skip this version".</summary>
    public bool Skipped { get; private set; }

    public UpdateDialog(UpdateInfo info)
    {
        this.info = info;

        Text = AppInfo.Name + " update";
        Icon = AppInfo.LoadIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        KeyPreview = true;
        // Always in front: the main window can be "always on top", and a modal dialog hidden behind it locks the app
        TopMost = true;

        int width = Theme.S(540);
        int pad = Theme.S(28);
        int inner = width - pad * 2;

        var header = new UpdateHeader(info) { Location = Point.Empty, Size = new Size(width, Theme.S(112)) };
        Controls.Add(header);

        int y = header.Bottom + Theme.S(6);
        Controls.Add(new Label
        {
            Text = "WHAT'S NEW", Font = Theme.UiBold(8f), ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(pad, y)
        });
        y += Theme.S(22);

        var notesFrame = new Panel
        {
            Location = new Point(pad, y), Size = new Size(inner, Theme.S(190)),
            BackColor = Theme.Border, Padding = new Padding(1)
        };
        var notesBack = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(Theme.S(12), Theme.S(10), Theme.S(4), Theme.S(10)) };
        var notes = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Ui(9.5f),
            Text = Updater.PlainNotes(info.Notes), TabStop = false
        };
        notesBack.Controls.Add(notes);
        notesFrame.Controls.Add(notesBack);
        Controls.Add(notesFrame);
        y = notesFrame.Bottom + Theme.S(14);

        progress.Bounds = new Rectangle(pad, y, inner, Theme.S(6));
        Controls.Add(progress);
        status.SetBounds(pad, y + Theme.S(10), inner, Theme.S(22));
        status.ForeColor = Theme.TextDim;
        status.Text = info.Critical
            ? "This update fixes an important problem. Installing it soon is recommended."
            : info.InstallerUrl != null
            ? $"The installer ({Mb(info.InstallerSize)}) downloads, updates the app and reopens it."
            : "Download the new version from the website, then run it to update.";
        Controls.Add(status);
        y += Theme.S(44);

        install = new IconButton(Glyphs.Download, info.InstallerUrl != null ? "Download and install" : "Open download page") { Accent = true };
        later = new IconButton(Glyphs.Close, "Later");
        skip = new IconButton(Glyphs.Minus, "Skip this version");
        install.Location = new Point(width - pad - install.Width, y);
        later.Location = new Point(install.Left - Theme.S(8) - later.Width, y);
        skip.Location = new Point(pad, y);
        install.Click += async (_, _) => await InstallAsync();
        later.Click += (_, _) => Close();
        skip.Click += (_, _) => { Skipped = true; Close(); };
        Controls.Add(install);
        Controls.Add(later);
        if (!info.Critical) Controls.Add(skip);

        ClientSize = new Size(width, y + install.Height + Theme.S(22));
        FormClosing += (_, e) =>
        {
            if (cts == null) return;
            if (InstallerPath == null && e.CloseReason == CloseReason.UserClosing) cts.Cancel();
        };
    }

    static string Mb(long bytes) => bytes <= 0 ? "size unknown" : $"{bytes / 1024d / 1024d:0} MB";

    async Task InstallAsync()
    {
        if (cts != null) return;
        if (info.InstallerUrl == null)
        {
            Updater.OpenPage(info.PageUrl);
            Close();
            return;
        }

        cts = new CancellationTokenSource();
        install.Enabled = skip.Enabled = false;
        install.Label = "Downloading...";
        later.Label = "Cancel";
        progress.Visible = true;
        progress.Value = 0;
        status.ForeColor = Theme.TextDim;

        var report = new Progress<double>(p =>
        {
            progress.Value = p;
            status.Text = info.InstallerSize > 0
                ? $"Downloading...  {p * info.InstallerSize / 1024d / 1024d:0} of {Mb(info.InstallerSize)}"
                : $"Downloading...  {p:P0}";
        });

        try
        {
            string path = await Updater.DownloadAsync(info, report, cts.Token);
            progress.Value = 1;
            status.Text = "Starting the installer. The app will close and reopen when the update is done.";
            InstallerPath = path;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            Log.Info("Update download cancelled");
        }
        catch (Exception ex)
        {
            Log.Error("Update download failed", ex);
            cts.Dispose();
            cts = null;
            progress.Visible = false;
            status.ForeColor = Theme.Warning;
            status.Text = "Download failed: " + ex.Message;
            install.Label = "Try again";
            install.Location = new Point(ClientSize.Width - Theme.S(28) - install.Width, install.Top);
            later.Label = "Later";
            later.Location = new Point(install.Left - Theme.S(8) - later.Width, later.Top);
            install.Enabled = skip.Enabled = true;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Background);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        BringToFront();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cts?.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Logo, "Update available" and the version jump.</summary>
    sealed class UpdateHeader : Control
    {
        readonly Image? logo = AppInfo.LoadLogo();
        readonly Font titleFont = Theme.UiBold(15f);
        readonly Font bodyFont = Theme.Ui(9.5f);
        readonly Font chipFont = Theme.UiBold(8.5f);
        readonly UpdateInfo info;

        public UpdateHeader(UpdateInfo info)
        {
            this.info = info;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Theme.Background);

            int pad = Theme.S(28), size = Theme.S(60);
            var lr = new Rectangle(pad, Theme.S(26), size, size);
            int glow = Theme.S(150);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(lr.X + size / 2 - glow / 2, lr.Y + size / 2 - glow / 2, glow, glow);
                using var pgb = new PathGradientBrush(path)
                {
                    CenterColor = Color.FromArgb(60, Theme.Accent),
                    SurroundColors = new[] { Color.FromArgb(0, Theme.Accent) }
                };
                g.FillPath(pgb, path);
            }
            if (logo != null) g.DrawImage(logo, lr);

            const TextFormatFlags left = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            int x = lr.Right + Theme.S(18);
            TextRenderer.DrawText(g, info.Critical ? "Important update available" : "A new version is available", titleFont, new Rectangle(x, lr.Y + Theme.S(2), Width - x - pad, Theme.S(30)), Theme.Text, left);

            // "1.2.1  ->  1.3.0" chips
            int cy = lr.Y + Theme.S(38);
            int cx = Chip(g, "You have " + AppInfo.Version, x, cy, Theme.SurfaceRaised, Theme.TextDim);
            TextRenderer.DrawText(g, "→", bodyFont, new Rectangle(cx + Theme.S(6), cy, Theme.S(20), Theme.S(24)), Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            string newText = "New " + info.Version + (info.Published is DateTimeOffset d ? "  ·  " + d.LocalDateTime.ToString("d MMM yyyy") : "");
            Chip(g, newText, cx + Theme.S(32), cy, Color.FromArgb(55, Theme.Accent), Theme.IsDark ? Theme.AccentHover : Theme.AccentPressed);

            using var line = new Pen(Theme.Border);
            g.DrawLine(line, pad, Height - 1, Width - pad, Height - 1);
        }

        int Chip(Graphics g, string text, int x, int y, Color back, Color fore)
        {
            var ts = TextRenderer.MeasureText(text, chipFont, Size.Empty, TextFormatFlags.NoPadding);
            var r = new Rectangle(x, y, ts.Width + Theme.S(18), Theme.S(24));
            using (var b = new SolidBrush(back))
            using (var p = Theme.RoundRect(r, r.Height / 2f))
                g.FillPath(b, p);
            TextRenderer.DrawText(g, text, chipFont, r, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return r.Right;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { logo?.Dispose(); titleFont.Dispose(); bodyFont.Dispose(); chipFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>Thin rounded progress bar in the accent colour.</summary>
    sealed class ProgressStrip : Control
    {
        double value;

        public ProgressStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        public double Value { get => value; set { this.value = Math.Clamp(value, 0, 1); Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Theme.Background);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(Theme.Hover))
            using (var p = Theme.RoundRect(r, r.Height / 2f)) g.FillPath(b, p);
            if (value <= 0) return;
            var f = new RectangleF(0, 0, Math.Max(r.Height, (float)(r.Width * value)), r.Height);
            using (var b = new SolidBrush(Theme.Accent))
            using (var p = Theme.RoundRect(f, f.Height / 2f)) g.FillPath(b, p);
        }
    }
}
