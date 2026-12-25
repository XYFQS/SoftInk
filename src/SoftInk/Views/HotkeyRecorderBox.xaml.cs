using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SoftInk.Services;

namespace SoftInk.Views;

/// <summary>
/// Theme-adaptive custom shortcut recorder (IME-safe) supporting:
/// - Arbitrary Ctrl/Alt/Shift/Win combos + single safe keys (F1-F24, NumPad, Nav, `)
/// - Double-tap modifiers (Ctrl×2, Alt×2, Shift×2)
/// - Double-copy (Ctrl+C×2)
/// - Mouse middle & side buttons (MouseMiddle, Mouse4, Mouse5) with optional modifiers
/// </summary>
public partial class HotkeyRecorderBox : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty HotkeyProperty =
        DependencyProperty.Register(
            nameof(Hotkey),
            typeof(string),
            typeof(HotkeyRecorderBox),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnHotkeyChanged));

    public static readonly DependencyProperty RecordingStartedCommandProperty =
        DependencyProperty.Register(nameof(RecordingStartedCommand), typeof(ICommand), typeof(HotkeyRecorderBox));

    public static readonly DependencyProperty RecordingEndedCommandProperty =
        DependencyProperty.Register(nameof(RecordingEndedCommand), typeof(ICommand), typeof(HotkeyRecorderBox));

    private const long DoubleTapRecordWindowMs = 650;
    private const long DoubleCopyRecordWindowMs = 1500;

    private bool _isRecording;
    private string? _livePrompt;
    private bool _isPromptWarning;

    // Recording state for double-tap modifiers & Ctrl+C×2
    private DoubleTapModifierKind _armedModifier = DoubleTapModifierKind.None;
    private bool _modifierDirtied;
    private DoubleTapModifierKind _lastReleasedModifier = DoubleTapModifierKind.None;
    private long _lastModifierReleaseTick;
    private long _lastCtrlCTick;

    public string Hotkey
    {
        get => (string)GetValue(HotkeyProperty);
        set => SetValue(HotkeyProperty, value);
    }

    public ICommand? RecordingStartedCommand
    {
        get => (ICommand?)GetValue(RecordingStartedCommandProperty);
        set => SetValue(RecordingStartedCommandProperty, value);
    }

    public ICommand? RecordingEndedCommand
    {
        get => (ICommand?)GetValue(RecordingEndedCommandProperty);
        set => SetValue(RecordingEndedCommandProperty, value);
    }

    public HotkeyRecorderBox()
    {
        InitializeComponent();
        RefreshVisual();
    }

    private static void OnHotkeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyRecorderBox box) box.RefreshVisual();
    }

    private void Root_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Let the Clear button handle its own click
        if (ClearButton.IsMouseOver && !_isRecording)
        {
            return;
        }

        if (!_isRecording)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                e.Handled = true;
                EnterRecordingMode();
            }
            return;
        }

        // While recording: allow binding MouseMiddle, Mouse4 (XButton1), Mouse5 (XButton2) directly!
        if (e.ChangedButton is MouseButton.Middle or MouseButton.XButton1 or MouseButton.XButton2)
        {
            e.Handled = true;
            var formatted = HotkeyParser.FormatMouseRecording(GetLiveModifiers(), e.ChangedButton);
            if (!string.IsNullOrEmpty(formatted))
            {
                Hotkey = formatted;
                ExitRecordingMode();
            }
            return;
        }

        e.Handled = true;
    }

    private void EnterRecordingMode()
    {
        if (_isRecording) return;
        _isRecording = true;
        ResetRecordingState();
        RecordingStartedCommand?.Execute(null);
        Focus();
        Keyboard.Focus(this);
        RefreshVisual();
    }

    private void ExitRecordingMode()
    {
        if (!_isRecording) return;
        _isRecording = false;
        ResetRecordingState();
        RecordingEndedCommand?.Execute(null);
        RefreshVisual();
    }

    private void ResetRecordingState()
    {
        _livePrompt = null;
        _isPromptWarning = false;
        _armedModifier = DoubleTapModifierKind.None;
        _modifierDirtied = false;
        _lastReleasedModifier = DoubleTapModifierKind.None;
        _lastModifierReleaseTick = 0;
        _lastCtrlCTick = 0;
    }

    private void Root_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isRecording) return;
        e.Handled = true;

        // Unwrap System / IME / DeadChar keys so Ctrl/Shift/F-keys work even with Chinese IME active!
        var key = UnwrapKey(e);

        if (key == Key.Escape)
        {
            ExitRecordingMode();
            return;
        }

        var mods = GetLiveModifiers();

        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None)
        {
            Hotkey = string.Empty;
            ExitRecordingMode();
            return;
        }

        // Modifier pressed: track double-tap candidate & show live modifier preview
        if (HotkeyParser.IsModifierKey(key))
        {
            if (e.IsRepeat) return;

            var modKind = HotkeyParser.GetDoubleTapModifier(key);
            if (_armedModifier == DoubleTapModifierKind.None)
            {
                _armedModifier = modKind;
                _modifierDirtied = false;
            }
            else if (_armedModifier != modKind)
            {
                _modifierDirtied = true;
            }

            _livePrompt = HotkeyParser.FormatLiveModifiers(mods);
            _isPromptWarning = false;
            RefreshVisual();
            return;
        }

        // Non-modifier key pressed: cancels pure double-tap modifier sequence
        _modifierDirtied = true;
        _lastReleasedModifier = DoubleTapModifierKind.None;

        var (canonical, hint, isPendingDoubleCopy) = HotkeyParser.EvaluateKeyRecording(mods, key);

        if (isPendingDoubleCopy)
        {
            var now = Environment.TickCount64;
            if (_lastCtrlCTick != 0 && (now - _lastCtrlCTick) <= DoubleCopyRecordWindowMs)
            {
                Hotkey = "Ctrl+C×2";
                ExitRecordingMode();
                return;
            }

            _lastCtrlCTick = now;
            _livePrompt = "再按 Ctrl+C 设双击";
            _isPromptWarning = false;
            RefreshVisual();
            return;
        }

        _lastCtrlCTick = 0;

        if (!string.IsNullOrEmpty(canonical))
        {
            Hotkey = canonical;
            ExitRecordingMode();
            return;
        }

        if (!string.IsNullOrEmpty(hint))
        {
            _livePrompt = hint;
            _isPromptWarning = true;
            RefreshVisual();
        }
    }

    private void Root_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isRecording) return;
        e.Handled = true;

        var key = UnwrapKey(e);
        if (!HotkeyParser.IsModifierKey(key)) return;

        var modKind = HotkeyParser.GetDoubleTapModifier(key);
        if (modKind != DoubleTapModifierKind.None && _armedModifier == modKind)
        {
            if (!_modifierDirtied)
            {
                var now = Environment.TickCount64;
                if (_lastReleasedModifier == modKind && (now - _lastModifierReleaseTick) <= DoubleTapRecordWindowMs)
                {
                    Hotkey = HotkeyParser.ToCanonicalDoubleTap(modKind);
                    ExitRecordingMode();
                    return;
                }

                _lastReleasedModifier = modKind;
                _lastModifierReleaseTick = now;
                _livePrompt = $"再按 {modKind} 设双击";
                _isPromptWarning = false;
            }
            else
            {
                _lastReleasedModifier = DoubleTapModifierKind.None;
            }

            _armedModifier = DoubleTapModifierKind.None;
            _modifierDirtied = false;
        }

        var remaining = GetLiveModifiers();
        if (remaining != ModifierKeys.None)
        {
            _livePrompt = HotkeyParser.FormatLiveModifiers(remaining);
            _isPromptWarning = false;
        }

        RefreshVisual();
    }

    private static Key UnwrapKey(System.Windows.Input.KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key
    };

    private static ModifierKeys GetLiveModifiers()
    {
        var mods = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin))
        {
            mods |= ModifierKeys.Windows;
        }
        return mods;
    }

    private void Root_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ExitRecordingMode();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Hotkey = string.Empty;
        ExitRecordingMode();
    }

    private void RefreshVisual()
    {
        if (_isRecording)
        {
            DisplayText.Text = string.IsNullOrEmpty(_livePrompt) ? "按下快捷键 / 侧键..." : _livePrompt;
            DisplayText.ToolTip = _livePrompt;
            DisplayText.SetResourceReference(
                TextBlock.ForegroundProperty,
                _isPromptWarning ? "ErrorTextBrush" : "AccentSoftTextBrush");
            BoxBorder.SetResourceReference(
                Border.BackgroundProperty,
                _isPromptWarning ? "ErrorBgBrush" : "AccentSoftBgBrush");
            BoxBorder.SetResourceReference(
                Border.BorderBrushProperty,
                _isPromptWarning ? "ErrorTextBrush" : "AccentBrush");
            ClearButton.Visibility = Visibility.Collapsed;
            return;
        }

        var hasValue = !string.IsNullOrWhiteSpace(Hotkey);
        var display = hasValue ? HotkeyParser.FormatForDisplay(Hotkey) : "点击录制";
        DisplayText.Text = display;
        DisplayText.ToolTip = hasValue ? $"{display}（点击重新录制，Esc 取消）" : "点击后可录制任意组合键、双击 Ctrl/Alt/Shift、双击 Ctrl+C 或鼠标中键/侧键";
        DisplayText.SetResourceReference(TextBlock.ForegroundProperty, hasValue ? "PrimaryTextBrush" : "MutedTextBrush");
        BoxBorder.SetResourceReference(Border.BackgroundProperty, "KeycapBgBrush");
        BoxBorder.SetResourceReference(Border.BorderBrushProperty, "KeycapBorderBrush");
        ClearButton.Visibility = hasValue ? Visibility.Visible : Visibility.Collapsed;
    }
}
