using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using SoftInk.Models;
using Microsoft.Win32;

namespace SoftInk.Services;

/// <summary>
/// Live Light / Dark / System theme manager + Windows 11 DWM rounded corners & frame styling.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private static readonly Uri LightThemeUri = new("pack://application:,,,/Themes/LightTheme.xaml");
    private static readonly Uri DarkThemeUri = new("pack://application:,,,/Themes/DarkTheme.xaml");

    private AppThemeMode _mode = AppThemeMode.System;

    public bool IsDarkActive { get; private set; }

    public ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
    }

    public void ApplyTheme(AppThemeMode mode)
    {
        _mode = mode;
        var useDark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => IsSystemDarkMode()
        };

        IsDarkActive = useDark;

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var targetUri = useDark ? DarkThemeUri : LightThemeUri;
        var newDict = new ResourceDictionary { Source = targetUri };

        ReplaceThemeDictionary(app.Resources.MergedDictionaries, newDict);

        foreach (Window win in app.Windows)
        {
            ApplyWindowDwm(win, useDark);
        }
    }

    public static bool IsThemeDictionarySource(string? source) =>
        !string.IsNullOrEmpty(source) &&
        (source.EndsWith("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
         source.EndsWith("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Replaces any existing LightTheme/DarkTheme dictionary in-place (removing duplicates)
    /// so later static dictionaries never shadow dynamically switched themes.
    /// </summary>
    public static void ReplaceThemeDictionary(
        IList<ResourceDictionary> merged,
        ResourceDictionary replacement)
    {
        var existingIndices = new List<int>();
        for (var i = 0; i < merged.Count; i++)
        {
            if (IsThemeDictionarySource(merged[i].Source?.OriginalString))
            {
                existingIndices.Add(i);
            }
        }

        if (existingIndices.Count == 0)
        {
            merged.Insert(0, replacement);
            return;
        }

        // Replace first occurrence in-place and remove any stale duplicate theme dictionaries
        merged[existingIndices[0]] = replacement;
        for (var i = existingIndices.Count - 1; i >= 1; i--)
        {
            merged.RemoveAt(existingIndices[i]);
        }
    }

    public void ApplyWindowDwm(Window window, bool? forceDark = null)
    {
        var dark = forceDark ?? IsDarkActive;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var darkVal = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int));

            var cornerPref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));
        }
        catch
        {
        }
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int val)
            {
                return val == 0;
            }
        }
        catch
        {
        }
        return true;
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_mode != AppThemeMode.System) return;
        _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => ApplyTheme(AppThemeMode.System));
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
