using System.Diagnostics;

namespace CaptureViewer;

/// <summary>Settings window with Devices, Audio, Display and Startup pages. Edits a copy; Save returns it in <see cref="Result"/>.</summary>
internal sealed class SettingsDialog : Form
{
    static readonly Color ContentBack = Color.FromArgb(16, 16, 19);

    readonly AppSettings working;
    readonly DeviceCatalog catalog;
    readonly Action<IWin32Window> showAbout;

    readonly List<NavItem> navItems = new();
    readonly List<Panel> pages = new();

    // Devices
    readonly DarkCombo cboVideo = new(), cboFormat = new(), cboAudioIn = new(), cboAudioOut = new();
    // Audio
    readonly DarkCombo cboLatency = new();
    readonly NumberStepper delayStepper = new() { Minimum = 0, Maximum = 500, Step = 10 };
    readonly Slider volumeSlider = new();
    // Display
    readonly ToggleSwitch swOnTop = new(), swAspect = new(), swStartFull = new(), swHideCursor = new();
    // Startup
    readonly ToggleSwitch swSplash = new(), swAutoStart = new();

    List<VideoFormat> currentFormats = new();
    bool loading;

    public AppSettings Result => working;

    public SettingsDialog(AppSettings working, DeviceCatalog catalog, Action<IWin32Window> showAbout)
    {
        this.working = working;
        this.catalog = catalog;
        this.showAbout = showAbout;

        Text = "Settings";
        Icon = AppInfo.LoadIcon();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = ContentBack;
        ForeColor = Theme.Text;
        Font = Theme.Ui(9.5f);
        KeyPreview = true;
        ClientSize = new Size(Theme.S(780), Theme.S(520));

        BuildLayout();
        LoadValues();
        SelectPage(0);
    }

    // ---------------- Layout ----------------

    void BuildLayout()
    {
        int navW = Theme.S(210);
        int footerH = Theme.S(68);

        var nav = new Panel { Bounds = new Rectangle(0, 0, navW, ClientSize.Height), BackColor = Theme.Surface };
        Controls.Add(nav);

        var brand = new Label
        {
            Text = "Settings", Font = Theme.UiBold(14f), ForeColor = Theme.Text, AutoSize = true,
            Location = new Point(Theme.S(20), Theme.S(20)), BackColor = Theme.Surface
        };
        nav.Controls.Add(brand);

        var navDefs = new (string Glyph, string Text)[]
        {
            (Glyphs.Video, "Devices"), (Glyphs.Audio, "Audio"), (Glyphs.Display, "Display"), (Glyphs.Power, "Startup")
        };
        int ny = Theme.S(68);
        for (int i = 0; i < navDefs.Length; i++)
        {
            var item = new NavItem(navDefs[i].Glyph, navDefs[i].Text)
            {
                Bounds = new Rectangle(Theme.S(10), ny, navW - Theme.S(20), Theme.S(40))
            };
            int index = i;
            item.Click += (_, _) => SelectPage(index);
            nav.Controls.Add(item);
            navItems.Add(item);
            ny += Theme.S(44);
        }

        var about = new NavItem(Glyphs.Info, "About")
        {
            Bounds = new Rectangle(Theme.S(10), ClientSize.Height - Theme.S(56), navW - Theme.S(20), Theme.S(40))
        };
        about.Click += (_, _) => showAbout(this);
        nav.Controls.Add(about);

        var pageBounds = new Rectangle(navW, 0, ClientSize.Width - navW, ClientSize.Height - footerH);
        pages.Add(BuildDevicesPage(pageBounds));
        pages.Add(BuildAudioPage(pageBounds));
        pages.Add(BuildDisplayPage(pageBounds));
        pages.Add(BuildStartupPage(pageBounds));
        foreach (var p in pages) Controls.Add(p);

        // Footer
        var footer = new Panel
        {
            Bounds = new Rectangle(navW, ClientSize.Height - footerH, ClientSize.Width - navW, footerH),
            BackColor = ContentBack
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };
        var save = new IconButton(Glyphs.Check, "Save") { Accent = true };
        var cancel = new IconButton(Glyphs.Close, "Cancel");
        int by = (footerH - save.Height) / 2;
        save.Location = new Point(footer.Width - Theme.S(24) - save.Width, by);
        cancel.Location = new Point(save.Left - Theme.S(8) - cancel.Width, by);
        save.Click += (_, _) => { CollectValues(); DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        footer.Controls.Add(save);
        footer.Controls.Add(cancel);
        Controls.Add(footer);
    }

    Panel NewPage(Rectangle bounds) => new() { Bounds = bounds, BackColor = ContentBack, AutoScroll = true, Visible = false };

    Panel BuildDevicesPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Devices", "Choose your capture card and where its sound plays.");
        b.Combo("VIDEO DEVICE", cboVideo);
        b.Combo("CAPTURE FORMAT", cboFormat);
        b.Combo("AUDIO INPUT  (the capture card's audio)", cboAudioIn);
        b.Combo("AUDIO OUTPUT", cboAudioOut);

        var refresh = new IconButton(Glyphs.Refresh, "Refresh devices");
        refresh.Click += (_, _) => RefreshDevices();
        b.AddControl(refresh);

        cboVideo.SelectedIndexChanged += (_, _) => { if (!loading) LoadFormats(cboVideo.SelectedItem as string, AppSettings.FormatAuto); };
        return page;
    }

    Panel BuildAudioPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Audio", "Tune latency, sync and volume.");
        b.Combo("LATENCY MODE", cboLatency);
        b.Row("Audio sync delay", "Delays the audio so it lines up with the video. Usually 30-60 ms.", delayStepper);
        volumeSlider.Width = Theme.S(180);
        b.Row("Volume", "Playback volume for the capture card's audio.", volumeSlider);
        return page;
    }

    Panel BuildDisplayPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Display", "Window and fullscreen behaviour.");
        b.Row("Always on top", "Keep the window above other apps.  Shortcut: T", swOnTop);
        b.Row("Keep aspect ratio", "Letterbox the picture instead of stretching it to fill the window.", swAspect);
        b.Row("Start in fullscreen", "Open straight into fullscreen.", swStartFull);
        b.Row("Hide cursor in fullscreen", "Hide the mouse pointer after 2 seconds without movement.", swHideCursor);
        return page;
    }

    Panel BuildStartupPage(Rectangle bounds)
    {
        var page = NewPage(bounds);
        var b = new PageBuilder(page);
        b.Title("Startup", "What happens when the app opens.");
        b.Row("Show splash screen", "Show the logo screen while devices load.", swSplash);
        b.Row("Start preview automatically", "Begin showing the capture card as soon as the app opens.", swAutoStart);

        var folder = new IconButton(Glyphs.Folder, "Open settings folder");
        folder.Click += (_, _) =>
        {
            try
            {
                var dir = Path.GetDirectoryName(AppSettings.FilePath)!;
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch { }
        };
        b.Gap(Theme.S(8));
        b.AddControl(folder);
        b.Note("Settings are stored in " + AppSettings.FilePath);
        return page;
    }

    void SelectPage(int index)
    {
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visible = i == index;
            navItems[i].Selected = i == index;
        }
    }

    // ---------------- Values ----------------

    void LoadValues()
    {
        loading = true;
        try
        {
            Fill(cboVideo, catalog.Video.Select(d => d.Name), catalog.ResolveVideo(working.VideoDevice));
            Fill(cboAudioIn, catalog.Inputs.Select(d => d.FriendlyName), catalog.ResolveAudioIn(working.AudioIn));
            Fill(cboAudioOut, catalog.Outputs.Select(d => d.FriendlyName), catalog.ResolveAudioOut(working.AudioOut));
            LoadFormats(cboVideo.SelectedItem as string, working.Format);

            cboLatency.Items.Clear();
            foreach (var n in AppSettings.LatencyNames) cboLatency.Items.Add(n);
            cboLatency.SelectedIndex = Math.Clamp(working.LatencyMode, 0, cboLatency.Items.Count - 1);

            delayStepper.Value = working.DelayMs;
            volumeSlider.Value = working.Volume;

            swOnTop.Checked = working.AlwaysOnTop;
            swAspect.Checked = working.KeepAspectRatio;
            swStartFull.Checked = working.StartFullscreen;
            swHideCursor.Checked = working.HideCursorInFullscreen;
            swSplash.Checked = working.ShowSplash;
            swAutoStart.Checked = working.StartOnLaunch;
        }
        finally { loading = false; }
    }

    void LoadFormats(string? videoName, string? selected)
    {
        currentFormats = catalog.Formats(videoName);
        cboFormat.Items.Clear();
        cboFormat.Items.Add("Auto  (best for this display)");
        cboFormat.Items.Add("Device default");
        foreach (var f in currentFormats) cboFormat.Items.Add(f);

        int index = 0;
        if (selected == AppSettings.FormatDefault) index = 1;
        else
        {
            int match = currentFormats.FindIndex(f => f.ToString() == selected);
            if (match >= 0) index = match + 2;
        }
        cboFormat.SelectedIndex = index;
    }

    void RefreshDevices()
    {
        CollectValues();
        catalog.Refresh();
        LoadValues();
    }

    void CollectValues()
    {
        working.VideoDevice = cboVideo.SelectedItem as string;
        working.Format = cboFormat.SelectedIndex switch
        {
            0 => AppSettings.FormatAuto,
            1 => AppSettings.FormatDefault,
            _ => (cboFormat.SelectedItem as VideoFormat)?.ToString() ?? AppSettings.FormatAuto
        };
        working.AudioIn = cboAudioIn.SelectedItem as string;
        working.AudioOut = cboAudioOut.SelectedItem as string;
        working.LatencyMode = Math.Max(0, cboLatency.SelectedIndex);
        working.DelayMs = delayStepper.Value;
        working.Volume = volumeSlider.Value;
        working.AlwaysOnTop = swOnTop.Checked;
        working.KeepAspectRatio = swAspect.Checked;
        working.StartFullscreen = swStartFull.Checked;
        working.HideCursorInFullscreen = swHideCursor.Checked;
        working.ShowSplash = swSplash.Checked;
        working.StartOnLaunch = swAutoStart.Checked;
    }

    static void Fill(ComboBox cbo, IEnumerable<string> items, string? preferred)
    {
        cbo.Items.Clear();
        foreach (var s in items) cbo.Items.Add(s);
        if (cbo.Items.Count == 0) return;
        int idx = preferred == null ? -1 : cbo.Items.IndexOf(preferred);
        cbo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
        Native.CaptionColor(Handle, Theme.Surface);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Stacks titles, labelled dropdowns and label + control rows down a page.</summary>
    sealed class PageBuilder
    {
        readonly Panel page;
        readonly int x, width;
        int y;

        public PageBuilder(Panel page)
        {
            this.page = page;
            x = Theme.S(32);
            width = page.Width - Theme.S(64) - SystemInformation.VerticalScrollBarWidth / 2;
            y = Theme.S(26);
        }

        public void Title(string title, string subtitle)
        {
            page.Controls.Add(new Label
            {
                Text = title, Font = Theme.UiBold(16f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(x, y)
            });
            y += Theme.S(36);
            page.Controls.Add(new Label
            {
                Text = subtitle, ForeColor = Theme.TextDim, AutoSize = false,
                Size = new Size(width, Theme.S(22)), Location = new Point(x, y)
            });
            y += Theme.S(38);
        }

        public void Combo(string caption, ComboBox combo)
        {
            page.Controls.Add(new Label
            {
                Text = caption, Font = Theme.UiBold(8f), ForeColor = Theme.TextDim, AutoSize = true, Location = new Point(x, y)
            });
            y += Theme.S(20);
            combo.Location = new Point(x, y);
            combo.Width = width;
            combo.Margin = Padding.Empty;
            page.Controls.Add(combo);
            y += combo.Height + Theme.S(18);
        }

        public void Row(string title, string description, Control control)
        {
            int rowH = Theme.S(58);
            int textW = width - control.Width - Theme.S(20);
            page.Controls.Add(new Label
            {
                Text = title, Font = Theme.UiBold(10f), ForeColor = Theme.Text, AutoSize = false,
                Size = new Size(textW, Theme.S(22)), Location = new Point(x, y + Theme.S(6))
            });
            page.Controls.Add(new Label
            {
                Text = description, ForeColor = Theme.TextDim, AutoSize = false, AutoEllipsis = true,
                Size = new Size(textW, Theme.S(22)), Location = new Point(x, y + Theme.S(28))
            });
            control.Location = new Point(x + width - control.Width, y + (rowH - control.Height) / 2);
            page.Controls.Add(control);

            int lineY = y + rowH + Theme.S(4);
            page.Controls.Add(new Panel { BackColor = Theme.Border, Bounds = new Rectangle(x, lineY, width, 1) });
            y = lineY + Theme.S(6);
        }

        public void AddControl(Control control)
        {
            control.Location = new Point(x - Theme.S(3), y);
            page.Controls.Add(control);
            y += control.Height + Theme.S(12);
        }

        public void Note(string text)
        {
            page.Controls.Add(new Label
            {
                Text = text, ForeColor = Theme.TextDim, Font = Theme.Ui(8.5f), AutoSize = false,
                Size = new Size(width, Theme.S(40)), Location = new Point(x, y)
            });
            y += Theme.S(44);
        }

        public void Gap(int px) => y += px;
    }
}
