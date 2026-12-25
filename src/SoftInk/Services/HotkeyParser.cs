using System.Windows.Input;

namespace SoftInk.Services;

public enum HotkeyKind
{
    None = 0,
    StandardKeyboard = 1,
    DoubleTapModifier = 2,
    DoubleTapCtrlC = 3,
    MouseButton = 4
}

public enum HotkeyMouseTrigger
{
    None = 0,
    Middle = 1,
    XButton1 = 2, // Mouse4 (Back side button)
    XButton2 = 3  // Mouse5 (Forward side button)
}

public enum DoubleTapModifierKind
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 3
}

/// <summary>
/// Parsed representation of any user-configured SoftInk shortcut:
/// - Standard keyboard combos (Ctrl/Alt/Shift/Win + key, or single safe keys F1-F24 / Nav / NumPad / `)
/// - Zero-conflict double-tap modifiers (Ctrl×2, Alt×2, Shift×2)
/// - Zero-conflict double-copy (Ctrl+C×2)
/// - Mouse middle / side buttons (MouseMiddle, Mouse4, Mouse5, with optional modifiers)
/// </summary>
public sealed record HotkeyBinding(
    HotkeyKind Kind,
    string Canonical,
    uint Win32Modifiers,
    uint VirtualKey,
    DoubleTapModifierKind DoubleTapModifier = DoubleTapModifierKind.None,
    HotkeyMouseTrigger MouseTrigger = HotkeyMouseTrigger.None
);

public static class HotkeyParser
{
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;

    public static bool TryParse(string? raw, out HotkeyBinding binding)
    {
        binding = new HotkeyBinding(HotkeyKind.None, string.Empty, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim();
        var upper = trimmed.ToUpperInvariant().Replace(" ", string.Empty);

        // 1. Double-tap single modifiers: Ctrl×2 / Ctrlx2 / DoubleCtrl, Alt×2, Shift×2
        switch (upper)
        {
            case "CTRL×2":
            case "CTRLX2":
            case "CTRL+CTRL":
            case "DOUBLECTRL":
                binding = new HotkeyBinding(HotkeyKind.DoubleTapModifier, "Ctrl×2", 0, 0, DoubleTapModifierKind.Ctrl);
                return true;

            case "ALT×2":
            case "ALTX2":
            case "ALT+ALT":
            case "DOUBLEALT":
                binding = new HotkeyBinding(HotkeyKind.DoubleTapModifier, "Alt×2", 0, 0, DoubleTapModifierKind.Alt);
                return true;

            case "SHIFT×2":
            case "SHIFTX2":
            case "SHIFT+SHIFT":
            case "DOUBLESHIFT":
                binding = new HotkeyBinding(HotkeyKind.DoubleTapModifier, "Shift×2", 0, 0, DoubleTapModifierKind.Shift);
                return true;

            case "CTRL+C×2":
            case "CTRL+CX2":
            case "CTRL+C+C":
            case "DOUBLECOPY":
                binding = new HotkeyBinding(HotkeyKind.DoubleTapCtrlC, "Ctrl+C×2", MOD_CONTROL, 'C');
                return true;
        }

        // 2. Parse modifiers + key OR mouse trigger
        uint modifiers = 0;
        uint vk = 0;
        var mouseTrigger = HotkeyMouseTrigger.None;
        string? triggerName = null;

        var parts = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var rawPart in parts)
        {
            var part = rawPart.ToUpperInvariant();
            switch (part)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= MOD_WIN;
                    break;

                // Mouse buttons
                case "MOUSEMIDDLE":
                case "MIDDLECLICK":
                case "MBUTTON":
                    mouseTrigger = HotkeyMouseTrigger.Middle;
                    triggerName = "MouseMiddle";
                    break;
                case "MOUSE4":
                case "XBUTTON1":
                    mouseTrigger = HotkeyMouseTrigger.XButton1;
                    triggerName = "Mouse4";
                    break;
                case "MOUSE5":
                case "XBUTTON2":
                    mouseTrigger = HotkeyMouseTrigger.XButton2;
                    triggerName = "Mouse5";
                    break;

                default:
                    if (TryParseKeyToken(rawPart, out var parsedVk, out var canonicalKey))
                    {
                        vk = parsedVk;
                        triggerName = canonicalKey;
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        if (mouseTrigger != HotkeyMouseTrigger.None)
        {
            var canonical = BuildCanonical(modifiers, triggerName!);
            binding = new HotkeyBinding(HotkeyKind.MouseButton, canonical, modifiers, 0, MouseTrigger: mouseTrigger);
            return true;
        }

        if (vk == 0 || string.IsNullOrEmpty(triggerName))
            return false;

        var stdCanonical = BuildCanonical(modifiers, triggerName);
        binding = new HotkeyBinding(HotkeyKind.StandardKeyboard, stdCanonical, modifiers, vk);
        return true;
    }

    /// <summary>
    /// Formats any canonical hotkey string into an elegant, human-readable label for keycaps & recorder boxes.
    /// </summary>
    public static string FormatForDisplay(string? hotkeyStr)
    {
        if (string.IsNullOrWhiteSpace(hotkeyStr)) return string.Empty;
        if (!TryParse(hotkeyStr, out var b)) return hotkeyStr.Replace("+", " + ");

        return b.Kind switch
        {
            HotkeyKind.DoubleTapModifier => b.DoubleTapModifier switch
            {
                DoubleTapModifierKind.Ctrl => "双击 Ctrl",
                DoubleTapModifierKind.Alt => "双击 Alt",
                DoubleTapModifierKind.Shift => "双击 Shift",
                _ => b.Canonical
            },
            HotkeyKind.DoubleTapCtrlC => "双击 Ctrl + C",
            HotkeyKind.MouseButton => FormatMouseDisplay(b.Win32Modifiers, b.MouseTrigger),
            _ => b.Canonical.Replace("+", " + ")
        };
    }

    private static string FormatMouseDisplay(uint mods, HotkeyMouseTrigger mouse)
    {
        var mouseName = mouse switch
        {
            HotkeyMouseTrigger.Middle => "鼠标中键",
            HotkeyMouseTrigger.XButton1 => "鼠标侧键 1",
            HotkeyMouseTrigger.XButton2 => "鼠标侧键 2",
            _ => "鼠标键"
        };

        var parts = FormatModifierParts(mods);
        parts.Add(mouseName);
        return string.Join(" + ", parts);
    }

    /// <summary>
    /// Formats a WPF ModifierKeys + Key recording attempt.
    /// Allows ANY Ctrl/Alt/Win combo, Shift + non-typing keys, and single safe keys (F1-F24, Nav, NumPad, `).
    /// Returns a friendly rejection hint when a bare typing key (e.g. 'A' or 'Shift+A') would break normal typing.
    /// </summary>
    public static (string? Canonical, string? Hint, bool IsPendingDoubleCopy) EvaluateKeyRecording(
        ModifierKeys modifiers,
        Key key)
    {
        if (IsModifierKey(key) || key is Key.System or Key.None)
        {
            return (null, null, false);
        }

        var keyName = KeyToCanonicalName(key);
        if (string.IsNullOrEmpty(keyName))
        {
            return (null, "暂不支持该按键，请换用其他键位", false);
        }

        // Protect Windows standard Copy: pressing Ctrl+C once prompts for Ctrl+C×2!
        if (modifiers == ModifierKeys.Control && key == Key.C)
        {
            return (null, "再按一次 Ctrl+C 绑定双击复制", true);
        }

        var hasCommandMod = modifiers.HasFlag(ModifierKeys.Control) ||
                            modifiers.HasFlag(ModifierKeys.Alt) ||
                            modifiers.HasFlag(ModifierKeys.Windows);

        var isSafeBareKey = IsSafeSingleTriggerKey(key);
        var isSafeWithShiftOnly = isSafeBareKey || key is Key.Space or Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right;

        if (!hasCommandMod)
        {
            if (modifiers == ModifierKeys.None && !isSafeBareKey)
            {
                return (null, "请搭配 Ctrl/Alt/Win，或用 F1–F12 / 小键盘 / 双击 Ctrl / 鼠标侧键", false);
            }
            if (modifiers == ModifierKeys.Shift && !isSafeWithShiftOnly)
            {
                return (null, "Shift+字母会影响大写输入，请加 Ctrl/Alt 或用双击 Shift", false);
            }
        }

        var win32Mods = ToWin32Modifiers(modifiers);
        return (BuildCanonical(win32Mods, keyName), null, false);
    }

    public static string? FormatMouseRecording(ModifierKeys modifiers, MouseButton button)
    {
        var name = button switch
        {
            MouseButton.Middle => "MouseMiddle",
            MouseButton.XButton1 => "Mouse4",
            MouseButton.XButton2 => "Mouse5",
            _ => null
        };
        if (name is null) return null;

        return BuildCanonical(ToWin32Modifiers(modifiers), name);
    }

    public static string FormatLiveModifiers(ModifierKeys modifiers)
    {
        var parts = FormatModifierParts(ToWin32Modifiers(modifiers));
        return parts.Count == 0 ? "按下快捷键 / 双击 Ctrl / 鼠标侧键" : string.Join(" + ", parts) + " + ...";
    }

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    public static DoubleTapModifierKind GetDoubleTapModifier(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => DoubleTapModifierKind.Ctrl,
        Key.LeftAlt or Key.RightAlt => DoubleTapModifierKind.Alt,
        Key.LeftShift or Key.RightShift => DoubleTapModifierKind.Shift,
        _ => DoubleTapModifierKind.None
    };

    public static string ToCanonicalDoubleTap(DoubleTapModifierKind mod) => mod switch
    {
        DoubleTapModifierKind.Ctrl => "Ctrl×2",
        DoubleTapModifierKind.Alt => "Alt×2",
        DoubleTapModifierKind.Shift => "Shift×2",
        _ => string.Empty
    };

    public static uint ToWin32Modifiers(ModifierKeys modifiers)
    {
        uint m = 0;
        if (modifiers.HasFlag(ModifierKeys.Control)) m |= MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Alt)) m |= MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Shift)) m |= MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) m |= MOD_WIN;
        return m;
    }

    private static bool IsSafeSingleTriggerKey(Key key) => key is
        (>= Key.F1 and <= Key.F24) or
        (>= Key.NumPad0 and <= Key.NumPad9) or
        Key.Add or Key.Subtract or Key.Multiply or Key.Divide or Key.Decimal or
        Key.Insert or Key.Home or Key.End or Key.PageUp or Key.PageDown or
        Key.Pause or Key.Scroll or Key.Oem3;

    private static List<string> FormatModifierParts(uint mods)
    {
        var parts = new List<string>(4);
        if ((mods & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((mods & MOD_ALT) != 0) parts.Add("Alt");
        if ((mods & MOD_SHIFT) != 0) parts.Add("Shift");
        if ((mods & MOD_WIN) != 0) parts.Add("Win");
        return parts;
    }

    private static string BuildCanonical(uint mods, string triggerName)
    {
        var parts = FormatModifierParts(mods);
        parts.Add(triggerName);
        return string.Join("+", parts);
    }

    private static string? KeyToCanonicalName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "NumPad" + (key - Key.NumPad0),
        Key.Add => "NumPad+",
        Key.Subtract => "NumPad-",
        Key.Multiply => "NumPad*",
        Key.Divide => "NumPad/",
        Key.Decimal => "NumPad.",
        Key.Space => "Space",
        Key.Tab => "Tab",
        Key.Oem3 => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.Oem5 => "\\",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.Insert => "Insert",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Pause => "Pause",
        Key.Scroll => "ScrollLock",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        _ => null
    };

    private static bool TryParseKeyToken(string rawPart, out uint vk, out string canonical)
    {
        vk = 0;
        canonical = string.Empty;
        var up = rawPart.ToUpperInvariant();

        switch (up)
        {
            case "SPACE": vk = 0x20; canonical = "Space"; return true;
            case "TAB": vk = 0x09; canonical = "Tab"; return true;
            case "`":
            case "~":
            case "OEM3": vk = 0xC0; canonical = "`"; return true;
            case "-": vk = 0xBD; canonical = "-"; return true;
            case "=": vk = 0xBB; canonical = "="; return true;
            case "[": vk = 0xDB; canonical = "["; return true;
            case "]": vk = 0xDD; canonical = "]"; return true;
            case "\\":
            case "OEM5": vk = 0xDC; canonical = "\\"; return true;
            case ";": vk = 0xBA; canonical = ";"; return true;
            case "'": vk = 0xDE; canonical = "'"; return true;
            case ",": vk = 0xBC; canonical = ","; return true;
            case ".": vk = 0xBE; canonical = "."; return true;
            case "/": vk = 0xBF; canonical = "/"; return true;
            case "INSERT": vk = 0x2D; canonical = "Insert"; return true;
            case "HOME": vk = 0x24; canonical = "Home"; return true;
            case "END": vk = 0x23; canonical = "End"; return true;
            case "PAGEUP": vk = 0x21; canonical = "PageUp"; return true;
            case "PAGEDOWN": vk = 0x22; canonical = "PageDown"; return true;
            case "PAUSE": vk = 0x13; canonical = "Pause"; return true;
            case "SCROLLLOCK":
            case "SCROLL": vk = 0x91; canonical = "ScrollLock"; return true;
            case "UP": vk = 0x26; canonical = "Up"; return true;
            case "DOWN": vk = 0x28; canonical = "Down"; return true;
            case "LEFT": vk = 0x25; canonical = "Left"; return true;
            case "RIGHT": vk = 0x27; canonical = "Right"; return true;
            case "NUMPAD+": vk = 0x6B; canonical = "NumPad+"; return true;
            case "NUMPAD-": vk = 0x6D; canonical = "NumPad-"; return true;
            case "NUMPAD*": vk = 0x6A; canonical = "NumPad*"; return true;
            case "NUMPAD/": vk = 0x6F; canonical = "NumPad/"; return true;
            case "NUMPAD.": vk = 0x6E; canonical = "NumPad."; return true;
        }

        if (up.Length == 1 && char.IsLetterOrDigit(up[0]))
        {
            vk = up[0];
            canonical = up;
            return true;
        }

        if (up.StartsWith("F", StringComparison.Ordinal) &&
            int.TryParse(up[1..], out var fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + fNum - 1);
            canonical = $"F{fNum}";
            return true;
        }

        if (up.StartsWith("NUMPAD", StringComparison.Ordinal) &&
            up.Length == 7 &&
            up[6] is >= '0' and <= '9')
        {
            vk = (uint)(0x60 + (up[6] - '0'));
            canonical = $"NumPad{up[6]}";
            return true;
        }

        return false;
    }
}
