namespace CaptureViewer;

/// <summary>Floating control bar shown at the bottom of the video. Never takes focus.</summary>
internal sealed class ControlBar : FloatingPanel
{
    readonly Control[] items;

    public readonly IconButton Play = new(Glyphs.Play, "Start") { Accent = true };
    public readonly StatusPill Status = new();
    public readonly IconButton Mute = new(Glyphs.Volume);
    public readonly Slider Volume = new();
    public readonly IconButton DelayMinus = new(Glyphs.Minus);
    public readonly IconButton DelayPlus = new(Glyphs.Plus);
    public readonly Label DelayValue;
    public readonly IconButton Settings = new(Glyphs.Settings);
    public readonly IconButton FullScreen = new(Glyphs.FullScreen);

    public ControlBar() : base(noActivate: true)
    {
        DelayValue = new Label
        {
            AutoSize = false,
            Size = new Size(Theme.S(64), Theme.S(38)),
            Margin = new Padding(0, Theme.S(3), 0, Theme.S(3)),
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.Text,
            Font = Theme.UiBold(9.5f),
            Text = "0 ms"
        };

        items = new Control[]
        {
            Play, Separator(), Status, Separator(),
            Mute, Volume, Separator(),
            Caption("Audio sync"), DelayMinus, DelayValue, DelayPlus, Separator(),
            Settings, FullScreen
        };
        Controls.AddRange(items);
        Relayout();
    }

    /// <summary>Lays the controls out left to right and sizes the bar to fit them exactly.</summary>
    public void Relayout()
    {
        int pad = Theme.S(8);
        int rowHeight = items.Max(c => c.Height + c.Margin.Vertical);
        int x = pad;
        foreach (var c in items)
        {
            x += c.Margin.Left;
            c.Location = new Point(x, pad + (rowHeight - c.Height) / 2);
            x += c.Width + c.Margin.Right;
        }
        ClientSize = new Size(x + pad, rowHeight + pad * 2);
    }

    static Control Separator() => new Panel
    {
        BackColor = Theme.Border,
        Size = new Size(1, Theme.S(24)),
        Margin = new Padding(Theme.S(8), Theme.S(10), Theme.S(8), Theme.S(10))
    };

    static Label Caption(string text)
    {
        var font = Theme.Ui(9f);
        return new Label
        {
            AutoSize = false,
            Text = text,
            Font = font,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            Size = new Size(TextRenderer.MeasureText(text, font).Width + Theme.S(6), Theme.S(38)),
            Margin = new Padding(Theme.S(2), Theme.S(3), 0, Theme.S(3))
        };
    }
}

/// <summary>Device and format settings, opened from the gear button. Closes when it loses focus.</summary>
internal sealed class SettingsFlyout : FloatingPanel
{
    public readonly DarkCombo Video = new();
    public readonly DarkCombo Format = new();
    public readonly DarkCombo AudioIn = new();
    public readonly DarkCombo AudioOut = new();
    public readonly IconButton RefreshButton = new(Glyphs.Refresh, "Refresh devices");

    public SettingsFlyout() : base(noActivate: false)
    {
        int width = Theme.S(320);
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Surface,
            Location = new Point(Theme.S(20), Theme.S(16))
        };

        flow.Controls.Add(new Label
        {
            Text = "Settings", AutoSize = true, Font = Theme.UiBold(13f), ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 0, Theme.S(14))
        });

        AddField(flow, "VIDEO DEVICE", Video, width);
        AddField(flow, "FORMAT", Format, width);
        AddField(flow, "AUDIO INPUT", AudioIn, width);
        AddField(flow, "AUDIO OUTPUT", AudioOut, width);

        RefreshButton.Margin = new Padding(0, Theme.S(2), 0, Theme.S(10));
        flow.Controls.Add(RefreshButton);

        flow.Controls.Add(new Label
        {
            Text = "Space  start / stop     F  fullscreen     M  mute     Up / Down  volume",
            AutoSize = false, Size = new Size(width, Theme.S(36)),
            Font = Theme.Ui(8.5f), ForeColor = Theme.TextDim, Margin = Padding.Empty
        });

        Controls.Add(flow);
        var s = flow.GetPreferredSize(Size.Empty);
        ClientSize = new Size(s.Width + Theme.S(40), s.Height + Theme.S(32));

        Deactivate += (_, _) => Hide();
    }

    static void AddField(FlowLayoutPanel flow, string caption, DarkCombo combo, int width)
    {
        flow.Controls.Add(new Label
        {
            Text = caption, AutoSize = true, Font = Theme.UiBold(8f), ForeColor = Theme.TextDim,
            Margin = Padding.Empty
        });
        combo.Width = width;
        flow.Controls.Add(combo);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
