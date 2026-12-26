using System.Drawing.Drawing2D;

namespace NexaRemote.App;

internal enum KeyboardShortcutAction
{
    UseRemoteMouse,
    ExitPrivacyMode,
    PreviousMonitor,
    NextMonitor,
    ToggleFullscreen,
    FloatingToolbar,
    MuteAudio,
    BossKey,
    SendCtrlAltDelete,
    OpenFileTransfer,
    PrivacyOverlay,
    Disconnect,
    SwitchRemoteWindow,
    NetworkStatus,
    MiniWindow,
    ViewControlMode,
    ShowHideToolbar,
    ToggleAnnotation,
}

internal sealed record KeyboardShortcutDefinition(
    KeyboardShortcutAction Action,
    string Id,
    string Label,
    string DefaultChord);

internal static class KeyboardShortcutCatalog
{
    public static readonly KeyboardShortcutDefinition[] Definitions =
    [
        new(
            KeyboardShortcutAction.UseRemoteMouse,
            "UseRemoteMouse",
            "Use remote mouse / Release mouse",
            "Ctrl+Alt+Enter"),
        new(
            KeyboardShortcutAction.ExitPrivacyMode,
            "ExitPrivacyMode",
            "Exit Privacy Mode (Host)",
            "Ctrl+Alt+P"),
        new(
            KeyboardShortcutAction.PreviousMonitor,
            "PreviousMonitor",
            "Switch to previous monitor",
            "Ctrl+Alt+Left"),
        new(
            KeyboardShortcutAction.NextMonitor,
            "NextMonitor",
            "Switch to next monitor",
            "Ctrl+Alt+Right"),
        new(
            KeyboardShortcutAction.ToggleFullscreen,
            "ToggleFullscreen",
            "Toggle fullscreen",
            "Ctrl+Alt+F"),
        new(
            KeyboardShortcutAction.FloatingToolbar,
            "FloatingToolbar",
            "Show / Hide floating toolbar",
            "Ctrl+Alt+G"),
        new(
            KeyboardShortcutAction.MuteAudio,
            "MuteAudio",
            "Mute / Unmute controller audio",
            ""),
        new(
            KeyboardShortcutAction.BossKey,
            "BossKey",
            "Boss key (hide / show all client windows)",
            ""),
        new(
            KeyboardShortcutAction.SendCtrlAltDelete,
            "SendCtrlAltDelete",
            "Send Ctrl+Alt+Delete",
            ""),
        new(
            KeyboardShortcutAction.OpenFileTransfer,
            "OpenFileTransfer",
            "Open file transfer",
            ""),
        new(
            KeyboardShortcutAction.PrivacyOverlay,
            "PrivacyOverlay",
            "Toggle Privacy Overlay",
            ""),
        new(
            KeyboardShortcutAction.Disconnect,
            "Disconnect",
            "Disconnect immediately",
            ""),
        new(
            KeyboardShortcutAction.SwitchRemoteWindow,
            "SwitchRemoteWindow",
            "Switch remote window",
            ""),
        new(
            KeyboardShortcutAction.NetworkStatus,
            "NetworkStatus",
            "Show / Hide network status",
            ""),
        new(
            KeyboardShortcutAction.MiniWindow,
            "MiniWindow",
            "Enter / Exit mini window",
            "Ctrl+Alt+U"),
        new(
            KeyboardShortcutAction.ViewControlMode,
            "ViewControlMode",
            "Switch between view and control modes",
            "Alt+Shift+V"),
        new(
            KeyboardShortcutAction.ShowHideToolbar,
            "ShowHideToolbar",
            "Show or hide the toolbar",
            "Ctrl+\\"),
        new(
            KeyboardShortcutAction.ToggleAnnotation,
            "ToggleAnnotation",
            "Toggle annotation",
            "Alt+Shift+D"),
    ];

    public static Dictionary<string, string> CreateDefaults()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in Definitions)
        {
            result[definition.Id] = definition.DefaultChord;
        }

        return result;
    }

    public static Dictionary<string, string> Resolve(
        IReadOnlyDictionary<string, string>? stored)
    {
        var result = CreateDefaults();
        if (stored is null)
        {
            return result;
        }

        foreach (var pair in stored)
        {
            if (result.ContainsKey(pair.Key))
            {
                result[pair.Key] = pair.Value?.Trim() ?? string.Empty;
            }
        }

        return result;
    }

    public static KeyboardShortcutDefinition? Find(string id) =>
        Definitions.FirstOrDefault(definition =>
            string.Equals(definition.Id, id, StringComparison.Ordinal));

    public static KeyboardShortcutDefinition? FindByChord(
        IReadOnlyDictionary<string, string> shortcuts,
        ShortcutChord chord)
    {
        if (chord.IsEmpty)
        {
            return null;
        }

        var formatted = chord.Format();
        foreach (var definition in Definitions)
        {
            if (shortcuts.TryGetValue(definition.Id, out var value) &&
                ShortcutChord.TryParse(value, out var candidate) &&
                candidate == chord)
            {
                return definition;
            }
        }

        return null;
    }
}

[Flags]
internal enum ShortcutModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
    Windows = 8,
}

internal readonly record struct ShortcutChord(ShortcutModifiers Modifiers, Keys Key)
{
    private static readonly IReadOnlyDictionary<string, Keys> NamedKeys =
        new Dictionary<string, Keys>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enter"] = Keys.Enter,
            ["Return"] = Keys.Enter,
            ["Space"] = Keys.Space,
            ["Left"] = Keys.Left,
            ["Right"] = Keys.Right,
            ["Up"] = Keys.Up,
            ["Down"] = Keys.Down,
            ["Home"] = Keys.Home,
            ["End"] = Keys.End,
            ["PageUp"] = Keys.PageUp,
            ["PageDown"] = Keys.PageDown,
            ["Insert"] = Keys.Insert,
            ["Delete"] = Keys.Delete,
            ["\\"] = Keys.OemPipe,
            ["Backslash"] = Keys.OemPipe,
            ["-"] = Keys.OemMinus,
            ["="] = Keys.Oemplus,
            ["["] = Keys.OemOpenBrackets,
            ["]"] = Keys.Oem6,
            [";"] = Keys.Oem1,
            ["'"] = Keys.Oem7,
            [","] = Keys.Oemcomma,
            ["."] = Keys.OemPeriod,
            ["/"] = Keys.OemQuestion,
            ["`"] = Keys.Oemtilde,
        };

    public bool IsEmpty => Key == Keys.None;

    public static ShortcutChord Empty => new(ShortcutModifiers.None, Keys.None);

    public static ShortcutChord FromKeyEvent(Keys keyCode, Keys modifiers)
    {
        var modifierFlags = ShortcutModifiers.None;
        if ((modifiers & Keys.Control) != 0)
        {
            modifierFlags |= ShortcutModifiers.Control;
        }
        if ((modifiers & Keys.Alt) != 0)
        {
            modifierFlags |= ShortcutModifiers.Alt;
        }
        if ((modifiers & Keys.Shift) != 0)
        {
            modifierFlags |= ShortcutModifiers.Shift;
        }

        var key = StripModifiers(keyCode);
        return IsModifierKey(key)
            ? new ShortcutChord(modifierFlags, Keys.None)
            : new ShortcutChord(modifierFlags, key);
    }

    public static bool TryParse(string? text, out ShortcutChord chord)
    {
        chord = Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var modifiers = ShortcutModifiers.None;
        var key = Keys.None;
        foreach (var rawToken in text.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = rawToken.Trim();
            if (token.Length == 0)
            {
                continue;
            }

            switch (token.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ShortcutModifiers.Control;
                    continue;
                case "alt":
                    modifiers |= ShortcutModifiers.Alt;
                    continue;
                case "shift":
                    modifiers |= ShortcutModifiers.Shift;
                    continue;
                case "win":
                case "windows":
                    modifiers |= ShortcutModifiers.Windows;
                    continue;
            }

            if (!TryParseKey(token, out key))
            {
                return false;
            }
        }

        if (key == Keys.None)
        {
            return false;
        }

        chord = new ShortcutChord(modifiers, key);
        return true;
    }

    public string Format()
    {
        if (IsEmpty)
        {
            return string.Empty;
        }

        var tokens = new List<string>(5);
        if ((Modifiers & ShortcutModifiers.Control) != 0)
        {
            tokens.Add("Ctrl");
        }
        if ((Modifiers & ShortcutModifiers.Alt) != 0)
        {
            tokens.Add("Alt");
        }
        if ((Modifiers & ShortcutModifiers.Shift) != 0)
        {
            tokens.Add("Shift");
        }
        if ((Modifiers & ShortcutModifiers.Windows) != 0)
        {
            tokens.Add("Win");
        }

        tokens.Add(KeyToken(Key));
        return string.Join('+', tokens);
    }

    public IReadOnlyList<string> Keycaps()
    {
        if (IsEmpty)
        {
            return [];
        }

        var caps = new List<string>(5);
        if ((Modifiers & ShortcutModifiers.Control) != 0)
        {
            caps.Add("Ctrl");
        }
        if ((Modifiers & ShortcutModifiers.Alt) != 0)
        {
            caps.Add("Alt");
        }
        if ((Modifiers & ShortcutModifiers.Shift) != 0)
        {
            caps.Add("Shift");
        }
        if ((Modifiers & ShortcutModifiers.Windows) != 0)
        {
            caps.Add("Win");
        }

        caps.Add(KeyDisplay(Key));
        return caps;
    }

    public static bool IsAssignable(
        ShortcutChord chord,
        out string error)
    {
        error = string.Empty;
        if (chord.IsEmpty || IsModifierKey(chord.Key))
        {
            error = "Key not assignable";
            return false;
        }

        if (!IsKnownKey(chord.Key))
        {
            error = "Key not assignable";
            return false;
        }

        if (chord.Modifiers == ShortcutModifiers.None && !IsFunctionKey(chord.Key))
        {
            error = "Key not assignable";
            return false;
        }

        return true;
    }

    private static Keys StripModifiers(Keys key)
    {
        key &= ~Keys.Modifiers;
        return key;
    }

    public static bool IsModifierKey(Keys key) =>
        key is Keys.None or Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or
            Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey or Keys.Menu or
            Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

    private static bool IsFunctionKey(Keys key) => key is >= Keys.F1 and <= Keys.F24;

    private static bool IsKnownKey(Keys key)
    {
        if (key is Keys.CapsLock or Keys.NumLock or Keys.Scroll or Keys.Escape or Keys.Tab or
            Keys.Back or Keys.ProcessKey or Keys.Apps or Keys.KanaMode or Keys.HanjaMode or
            Keys.JunjaMode or Keys.FinalMode or Keys.HangulMode)
        {
            return false;
        }

        return TryParseKey(KeyToken(key), out var parsed) && parsed == key;
    }

    private static bool TryParseKey(string token, out Keys key)
    {
        key = Keys.None;
        if (token.Length == 1)
        {
            var upper = char.ToUpperInvariant(token[0]);
            if (upper is >= 'A' and <= 'Z')
            {
                key = (Keys)upper;
                return true;
            }
            if (upper is >= '0' and <= '9')
            {
                key = Keys.D0 + (upper - '0');
                return true;
            }
            if (token[0] == '\\')
            {
                key = Keys.OemPipe;
                return true;
            }
        }

        if (NamedKeys.TryGetValue(token, out key))
        {
            return true;
        }

        if (token.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(token[6..], out var numPad) &&
            numPad is >= 0 and <= 9)
        {
            key = Keys.NumPad0 + numPad;
            return true;
        }

        return Enum.TryParse(token, ignoreCase: true, out key) && key != Keys.None;
    }

    private static string KeyToken(Keys key)
    {
        if (key is >= Keys.A and <= Keys.Z)
        {
            return key.ToString();
        }
        if (key is >= Keys.D0 and <= Keys.D9)
        {
            return ((char)('0' + (key - Keys.D0))).ToString();
        }
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9)
        {
            return "NumPad" + (key - Keys.NumPad0);
        }
        if (key is >= Keys.F1 and <= Keys.F24)
        {
            return key.ToString();
        }

        return key switch
        {
            Keys.OemPipe => "\\",
            Keys.OemMinus => "-",
            Keys.Oemplus => "=",
            Keys.OemOpenBrackets => "[",
            Keys.Oem6 => "]",
            Keys.Oem1 => ";",
            Keys.Oem7 => "'",
            Keys.Oemcomma => ",",
            Keys.OemPeriod => ".",
            Keys.OemQuestion => "/",
            Keys.Oemtilde => "`",
            _ => key.ToString(),
        };
    }

    private static string KeyDisplay(Keys key) =>
        key switch
        {
            Keys.Left => "\u2190",
            Keys.Right => "\u2192",
            Keys.Up => "\u2191",
            Keys.Down => "\u2193",
            Keys.Enter => "Enter",
            Keys.Space => "Space",
            Keys.PageUp => "Page Up",
            Keys.PageDown => "Page Down",
            Keys.OemPipe => "\\",
            _ => KeyToken(key),
        };
}

internal static class ShortcutChipPainter
{
    public static readonly Color Fill = Color.FromArgb(222, 240, 255);
    public static readonly Color Text = Color.FromArgb(58, 123, 252);
    public const int Height = 24;
    public const int Gap = 4;

    public static int Measure(
        string label,
        Font font,
        int horizontalPadding = 10,
        int minimumWidth = 28) =>
        Math.Max(
            minimumWidth,
            TextRenderer.MeasureText(label, font).Width + horizontalPadding);

    public static int TotalWidth(
        IReadOnlyList<string> labels,
        Font font,
        int gap = Gap,
        int horizontalPadding = 10,
        int minimumWidth = 28)
    {
        if (labels.Count == 0)
        {
            return 0;
        }

        var width = 0;
        foreach (var label in labels)
        {
            width += Measure(label, font, horizontalPadding, minimumWidth);
        }

        return width + (labels.Count - 1) * gap;
    }

    public static void Draw(
        Graphics graphics,
        Font font,
        string label,
        int x,
        int y,
        int height,
        int horizontalPadding = 10,
        int minimumWidth = 28,
        float radius = 4f)
    {
        var width = Measure(label, font, horizontalPadding, minimumWidth);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = AppTheme.RoundedRect(
                   new RectangleF(x + 0.5f, y + 0.5f, width - 1f, height - 1f),
                   radius))
        using (var fill = new SolidBrush(Fill))
        {
            graphics.FillPath(fill, path);
        }

        TextRenderer.DrawText(
            graphics,
            label,
            font,
            new Rectangle(x, y, width, height),
            Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }
}
