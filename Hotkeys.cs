namespace SnapShelf;

/// <summary>One global shortcut: the action it runs and its factory default.</summary>
sealed record HotkeyAction(int Id, string Key, string Name, string Default);

/// <summary>The global shortcuts and the "Ctrl+Shift+S" ⇄ (modifiers, key) conversion.</summary>
static class HotkeyMap
{
    // Id = the RegisterHotKey id handled in AppCore.OnHotkey. Key = the name stored in settings.json.
    public static readonly HotkeyAction[] All =
    {
        new(1, "region", "Capture region", "Ctrl+Shift+S"),
        new(2, "full", "Capture full screen", "Ctrl+Alt+F"),
        new(4, "last", "Capture last region again", "Ctrl+Alt+R"),
        new(6, "scroll", "Scrolling capture", "Ctrl+Alt+S"),
        new(5, "ocr", "Copy text from screen (OCR)", "Ctrl+Alt+T"),
        new(3, "history", "History", "Ctrl+Alt+H"),
    };

    public static HotkeyAction ById(int id) => All.First(a => a.Id == id);

    /// <summary>The shortcut text for an action ("" = turned off). Missing in settings = the default.</summary>
    public static string Get(Settings s, HotkeyAction a) =>
        s.Hotkeys != null && s.Hotkeys.TryGetValue(a.Key, out var v) && (v == "" || TryParse(v, out _, out _)) ? v : a.Default;

    /// <summary>Keys that are fine on their own (no Ctrl / Alt / Shift needed).</summary>
    public static bool StandsAlone(Keys k) =>
        k is >= Keys.F1 and <= Keys.F24 || k is Keys.PrintScreen or Keys.Pause or Keys.Scroll;

    static readonly (Keys Key, string Name)[] Names =
    {
        (Keys.Oemplus, "="), (Keys.OemMinus, "-"), (Keys.Oemcomma, ","), (Keys.OemPeriod, "."),
        (Keys.OemQuestion, "/"), (Keys.OemSemicolon, ";"), (Keys.OemQuotes, "'"), (Keys.OemOpenBrackets, "["),
        (Keys.OemCloseBrackets, "]"), (Keys.OemPipe, "\\"), (Keys.Oemtilde, "`"),
        (Keys.PrintScreen, "PrintScreen"), (Keys.Next, "PageDown"), (Keys.Prior, "PageUp"), (Keys.Return, "Enter"),
        (Keys.Scroll, "ScrollLock"), (Keys.Back, "Backspace"),
    };

    public static string KeyName(Keys k)
    {
        if (k is >= Keys.D0 and <= Keys.D9) return ((char)('0' + (k - Keys.D0))).ToString();
        if (k is >= Keys.NumPad0 and <= Keys.NumPad9) return "Num" + (k - Keys.NumPad0);
        foreach (var (key, name) in Names) if (key == k) return name;
        return k.ToString();
    }

    public static string Format(uint mods, Keys key)
    {
        var parts = new List<string>();
        if ((mods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & Native.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    public static uint ModsOf(Keys modifiers) =>
        (modifiers.HasFlag(Keys.Control) ? Native.MOD_CONTROL : 0) |
        (modifiers.HasFlag(Keys.Alt) ? Native.MOD_ALT : 0) |
        (modifiers.HasFlag(Keys.Shift) ? Native.MOD_SHIFT : 0);

    public static bool TryParse(string text, out uint mods, out Keys key)
    {
        mods = 0;
        key = Keys.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" style: an empty last part means the key itself is "+"; we write "=" instead, so reject.
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= Native.MOD_CONTROL; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                case "win": mods |= Native.MOD_WIN; break;
                default: return false;
            }
        }
        var last = parts[^1];
        if (last.Length == 1 && char.IsDigit(last[0])) key = Keys.D0 + (last[0] - '0');
        else if (last.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && last.Length == 4 && char.IsDigit(last[3])) key = Keys.NumPad0 + (last[3] - '0');
        else
        {
            foreach (var (k, name) in Names) if (string.Equals(name, last, StringComparison.OrdinalIgnoreCase)) key = k;
            if (key == Keys.None && (!Enum.TryParse(last, true, out key) || int.TryParse(last, out _))) return false;
        }
        if (key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return false;
        return mods != 0 || StandsAlone(key);
    }
}
