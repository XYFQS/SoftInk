using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SoftInk.Models;
using SoftInk.Services;
using SoftInk.ViewModels;

namespace SoftInk.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly ThemeManager _themeManager;
    private bool _allowClose;
    private bool _isInitializing = true;

    public MainWindow(
        MainViewModel viewModel,
        AppSettings settings,
        SettingsStore settingsStore,
        ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _settings = settings;
        _settingsStore = settingsStore;
        _themeManager = themeManager;
        DataContext = _vm;

        Width = Math.Clamp(settings.WindowWidth, MinWidth, MaxWidth);
        Height = Math.Clamp(settings.WindowHeight, MinHeight, MaxHeight);

        SourceInitialized += (_, _) =>
        {
            _themeManager.ApplyWindowDwm(this);
            _isInitializing = false;
        };
    }

    public void ShowNearCursor(System.Windows.Point physicalCursorPt)
    {
        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point((int)physicalCursorPt.X, (int)physicalCursorPt.Y));
        var workArea = screen.WorkingArea;

        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var cursorDipX = physicalCursorPt.X / scaleX;
        var cursorDipY = physicalCursorPt.Y / scaleY;
        var workLeft = workArea.Left / scaleX;
        var workTop = workArea.Top / scaleY;
        var workRight = workArea.Right / scaleX;
        var workBottom = workArea.Bottom / scaleY;

        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : Height;

        var left = cursorDipX + 14;
        var top = cursorDipY + 18;

        if (left + w > workRight - 8) left = Math.Max(workLeft + 8, cursorDipX - w - 14);
        if (top + h > workBottom - 8) top = Math.Max(workTop + 8, cursorDipY - h - 14);

        Left = Math.Clamp(left, workLeft + 8, Math.Max(workLeft + 8, workRight - w - 8));
        Top = Math.Clamp(top, workTop + 8, Math.Max(workTop + 8, workBottom - h - 8));

        ShowAndFocus();
    }

    public void ShowAndFocus(bool openSettings = false)
    {
        if (openSettings)
        {
            _vm.OpenSettingsInline();
        }

        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();

        if (!_vm.IsSettingsOpen)
        {
            QueryTextBox.Focus();
            QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
        }
    }

    public void ToggleVisibility()
    {
        if (IsVisible && IsActive)
        {
            Hide();
        }
        else
        {
            ShowAndFocus();
        }
    }

    public void AllowShutdownClose()
    {
        _allowClose = true;
    }

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            // If HotkeyRecorderBox currently has keyboard focus, let it handle Esc to cancel recording
            if (Keyboard.FocusedElement is HotkeyRecorderBox)
            {
                return;
            }

            e.Handled = true;
            if (_vm.IsSettingsOpen)
            {
                _vm.CloseSettingsInline();
                QueryTextBox.Focus();
            }
            else
            {
                Hide();
            }
        }
    }

    private void QueryTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                var idx = QueryTextBox.CaretIndex;
                QueryTextBox.Text = QueryTextBox.Text.Insert(idx, Environment.NewLine);
                QueryTextBox.CaretIndex = idx + Environment.NewLine.Length;
                e.Handled = true;
            }
            else
            {
                e.Handled = true;
                _ = _vm.ExecuteQueryAsync();
            }
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isInitializing || !IsVisible || WindowState != WindowState.Normal) return;
        _settings.WindowWidth = Math.Round(ActualWidth);
        _settings.WindowHeight = Math.Round(ActualHeight);
        _settingsStore.Save(_settings);
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (!_vm.IsTopmost && !_vm.IsSettingsOpen && IsVisible)
        {
            Hide();
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
        }
    }
}
