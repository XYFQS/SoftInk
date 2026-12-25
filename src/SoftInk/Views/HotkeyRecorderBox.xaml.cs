using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SoftInk.Services;

namespace SoftInk.Views;

/// <summary>
/// Theme-adaptive custom keyboard shortcut recorder.
/// Click to enter recording mode, press any shortcut (e.g. Alt+Q, Ctrl+Shift+D, F2), or Esc to cancel.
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

    private bool _isRecording;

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

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        EnterRecordingMode();
    }

    private void EnterRecordingMode()
    {
        if (_isRecording) return;
        _isRecording = true;
        RecordingStartedCommand?.Execute(null);
        Focus();
        Keyboard.Focus(this);
        RefreshVisual();
    }

    private void ExitRecordingMode()
    {
        if (!_isRecording) return;
        _isRecording = false;
        RecordingEndedCommand?.Execute(null);
        RefreshVisual();
    }

    private void Root_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_isRecording) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            ExitRecordingMode();
            return;
        }

        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            Hotkey = string.Empty;
            ExitRecordingMode();
            return;
        }

        var formatted = SelectionCaptureService.FormatRecordedHotkey(Keyboard.Modifiers, key);
        if (formatted is null)
        {
            // Still holding modifier or pressed non-combo letter; keep waiting
            return;
        }

        Hotkey = formatted;
        ExitRecordingMode();
    }

    private void Root_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ExitRecordingMode();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        Hotkey = string.Empty;
        ExitRecordingMode();
    }

    private void RefreshVisual()
    {
        if (_isRecording)
        {
            DisplayText.Text = "按下新快捷键...";
            DisplayText.SetResourceReference(TextBlock.ForegroundProperty, "AccentSoftTextBrush");
            BoxBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
            BoxBorder.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            ClearButton.Visibility = Visibility.Collapsed;
            return;
        }

        var hasValue = !string.IsNullOrWhiteSpace(Hotkey);
        DisplayText.Text = hasValue ? Hotkey.Replace("+", " + ") : "点击录制";
        DisplayText.SetResourceReference(TextBlock.ForegroundProperty, hasValue ? "PrimaryTextBrush" : "MutedTextBrush");
        BoxBorder.SetResourceReference(Border.BackgroundProperty, "KeycapBgBrush");
        BoxBorder.SetResourceReference(Border.BorderBrushProperty, "KeycapBorderBrush");
        ClearButton.Visibility = hasValue ? Visibility.Visible : Visibility.Collapsed;
    }
}
