using System.Runtime.InteropServices;

namespace CaptureViewer;

public enum HotkeyAction
{
    StartStop, Fullscreen, Mute, VolumeUp, VolumeDown, DelayDown, DelayUp,
    AlwaysOnTop, Screenshot, Record, Settings, About,
    GlobalScreenshot, GlobalRecord
}

internal sealed record HotkeyDefinition(HotkeyAction Action, string Name, Keys Default, bool Global = false);

internal static class Hotkeys
{
    public static readonly HotkeyDefinition[] Definitions =
    {
        new(HotkeyAction.StartStop, "Start / stop preview", Keys.Space),
        new(HotkeyAction.Screenshot, "Take screenshot", Keys.S),
        new(HotkeyAction.Record, "Start / stop recording", Keys.R),
        new(HotkeyAction.Fullscreen, "Fullscreen", Keys.F),
        new(HotkeyAction.Mute, "Mute", Keys.M),
        new(HotkeyAction.VolumeUp, "Volume up", Keys.Up),
        new(HotkeyAction.VolumeDown, "Volume down", Keys.Down),
        new(HotkeyAction.DelayDown, "Audio delay -10 ms", Keys.OemOpenBrackets),
        new(HotkeyAction.DelayUp, "Audio delay +10 ms", Keys.OemCloseBrackets),
        new(HotkeyAction.AlwaysOnTop, "Always on top", Keys.T),
        new(HotkeyAction.Settings, "Open settings", Keys.Control | Keys.Oemcomma),
        new(HotkeyAction.About, "About", Keys.F1),
        new(HotkeyAction.GlobalScreenshot, "Screenshot (from any app)", Keys.Control | Keys.Alt | Keys.S, Global: true),
        new(HotkeyAction.GlobalRecord, "Record (from any app)", Keys.Control | Keys.Alt | Keys.R, Global: true),
    };

    public static Keys Default(HotkeyAction action) =>
        Definitions.FirstOrDefault(d => d.Action == action)?.Default ?? Keys.None;

    public static bool IsModifierOnly(Keys code) => code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu
        or Keys.LControlKey or Keys.RControlKey or Keys.LShiftKey or Keys.RShiftKey
        or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin or Keys.None;

    /// <summary>Readable name, e.g. "Ctrl+Shift+S", "Space", "[".</summary>
    public static string Format(Keys keys)
    {
        if (keys == Keys.None) return "Not set";
        var parts = new List<string>();
        if (keys.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (keys.HasFlag(Keys.Shift)) parts.Add("Shift");
        if (keys.HasFlag(Keys.Alt)) parts.Add("Alt");
        parts.Add(KeyName(keys & Keys.KeyCode));
        return string.Join("+", parts);
    }

    static string KeyName(Keys code) => code switch
    {
        >= Keys.D0 and <= Keys.D9 => ((int)(code - Keys.D0)).ToString(),
        >= Keys.NumPad0 and <= Keys.NumPad9 => "Num " + (int)(code - Keys.NumPad0),
        Keys.Oemcomma => ",",
        Keys.OemPeriod => ".",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.OemQuestion => "/",
        Keys.OemPipe => "\\",
        Keys.Oemtilde => "`",
        Keys.Return => "Enter",
        Keys.Back => "Backspace",
        Keys.Next => "Page Down",
        Keys.Prior => "Page Up",
        Keys.Capital => "Caps Lock",
        Keys.Snapshot => "Print Screen",
        _ => code.ToString()
    };

    // ---------------- Global (system-wide) hotkeys ----------------

    public const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    /// <summary>Registers a system-wide hotkey. The id is the action's numeric value.</summary>
    public static bool RegisterGlobal(IntPtr hwnd, HotkeyAction action, Keys keys)
    {
        if (keys == Keys.None) return true;
        uint mods = 0x4000; // MOD_NOREPEAT
        if (keys.HasFlag(Keys.Alt)) mods |= 0x1;
        if (keys.HasFlag(Keys.Control)) mods |= 0x2;
        if (keys.HasFlag(Keys.Shift)) mods |= 0x4;
        return RegisterHotKey(hwnd, (int)action + 1, mods, (uint)(keys & Keys.KeyCode));
    }

    public static void UnregisterGlobal(IntPtr hwnd, HotkeyAction action) => UnregisterHotKey(hwnd, (int)action + 1);

    public static HotkeyAction? ActionFromId(int id) =>
        Enum.IsDefined(typeof(HotkeyAction), id - 1) ? (HotkeyAction)(id - 1) : null;
}

/// <summary>Click, then press a key combination to assign it. Backspace/Delete clears, Esc cancels.</summary>
internal sealed class HotkeyBox : Control
{
    readonly Font font = Theme.UiBold(9.5f);
    Keys value;
    bool capturing, hover;

    public HotkeyBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Size = new Size(Theme.S(170), Theme.S(32));
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public event EventHandler? ValueChanged;
    public bool AllowPlainKeys { get; set; } = true; // false for global hotkeys: require Ctrl/Alt

    public Keys Value
    {
        get => value;
        set
        {
            if (this.value == value) return;
            this.value = value;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
        capturing = true;
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        capturing = false;
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => capturing || base.IsInputKey(keyData);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!capturing) return base.ProcessCmdKey(ref msg, keyData);

        var code = keyData & Keys.KeyCode;
        if (Hotkeys.IsModifierOnly(code)) return true;

        if (keyData == Keys.Escape) { capturing = false; Invalidate(); return true; }
        if (keyData is Keys.Back or Keys.Delete) { Value = Keys.None; capturing = false; Invalidate(); return true; }

        bool hasModifier = (keyData & (Keys.Control | Keys.Alt)) != 0;
        if (!AllowPlainKeys && !hasModifier) return true; // wait for a combination

        Value = keyData;
        capturing = false;
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var b = new SolidBrush(capturing ? Theme.Hover : hover ? Theme.Hover : Theme.SurfaceRaised))
        using (var p = Theme.RoundRect(r, Theme.S(8)))
        {
            g.FillPath(b, p);
            using var pen = new Pen(capturing ? Theme.Accent : Theme.Border, capturing ? 2f : 1f);
            g.DrawPath(pen, p);
        }

        string text = capturing ? (AllowPlainKeys ? "Press a key..." : "Press Ctrl/Alt + key...") : Hotkeys.Format(value);
        TextRenderer.DrawText(g, text, font, ClientRectangle,
            capturing || value == Keys.None ? Theme.TextDim : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) font.Dispose();
        base.Dispose(disposing);
    }
}
