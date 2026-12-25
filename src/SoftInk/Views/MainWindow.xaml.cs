using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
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
    private readonly DispatcherTimer _resizeSaveTimer;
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

        _resizeSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _resizeSaveTimer.Tick += (_, _) =>
        {
            _resizeSaveTimer.Stop();
            _settingsStore.Save(_settings);
        };

        SourceInitialized += (_, _) =>
        {
            _themeManager.ApplyWindowDwm(this);
            _isInitializing = false;
        };
    }

    /// <summary>
    /// Pre-initializes Win32 HWND + DWM styling silently during silent boot so the first popup is instant.
    /// </summary>
    public void WarmUpHandleSilently()
    {
        try
        {
            _ = new WindowInteropHelper(this).EnsureHandle();
        }
        catch
        {
        }
    }

    public void ShowNearCursor(System.Windows.Point physicalCursorPt)
    {
        var workArea = GetMonitorWorkAreaFast((int)physicalCursorPt.X, (int)physicalCursorPt.Y);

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

        BringToForegroundReliable();

        if (!_vm.IsSettingsOpen)
        {
            QueryTextBox.Focus();
            QueryTextBox.CaretIndex = QueryTextBox.Text.Length;
        }
    }

    /// <summary>
    /// Reliably surfaces SoftInk without stalling on Windows Foreground Lock timeouts.
    /// </summary>
    private void BringToForegroundReliable()
    {
        Activate();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (GetForegroundWindow() == hwnd) return;

        if (SetForegroundWindow(hwnd)) return;

        // Fast fallback when another process currently owns foreground lock
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            var fgThread = GetWindowThreadProcessId(fg, out _);
            var curThread = GetCurrentThreadId();
            if (fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true))
            {
                try
                {
                    BringWindowToTop(hwnd);
                    SetForegroundWindow(hwnd);
                }
                finally
                {
                    AttachThreadInput(curThread, fgThread, false);
                }
            }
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
        _resizeSaveTimer.Stop();
        _resizeSaveTimer.Start();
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

    private static RECT GetMonitorWorkAreaFast(int x, int y)
    {
        var pt = new POINT { X = x, Y = y };
        var monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref mi))
            {
                return mi.rcWork;
            }
        }

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = (int)SystemParameters.PrimaryScreenWidth,
            Bottom = (int)SystemParameters.PrimaryScreenHeight
        };
    }

    #region Fast Win32 Monitor & Foreground Interop
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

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

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    #endregion
}
