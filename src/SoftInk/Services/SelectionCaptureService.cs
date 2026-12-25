using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SoftInk.Services;

/// <summary>
/// Handles global hotkeys (RegisterHotKey), optional auto-mouse selection (WH_MOUSE_LL) with fullscreen guard,
/// and full clipboard-preserving text capture (Text + Image + FileDropList) via SendInput Ctrl+C.
/// </summary>
public sealed class SelectionCaptureService : IDisposable
{
    private const int HotkeyLookupId = 0x1001;
    private const int HotkeyToggleId = 0x1002;
    private const int WmHotkey = 0x0312;

    private const int WhMouseLl = 14;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;

    private HwndSource? _hwndSource;
    private IntPtr _mouseHook = IntPtr.Zero;
    private LowLevelMouseProc? _mouseProcDelegate;
    private bool _autoMouseEnabled;
    private int _isCapturing;

    private string _currentLookupHotkey = string.Empty;
    private string _currentToggleHotkey = string.Empty;
    private bool _hotkeysSuspended;

    private POINT _mouseDownPt;
    private uint _mouseDownTick;
    private POINT _lastClickPt;
    private uint _lastClickTick;

    public bool LastLookupHotkeyRegistered { get; private set; }
    public bool LastToggleHotkeyRegistered { get; private set; }

    public event Action<string, System.Windows.Point>? TextCaptured;
    public event Action? ToggleWindowRequested;

    public void Initialize(string lookupHotkey, string toggleHotkey, bool autoMouseSelection)
    {
        var parameters = new HwndSourceParameters("SoftInkHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        UpdateHotkeys(lookupHotkey, toggleHotkey);
        SetAutoMouseSelection(autoMouseSelection);
    }

    public void SuspendHotkeys()
    {
        _hotkeysSuspended = true;
        if (_hwndSource is null) return;
        UnregisterHotKey(_hwndSource.Handle, HotkeyLookupId);
        UnregisterHotKey(_hwndSource.Handle, HotkeyToggleId);
    }

    public (bool LookupOk, bool ToggleOk) ResumeHotkeys()
    {
        _hotkeysSuspended = false;
        return UpdateHotkeys(_currentLookupHotkey, _currentToggleHotkey);
    }

    public (bool LookupOk, bool ToggleOk) UpdateHotkeys(string lookupHotkey, string toggleHotkey)
    {
        _currentLookupHotkey = lookupHotkey?.Trim() ?? string.Empty;
        _currentToggleHotkey = toggleHotkey?.Trim() ?? string.Empty;

        if (_hwndSource is null || _hotkeysSuspended) return (true, true);

        UnregisterHotKey(_hwndSource.Handle, HotkeyLookupId);
        UnregisterHotKey(_hwndSource.Handle, HotkeyToggleId);

        var ok1 = string.IsNullOrWhiteSpace(_currentLookupHotkey) ||
                  (TryParseHotkey(_currentLookupHotkey, out var mod1, out var vk1) &&
                   RegisterHotKey(_hwndSource.Handle, HotkeyLookupId, mod1 | MOD_NOREPEAT, vk1));

        var ok2 = string.IsNullOrWhiteSpace(_currentToggleHotkey) ||
                  (TryParseHotkey(_currentToggleHotkey, out var mod2, out var vk2) &&
                   RegisterHotKey(_hwndSource.Handle, HotkeyToggleId, mod2 | MOD_NOREPEAT, vk2));

        LastLookupHotkeyRegistered = ok1;
        LastToggleHotkeyRegistered = ok2;
        return (ok1, ok2);
    }

    public void SetAutoMouseSelection(bool enabled)
    {
        _autoMouseEnabled = enabled;
        if (enabled && _mouseHook == IntPtr.Zero)
        {
            _mouseProcDelegate = MouseHookCallback;
            using var curProc = Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            var modHandle = GetModuleHandle(curMod?.ModuleName);
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProcDelegate, modHandle, 0);
        }
        else if (!enabled && _mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && !_hotkeysSuspended)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyLookupId)
            {
                handled = true;
                _ = CaptureSelectionAsync(releaseAltFirst: true);
            }
            else if (id == HotkeyToggleId)
            {
                handled = true;
                ToggleWindowRequested?.Invoke();
            }
        }
        return IntPtr.Zero;
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _autoMouseEnabled && !_hotkeysSuspended)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

            if (msg == WmLButtonDown)
            {
                _mouseDownPt = info.pt;
                _mouseDownTick = info.time;
            }
            else if (msg == WmLButtonUp)
            {
                var dx = Math.Abs(info.pt.X - _mouseDownPt.X);
                var dy = Math.Abs(info.pt.Y - _mouseDownPt.Y);
                var dragDist = Math.Sqrt(dx * dx + dy * dy);
                var isDrag = dragDist >= 16 && (info.time - _mouseDownTick) < 4000;

                var dblTime = GetDoubleClickTime();
                var ddx = Math.Abs(info.pt.X - _lastClickPt.X);
                var ddy = Math.Abs(info.pt.Y - _lastClickPt.Y);
                var isDoubleClick = !isDrag && (info.time - _lastClickTick) <= dblTime && ddx <= 6 && ddy <= 6;

                _lastClickPt = info.pt;
                _lastClickTick = info.time;

                if (isDrag || isDoubleClick)
                {
                    var fg = GetForegroundWindow();
                    GetWindowThreadProcessId(fg, out var fgPid);
                    if (fgPid != (uint)Environment.ProcessId && !IsWindowFullscreen(fg))
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(55);
                            await CaptureSelectionAsync(releaseAltFirst: false);
                        });
                    }
                }
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Detects fullscreen presentations, videos, or games so auto-mouse selection never interrupts them.
    /// </summary>
    public static bool IsWindowFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;

        try
        {
            var className = new StringBuilder(64);
            if (GetClassName(hwnd, className, className.Capacity) > 0)
            {
                var cls = className.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
                    return false;
            }

            if (!GetWindowRect(hwnd, out var winRect)) return false;

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return false;

            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return false;

            var mon = mi.rcMonitor;
            return winRect.Left <= mon.Left &&
                   winRect.Top <= mon.Top &&
                   winRect.Right >= mon.Right &&
                   winRect.Bottom >= mon.Bottom;
        }
        catch
        {
            return false;
        }
    }

    private sealed class ClipboardBackup
    {
        public string? Text { get; init; }
        public BitmapSource? Image { get; init; }
        public StringCollection? FileDropList { get; init; }
    }

    public async Task CaptureSelectionAsync(bool releaseAltFirst)
    {
        if (Interlocked.CompareExchange(ref _isCapturing, 1, 0) != 0)
            return;

        try
        {
            GetCursorPos(out var cursorPt);
            var cursorPoint = new System.Windows.Point(cursorPt.X, cursorPt.Y);

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            ClipboardBackup? backup = null;
            await dispatcher.InvokeAsync(() => backup = BackupClipboardSafe());

            var seqBefore = GetClipboardSequenceNumber();

            if (releaseAltFirst)
            {
                for (var i = 0; i < 6; i++)
                {
                    if ((GetAsyncKeyState(VK_MENU) & 0x8000) == 0 && (GetAsyncKeyState(VK_SHIFT) & 0x8000) == 0)
                        break;
                    await Task.Delay(15);
                }
            }

            SendCtrlC(releaseAltFirst);

            var changed = false;
            for (var i = 0; i < 22; i++)
            {
                await Task.Delay(10);
                if (GetClipboardSequenceNumber() != seqBefore)
                {
                    changed = true;
                    break;
                }
            }

            string? captured = null;
            if (changed)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        if (System.Windows.Clipboard.ContainsText())
                            captured = System.Windows.Clipboard.GetText();
                    }
                    catch { }

                    if (backup is not null)
                    {
                        RestoreClipboardSafe(backup);
                    }
                });
            }

            if (!string.IsNullOrWhiteSpace(captured))
            {
                _ = dispatcher.BeginInvoke(() => TextCaptured?.Invoke(captured!, cursorPoint));
            }
            else if (releaseAltFirst)
            {
                _ = dispatcher.BeginInvoke(() => ToggleWindowRequested?.Invoke());
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isCapturing, 0);
        }
    }

    private static ClipboardBackup? BackupClipboardSafe()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsFileDropList())
            {
                var files = System.Windows.Clipboard.GetFileDropList();
                var copy = new StringCollection();
                foreach (var f in files)
                {
                    if (f is not null) copy.Add(f);
                }
                return new ClipboardBackup { FileDropList = copy };
            }

            if (System.Windows.Clipboard.ContainsImage())
            {
                var img = System.Windows.Clipboard.GetImage();
                if (img is not null)
                {
                    // Freeze an independent bitmap snapshot so restoring works after clipboard overwrite
                    var frozen = BitmapFrame.Create(img);
                    frozen.Freeze();
                    return new ClipboardBackup { Image = frozen };
                }
            }

            if (System.Windows.Clipboard.ContainsText())
            {
                return new ClipboardBackup { Text = System.Windows.Clipboard.GetText() };
            }
        }
        catch
        {
        }
        return null;
    }

    private static void RestoreClipboardSafe(ClipboardBackup backup)
    {
        try
        {
            if (backup.FileDropList is { Count: > 0 })
            {
                System.Windows.Clipboard.SetFileDropList(backup.FileDropList);
            }
            else if (backup.Image is not null)
            {
                System.Windows.Clipboard.SetImage(backup.Image);
            }
            else if (backup.Text is not null)
            {
                System.Windows.Clipboard.SetText(backup.Text);
            }
        }
        catch
        {
        }
    }

    private static void SendCtrlC(bool releaseModifiers)
    {
        var inputs = new List<INPUT>(8);
        if (releaseModifiers)
        {
            inputs.Add(KeyInput(VK_LMENU, keyUp: true));
            inputs.Add(KeyInput(VK_RMENU, keyUp: true));
            inputs.Add(KeyInput(VK_LSHIFT, keyUp: true));
            inputs.Add(KeyInput(VK_RSHIFT, keyUp: true));
        }

        inputs.Add(KeyInput(VK_CONTROL, keyUp: false));
        inputs.Add(KeyInput(VK_C, keyUp: false));
        inputs.Add(KeyInput(VK_C, keyUp: true));
        inputs.Add(KeyInput(VK_CONTROL, keyUp: true));

        var arr = inputs.ToArray();
        SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyInput(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };

    /// <summary>
    /// Converts a WPF Key + ModifierKeys combo into canonical string (e.g. "Ctrl+Shift+Q", "Alt+Space", "F2").
    /// </summary>
    public static string? FormatRecordedHotkey(ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System or Key.None)
        {
            return null;
        }

        var keyName = KeyToDisplayName(key);
        if (string.IsNullOrEmpty(keyName)) return null;

        var isFunctionKey = key is >= Key.F1 and <= Key.F12;
        if (modifiers == ModifierKeys.None && !isFunctionKey)
        {
            return null;
        }

        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    private static string? KeyToDisplayName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F12 => key.ToString(),
        Key.Space => "Space",
        Key.Tab => "Tab",
        Key.Oem3 => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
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
        _ => null
    };

    public static bool TryParseHotkey(string? hotkeyStr, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(hotkeyStr)) return false;

        var parts = hotkeyStr.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "ALT": modifiers |= MOD_ALT; break;
                case "CTRL":
                case "CONTROL": modifiers |= MOD_CONTROL; break;
                case "SHIFT": modifiers |= MOD_SHIFT; break;
                case "WIN": modifiers |= MOD_WIN; break;
                case "SPACE": vk = 0x20; break;
                case "TAB": vk = 0x09; break;
                case "`":
                case "OEM3": vk = 0xC0; break;
                case "-": vk = 0xBD; break;
                case "=": vk = 0xBB; break;
                case "[": vk = 0xDB; break;
                case "]": vk = 0xDD; break;
                case ";": vk = 0xBA; break;
                case "'": vk = 0xDE; break;
                case ",": vk = 0xBC; break;
                case ".": vk = 0xBE; break;
                case "/": vk = 0xBF; break;
                case "INSERT": vk = 0x2D; break;
                case "HOME": vk = 0x24; break;
                case "END": vk = 0x23; break;
                case "PAGEUP": vk = 0x21; break;
                case "PAGEDOWN": vk = 0x22; break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        vk = char.ToUpperInvariant(part[0]);
                    }
                    else if (part.StartsWith("F", StringComparison.OrdinalIgnoreCase) &&
                             int.TryParse(part[1..], out var fNum) && fNum is >= 1 and <= 12)
                    {
                        vk = (uint)(0x70 + fNum - 1);
                    }
                    break;
            }
        }

        return vk != 0;
    }

    public void Dispose()
    {
        SetAutoMouseSelection(false);
        if (_hwndSource is not null)
        {
            UnregisterHotKey(_hwndSource.Handle, HotkeyLookupId);
            UnregisterHotKey(_hwndSource.Handle, HotkeyToggleId);
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    #region Win32 Interop
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;
    private const ushort VK_C = 0x43;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    #endregion
}
