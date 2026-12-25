using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Interop;

namespace SoftInk.Services;

public enum HotkeyRegistrationState
{
    Unset = 0,
    Active = 1,
    Occupied = 2,
    Duplicate = 3,
    Invalid = 4
}

/// <summary>
/// High-speed unified global hotkey &amp; selection capture engine:
/// - Zero-stall native Win32 clipboard capture (&lt;1ms backup/read; async post-popup restore)
/// - Atomic SendInput Ctrl+C without 180ms finger-lift stalls, high-res 2ms polling + smart retry
/// - Standard combos (RegisterHotKey), zero-conflict double-tap modifiers &amp; Ctrl+C×2 (WH_KEYBOARD_LL),
///   and mouse middle/side buttons + optional auto-mouse selection (WH_MOUSE_LL with fullscreen guard)
/// </summary>
public sealed class SelectionCaptureService : IDisposable
{
    private const int HotkeyLookupId = 0x1001;
    private const int HotkeyToggleId = 0x1002;
    private const int WmHotkey = 0x0312;

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMButtonDown = 0x0207;
    private const int WmXButtonDown = 0x020B;

    private const uint DoubleTapWindowMs = 420;

    private HwndSource? _hwndSource;
    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;
    private LowLevelHookProc? _keyboardProcDelegate;
    private LowLevelHookProc? _mouseProcDelegate;

    private bool _autoMouseEnabled;
    private int _isCapturing;

    private string _currentLookupHotkey = string.Empty;
    private string _currentToggleHotkey = string.Empty;
    private HotkeyBinding? _lookupBinding;
    private HotkeyBinding? _toggleBinding;
    private bool _hotkeysSuspended;

    private POINT _mouseDownPt;
    private uint _mouseDownTick;
    private POINT _lastClickPt;
    private uint _lastClickTick;

    private DoubleTapModifierKind _armedModifier = DoubleTapModifierKind.None;
    private bool _modifierDirtied;
    private DoubleTapModifierKind _lastReleasedModifier = DoubleTapModifierKind.None;
    private uint _lastModifierReleaseTick;
    private uint _lastCtrlCTick;

    public HotkeyRegistrationState LookupHotkeyState { get; private set; } = HotkeyRegistrationState.Unset;
    public HotkeyRegistrationState ToggleHotkeyState { get; private set; } = HotkeyRegistrationState.Unset;
    public bool LastLookupHotkeyRegistered => LookupHotkeyState is HotkeyRegistrationState.Unset or HotkeyRegistrationState.Active;
    public bool LastToggleHotkeyRegistered => ToggleHotkeyState is HotkeyRegistrationState.Unset or HotkeyRegistrationState.Active;

    /// <summary>
    /// Raised on a background worker thread the instant selected text is captured so dictionary lookup
    /// can complete in &lt;1ms BEFORE touching the UI thread (zero-flicker single-frame popup).
    /// </summary>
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

        _autoMouseEnabled = autoMouseSelection;
        UpdateHotkeys(lookupHotkey, toggleHotkey);
        SyncHooks();
    }

    public void SuspendHotkeys()
    {
        _hotkeysSuspended = true;
        if (_hwndSource is null) return;
        UnregisterHotKey(_hwndSource.Handle, HotkeyLookupId);
        UnregisterHotKey(_hwndSource.Handle, HotkeyToggleId);
    }

    public (HotkeyRegistrationState LookupState, HotkeyRegistrationState ToggleState) ResumeHotkeys()
    {
        _hotkeysSuspended = false;
        return UpdateHotkeys(_currentLookupHotkey, _currentToggleHotkey);
    }

    public (HotkeyRegistrationState LookupState, HotkeyRegistrationState ToggleState) UpdateHotkeys(
        string lookupHotkey,
        string toggleHotkey)
    {
        _currentLookupHotkey = lookupHotkey?.Trim() ?? string.Empty;
        _currentToggleHotkey = toggleHotkey?.Trim() ?? string.Empty;

        if (_hwndSource is null || _hotkeysSuspended)
        {
            return (LookupHotkeyState, ToggleHotkeyState);
        }

        UnregisterHotKey(_hwndSource.Handle, HotkeyLookupId);
        UnregisterHotKey(_hwndSource.Handle, HotkeyToggleId);
        _lookupBinding = null;
        _toggleBinding = null;

        var state1 = RegisterSingleBinding(_currentLookupHotkey, HotkeyLookupId, out var b1);
        var state2 = RegisterSingleBinding(_currentToggleHotkey, HotkeyToggleId, out var b2, duplicateAgainst: b1);

        _lookupBinding = state1 == HotkeyRegistrationState.Active ? b1 : null;
        _toggleBinding = state2 == HotkeyRegistrationState.Active ? b2 : null;

        LookupHotkeyState = state1;
        ToggleHotkeyState = state2;

        SyncHooks();
        return (state1, state2);
    }

    private HotkeyRegistrationState RegisterSingleBinding(
        string hotkeyStr,
        int hotkeyId,
        out HotkeyBinding? binding,
        HotkeyBinding? duplicateAgainst = null)
    {
        binding = null;
        if (string.IsNullOrWhiteSpace(hotkeyStr))
        {
            return HotkeyRegistrationState.Unset;
        }

        if (!HotkeyParser.TryParse(hotkeyStr, out var parsed))
        {
            return HotkeyRegistrationState.Invalid;
        }

        if (duplicateAgainst is not null &&
            string.Equals(duplicateAgainst.Canonical, parsed.Canonical, StringComparison.OrdinalIgnoreCase))
        {
            return HotkeyRegistrationState.Duplicate;
        }

        if (parsed.Kind == HotkeyKind.StandardKeyboard)
        {
            if (_hwndSource is null) return HotkeyRegistrationState.Occupied;
            var ok = RegisterHotKey(_hwndSource.Handle, hotkeyId, parsed.Win32Modifiers | MOD_NOREPEAT, parsed.VirtualKey);
            if (!ok) return HotkeyRegistrationState.Occupied;
        }

        binding = parsed;
        return HotkeyRegistrationState.Active;
    }

    public void SetAutoMouseSelection(bool enabled)
    {
        _autoMouseEnabled = enabled;
        SyncHooks();
    }

    private void SyncHooks()
    {
        var needKeyboardHook =
            _lookupBinding?.Kind is HotkeyKind.DoubleTapModifier or HotkeyKind.DoubleTapCtrlC ||
            _toggleBinding?.Kind is HotkeyKind.DoubleTapModifier or HotkeyKind.DoubleTapCtrlC;

        var needMouseHook =
            _autoMouseEnabled ||
            _lookupBinding?.Kind == HotkeyKind.MouseButton ||
            _toggleBinding?.Kind == HotkeyKind.MouseButton;

        if (needKeyboardHook && _keyboardHook == IntPtr.Zero)
        {
            _keyboardProcDelegate = KeyboardHookCallback;
            _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProcDelegate, GetCurrentModuleHandle(), 0);
        }
        else if (!needKeyboardHook && _keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        if (needMouseHook && _mouseHook == IntPtr.Zero)
        {
            _mouseProcDelegate = MouseHookCallback;
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProcDelegate, GetCurrentModuleHandle(), 0);
        }
        else if (!needMouseHook && _mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private static IntPtr GetCurrentModuleHandle()
    {
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        return GetModuleHandle(curMod?.ModuleName);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && !_hotkeysSuspended)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyLookupId)
            {
                handled = true;
                var triggerVk = _lookupBinding?.VirtualKey ?? 0;
                // Run completely off the UI thread so WndProc returns immediately with zero UI blocking
                _ = Task.Run(() => CaptureSelectionCore(
                    hasHeldModifiers: (_lookupBinding?.Win32Modifiers ?? 0) != 0,
                    triggerVk: triggerVk,
                    readClipboardDirectly: false,
                    fallbackToggleIfEmpty: true));
            }
            else if (id == HotkeyToggleId)
            {
                handled = true;
                ToggleWindowRequested?.Invoke();
            }
        }
        return IntPtr.Zero;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_hotkeysSuspended)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

            const uint LLKHF_INJECTED = 0x00000010;
            if ((info.flags & LLKHF_INJECTED) == 0)
            {
                var isDown = msg is WmKeyDown or WmSysKeyDown;
                var isUp = msg is WmKeyUp or WmSysKeyUp;
                var vk = info.vkCode;
                var modKind = MapVkToDoubleTapModifier(vk);

                if (isDown)
                {
                    if (modKind != DoubleTapModifierKind.None)
                    {
                        if (_armedModifier == DoubleTapModifierKind.None)
                        {
                            _armedModifier = modKind;
                            _modifierDirtied = false;
                        }
                        else if (_armedModifier != modKind)
                        {
                            _modifierDirtied = true;
                        }
                    }
                    else
                    {
                        _modifierDirtied = true;
                        _lastReleasedModifier = DoubleTapModifierKind.None;

                        if (vk == VK_C && GetLiveWin32Modifiers() == HotkeyParser.MOD_CONTROL)
                        {
                            var now = info.time;
                            if (_lastCtrlCTick != 0 && unchecked(now - _lastCtrlCTick) <= DoubleTapWindowMs)
                            {
                                _lastCtrlCTick = 0;
                                TriggerDoubleCopyBindings();
                            }
                            else
                            {
                                _lastCtrlCTick = now;
                            }
                        }
                        else
                        {
                            _lastCtrlCTick = 0;
                        }
                    }
                }
                else if (isUp && modKind != DoubleTapModifierKind.None)
                {
                    if (_armedModifier == modKind && !_modifierDirtied)
                    {
                        var now = info.time;
                        if (_lastReleasedModifier == modKind && unchecked(now - _lastModifierReleaseTick) <= DoubleTapWindowMs)
                        {
                            _lastReleasedModifier = DoubleTapModifierKind.None;
                            _lastModifierReleaseTick = 0;
                            TriggerDoubleTapModifierBindings(modKind);
                        }
                        else
                        {
                            _lastReleasedModifier = modKind;
                            _lastModifierReleaseTick = now;
                        }
                    }
                    else if (_armedModifier == modKind)
                    {
                        _lastReleasedModifier = DoubleTapModifierKind.None;
                    }

                    if (_armedModifier == modKind)
                    {
                        _armedModifier = DoubleTapModifierKind.None;
                        _modifierDirtied = false;
                    }
                }
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private void TriggerDoubleTapModifierBindings(DoubleTapModifierKind mod)
    {
        if (_lookupBinding is { Kind: HotkeyKind.DoubleTapModifier } lb && lb.DoubleTapModifier == mod)
        {
            // Triggered on KEY UP -> zero modifiers are held! Instant 0ms capture!
            _ = Task.Run(() => CaptureSelectionCore(
                hasHeldModifiers: false,
                triggerVk: 0,
                readClipboardDirectly: false,
                fallbackToggleIfEmpty: true));
            return;
        }

        if (_toggleBinding is { Kind: HotkeyKind.DoubleTapModifier } tb && tb.DoubleTapModifier == mod)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            _ = dispatcher?.BeginInvoke(() => ToggleWindowRequested?.Invoke());
        }
    }

    private void TriggerDoubleCopyBindings()
    {
        if (_lookupBinding is { Kind: HotkeyKind.DoubleTapCtrlC })
        {
            _ = Task.Run(() =>
            {
                // Tiny yield so the target app finishes handling the 2nd Ctrl+C into clipboard
                Thread.Sleep(25);
                CaptureSelectionCore(
                    hasHeldModifiers: false,
                    triggerVk: 0,
                    readClipboardDirectly: true,
                    fallbackToggleIfEmpty: true);
            });
            return;
        }

        if (_toggleBinding is { Kind: HotkeyKind.DoubleTapCtrlC })
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            _ = dispatcher?.BeginInvoke(() => ToggleWindowRequested?.Invoke());
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_hotkeysSuspended)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

            HotkeyMouseTrigger mouseBtn = HotkeyMouseTrigger.None;
            if (msg == WmMButtonDown)
            {
                mouseBtn = HotkeyMouseTrigger.Middle;
            }
            else if (msg == WmXButtonDown)
            {
                var xBtn = (info.mouseData >> 16) & 0xFFFF;
                if (xBtn == 1) mouseBtn = HotkeyMouseTrigger.XButton1;
                else if (xBtn == 2) mouseBtn = HotkeyMouseTrigger.XButton2;
            }

            if (mouseBtn != HotkeyMouseTrigger.None)
            {
                var liveMods = GetLiveWin32Modifiers();
                if (MatchesMouseBinding(_lookupBinding, mouseBtn, liveMods))
                {
                    _ = Task.Run(() => CaptureSelectionCore(
                        hasHeldModifiers: liveMods != 0,
                        triggerVk: 0,
                        readClipboardDirectly: false,
                        fallbackToggleIfEmpty: true));
                    if (mouseBtn is HotkeyMouseTrigger.XButton1 or HotkeyMouseTrigger.XButton2)
                        return (IntPtr)1;
                }
                else if (MatchesMouseBinding(_toggleBinding, mouseBtn, liveMods))
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    _ = dispatcher?.BeginInvoke(() => ToggleWindowRequested?.Invoke());
                    if (mouseBtn is HotkeyMouseTrigger.XButton1 or HotkeyMouseTrigger.XButton2)
                        return (IntPtr)1;
                }
            }

            if (_autoMouseEnabled)
            {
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
                    var isDrag = dragDist >= 16 && unchecked(info.time - _mouseDownTick) < 4000;

                    var dblTime = GetDoubleClickTime();
                    var ddx = Math.Abs(info.pt.X - _lastClickPt.X);
                    var ddy = Math.Abs(info.pt.Y - _lastClickPt.Y);
                    var isDoubleClick = !isDrag && unchecked(info.time - _lastClickTick) <= dblTime && ddx <= 6 && ddy <= 6;

                    _lastClickPt = info.pt;
                    _lastClickTick = info.time;

                    if (isDrag || isDoubleClick)
                    {
                        var fg = GetForegroundWindow();
                        GetWindowThreadProcessId(fg, out var fgPid);
                        if (fgPid != (uint)Environment.ProcessId && !IsWindowFullscreen(fg))
                        {
                            _ = Task.Run(() =>
                            {
                                Thread.Sleep(35);
                                CaptureSelectionCore(
                                    hasHeldModifiers: false,
                                    triggerVk: 0,
                                    readClipboardDirectly: false,
                                    fallbackToggleIfEmpty: false);
                            });
                        }
                    }
                }
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>
    /// Core background capture pipeline designed for &lt;25ms response:
    /// 1. Sub-millisecond Win32 raw clipboard backup (never freezes UI thread on screenshots/Word OLE!)
    /// 2. Immediate atomic SendInput Ctrl+C (releases Alt/Shift/Win cleanly while holding Ctrl first to prevent Alt menu focus)
    /// 3. High-resolution 2ms Stopwatch polling (instead of Windows' sluggish 15.6ms Task.Delay ticks)
    /// 4. Immediate TextCaptured fire BEFORE async clipboard restoration!
    /// </summary>
    private void CaptureSelectionCore(
        bool hasHeldModifiers,
        uint triggerVk,
        bool readClipboardDirectly,
        bool fallbackToggleIfEmpty)
    {
        if (Interlocked.CompareExchange(ref _isCapturing, 1, 0) != 0)
            return;

        try
        {
            GetCursorPos(out var cursorPt);
            var cursorPoint = new System.Windows.Point(cursorPt.X, cursorPt.Y);

            // Fast path for Ctrl+C×2: selected text is already in the clipboard!
            if (readClipboardDirectly)
            {
                var directText = Win32Clipboard.TryGetTextFast(maxWaitMs: 30);
                if (!string.IsNullOrWhiteSpace(directText))
                {
                    TextCaptured?.Invoke(directText, cursorPoint);
                }
                else if (fallbackToggleIfEmpty)
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    _ = dispatcher?.BeginInvoke(() => ToggleWindowRequested?.Invoke());
                }
                return;
            }

            // 1. Sub-millisecond native Win32 backup (zero COM/OLE stall!)
            var backup = Win32Clipboard.TryBackupFast(maxWaitMs: 15);
            var seqBefore = Win32Clipboard.GetSequenceNumber();

            // 2. Immediately send atomic Ctrl+C (no 180ms finger-lift stall!)
            var keysWereHeld = hasHeldModifiers && (GetLiveWin32Modifiers() != 0 || (triggerVk != 0 && (GetAsyncKeyState((int)triggerVk) & 0x8000) != 0));
            SendAtomicCtrlC(releaseOtherModifiers: hasHeldModifiers, triggerVk: triggerVk);

            // 3. High-resolution poll for clipboard change (typically completes in 6-20ms!)
            var changed = WaitForClipboardChange(seqBefore, timeoutMs: 110);

            // 4. Smart single retry ONLY if first attempt missed while user's fingers were still physically holding keys
            if (!changed && keysWereHeld)
            {
                WaitBrieflyForKeyRelease(triggerVk, maxWaitMs: 65);
                SendAtomicCtrlC(releaseOtherModifiers: true, triggerVk: triggerVk);
                changed = WaitForClipboardChange(seqBefore, timeoutMs: 95);
            }

            string? captured = null;
            uint seqAfterCopy = seqBefore;
            if (changed)
            {
                seqAfterCopy = Win32Clipboard.GetSequenceNumber();
                captured = Win32Clipboard.TryGetTextFast(maxWaitMs: 25);
            }

            // 5. Fire TextCaptured IMMEDIATELY so the popup opens right now with ZERO wait for restore!
            if (!string.IsNullOrWhiteSpace(captured))
            {
                TextCaptured?.Invoke(captured, cursorPoint);
            }
            else if (fallbackToggleIfEmpty)
            {
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                _ = dispatcher?.BeginInvoke(() => ToggleWindowRequested?.Invoke());
            }

            // 6. Restore previous clipboard asynchronously AFTER popup is already launched
            if (changed && backup is not null)
            {
                var capturedSeq = seqAfterCopy;
                _ = Task.Run(() =>
                {
                    Thread.Sleep(25);
                    Win32Clipboard.TryRestoreFast(backup, expectedSequence: capturedSeq, maxWaitMs: 40);
                });
            }
        }
        finally
        {
            Interlocked.Exchange(ref _isCapturing, 0);
        }
    }

    private static bool WaitForClipboardChange(uint seqBefore, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Win32Clipboard.GetSequenceNumber() != seqBefore)
                return true;
            Thread.Sleep(2);
        }
        return Win32Clipboard.GetSequenceNumber() != seqBefore;
    }

    private static void WaitBrieflyForKeyRelease(uint triggerVk, int maxWaitMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            var modsDown = GetLiveWin32Modifiers() != 0;
            var keyDown = triggerVk != 0 && (GetAsyncKeyState((int)triggerVk) & 0x8000) != 0;
            if (!modsDown && !keyDown) return;
            Thread.Sleep(5);
        }
    }

    /// <summary>
    /// Atomic SendInput sequence:
    /// Pressing VK_CONTROL DOWN before lifting Alt/Shift/Win prevents Win32 apps (Word/Acrobat/Notepad)
    /// from accidentally focusing the Alt menu bar, while immediately delivering a clean Ctrl+C!
    /// </summary>
    private static void SendAtomicCtrlC(bool releaseOtherModifiers, uint triggerVk)
    {
        var inputs = new List<INPUT>(14);

        // Press Ctrl down first so lifting Alt never activates an app's menu bar
        inputs.Add(KeyInput(VK_CONTROL, keyUp: false));

        if (releaseOtherModifiers)
        {
            inputs.Add(KeyInput(VK_LMENU, keyUp: true));
            inputs.Add(KeyInput(VK_RMENU, keyUp: true));
            inputs.Add(KeyInput(VK_LSHIFT, keyUp: true));
            inputs.Add(KeyInput(VK_RSHIFT, keyUp: true));
            inputs.Add(KeyInput(VK_LWIN, keyUp: true));
            inputs.Add(KeyInput(VK_RWIN, keyUp: true));
        }

        if (triggerVk is > 0 and <= 0xFE && triggerVk != VK_CONTROL && triggerVk != VK_LCONTROL && triggerVk != VK_RCONTROL)
        {
            inputs.Add(KeyInput((ushort)triggerVk, keyUp: true));
        }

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

    private static bool MatchesMouseBinding(HotkeyBinding? binding, HotkeyMouseTrigger btn, uint liveMods)
    {
        return binding is { Kind: HotkeyKind.MouseButton } &&
               binding.MouseTrigger == btn &&
               binding.Win32Modifiers == liveMods;
    }

    private static DoubleTapModifierKind MapVkToDoubleTapModifier(uint vk) => vk switch
    {
        VK_LCONTROL or VK_RCONTROL or VK_CONTROL => DoubleTapModifierKind.Ctrl,
        VK_LMENU or VK_RMENU or VK_MENU => DoubleTapModifierKind.Alt,
        VK_LSHIFT or VK_RSHIFT or VK_SHIFT => DoubleTapModifierKind.Shift,
        _ => DoubleTapModifierKind.None
    };

    private static uint GetLiveWin32Modifiers()
    {
        uint mods = 0;
        if ((GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0) mods |= HotkeyParser.MOD_CONTROL;
        if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0) mods |= HotkeyParser.MOD_ALT;
        if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) mods |= HotkeyParser.MOD_SHIFT;
        if ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0 || (GetAsyncKeyState(VK_RWIN) & 0x8000) != 0) mods |= HotkeyParser.MOD_WIN;
        return mods;
    }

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

    public static string? FormatRecordedHotkey(ModifierKeys modifiers, Key key)
        => HotkeyParser.EvaluateKeyRecording(modifiers, key).Canonical;

    public static bool TryParseHotkey(string? hotkeyStr, out uint modifiers, out uint vk)
    {
        if (HotkeyParser.TryParse(hotkeyStr, out var b) && b.Kind == HotkeyKind.StandardKeyboard)
        {
            modifiers = b.Win32Modifiers;
            vk = b.VirtualKey;
            return true;
        }
        modifiers = 0;
        vk = 0;
        return false;
    }

    public void Dispose()
    {
        _autoMouseEnabled = false;
        _lookupBinding = null;
        _toggleBinding = null;
        SyncHooks();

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
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_RCONTROL = 0xA3;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;
    private const ushort VK_C = 0x43;

    private delegate IntPtr LowLevelHookProc(int nCode, IntPtr wParam, IntPtr lParam);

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
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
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
    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    #endregion
}
