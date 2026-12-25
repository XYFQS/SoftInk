using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoftInk.Models;
using SoftInk.Services;

namespace SoftInk.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly ThemeManager _themeManager;
    private readonly GlossaryStore _glossaryStore;
    private readonly LlamaTranslationService _llamaService;
    private readonly SelectionCaptureService _selectionService;
    private readonly Action _onSettingsSynced;
    private bool _isInitializing = true;

    public SettingsViewModel(
        AppSettings settings,
        SettingsStore settingsStore,
        ThemeManager themeManager,
        GlossaryStore glossaryStore,
        LlamaTranslationService llamaService,
        SelectionCaptureService selectionService,
        Action onSettingsSynced)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _themeManager = themeManager;
        _glossaryStore = glossaryStore;
        _llamaService = llamaService;
        _selectionService = selectionService;
        _onSettingsSynced = onSettingsSynced;

        IsThemeSystem = settings.ThemeMode == AppThemeMode.System;
        IsThemeLight = settings.ThemeMode == AppThemeMode.Light;
        IsThemeDark = settings.ThemeMode == AppThemeMode.Dark;

        AutoStart = settings.AutoStart;
        LookupHotkey = settings.LookupHotkey;
        ToggleWindowHotkey = settings.ToggleWindowHotkey;
        EnableAutoMouseSelection = settings.EnableAutoMouseSelection;
        EnablePdfTextCleaning = settings.EnablePdfTextCleaning;

        EnableAcademicGlossary = settings.EnableAcademicGlossary;
        EnableChineseToEnglish = settings.EnableChineseToEnglish;
        ShowEnglishDefinition = settings.ShowEnglishDefinition;
        IncludeWebDefinitions = settings.IncludeWebDefinitions;

        EnableSentenceTranslation = settings.EnableSentenceTranslation;
        UseGpu = settings.UseGpu;
        AutoUnloadOnIdle = settings.AutoUnloadOnIdle;
        SetIdleRadioFlags(settings.IdleUnloadMinutes);

        EngineStatus = llamaService.StatusText;
        _llamaService.StatusChanged += (status, ready) =>
        {
            _ = ready;
            _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => EngineStatus = status);
        };

        _isInitializing = false;
        UpdateHotkeyStatusTexts(_selectionService.LookupHotkeyState, _selectionService.ToggleHotkeyState);
        RefreshStatuses();
    }

    [ObservableProperty] public partial bool IsThemeSystem { get; set; }
    [ObservableProperty] public partial bool IsThemeLight { get; set; }
    [ObservableProperty] public partial bool IsThemeDark { get; set; }

    [ObservableProperty] public partial bool AutoStart { get; set; }
    [ObservableProperty] public partial string LookupHotkey { get; set; }
    [ObservableProperty] public partial string ToggleWindowHotkey { get; set; }
    [ObservableProperty] public partial bool EnableAutoMouseSelection { get; set; }
    [ObservableProperty] public partial bool EnablePdfTextCleaning { get; set; }

    [ObservableProperty] public partial bool EnableAcademicGlossary { get; set; }
    [ObservableProperty] public partial bool EnableChineseToEnglish { get; set; }
    [ObservableProperty] public partial bool ShowEnglishDefinition { get; set; }
    [ObservableProperty] public partial bool IncludeWebDefinitions { get; set; }

    [ObservableProperty] public partial bool EnableSentenceTranslation { get; set; }
    [ObservableProperty] public partial bool UseGpu { get; set; }
    [ObservableProperty] public partial bool AutoUnloadOnIdle { get; set; }

    [ObservableProperty] public partial bool IsIdle3Min { get; set; }
    [ObservableProperty] public partial bool IsIdle5Min { get; set; }
    [ObservableProperty] public partial bool IsIdle10Min { get; set; }
    [ObservableProperty] public partial bool IsIdle30Min { get; set; }

    [ObservableProperty] public partial string DatabaseStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial string GlossaryStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasCustomGlossaryPath { get; set; }
    [ObservableProperty] public partial string ModelStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasCustomModelPath { get; set; }
    [ObservableProperty] public partial string EngineStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial string LookupHotkeyStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsLookupHotkeyError { get; set; }
    [ObservableProperty] public partial string ToggleHotkeyStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsToggleHotkeyError { get; set; }

    public void SyncExternalChanges()
    {
        _isInitializing = true;
        EnableAutoMouseSelection = _settings.EnableAutoMouseSelection;
        _isInitializing = false;
        RefreshStatuses();
    }

    partial void OnIsThemeSystemChanged(bool value) { if (!_isInitializing && value) ApplyTheme(AppThemeMode.System); }
    partial void OnIsThemeLightChanged(bool value) { if (!_isInitializing && value) ApplyTheme(AppThemeMode.Light); }
    partial void OnIsThemeDarkChanged(bool value) { if (!_isInitializing && value) ApplyTheme(AppThemeMode.Dark); }

    private void ApplyTheme(AppThemeMode mode)
    {
        _settings.ThemeMode = mode;
        _settingsStore.Save(_settings);
        _themeManager.ApplyTheme(mode);
    }

    partial void OnAutoStartChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.AutoStart = value;
        _settingsStore.Save(_settings);
        StartupManager.Apply(value);
    }

    partial void OnLookupHotkeyChanged(string value)
    {
        if (_isInitializing) return;
        ApplyHotkeys();
    }

    partial void OnToggleWindowHotkeyChanged(string value)
    {
        if (_isInitializing) return;
        ApplyHotkeys();
    }

    [RelayCommand]
    private void SuspendHotkeysForRecording() => _selectionService.SuspendHotkeys();

    [RelayCommand]
    private void ResumeHotkeysAfterRecording()
    {
        var (s1, s2) = _selectionService.ResumeHotkeys();
        UpdateHotkeyStatusTexts(s1, s2);
    }

    private void ApplyHotkeys()
    {
        _settings.LookupHotkey = LookupHotkey?.Trim() ?? string.Empty;
        _settings.ToggleWindowHotkey = ToggleWindowHotkey?.Trim() ?? string.Empty;
        _settingsStore.Save(_settings);
        var (s1, s2) = _selectionService.UpdateHotkeys(_settings.LookupHotkey, _settings.ToggleWindowHotkey);
        UpdateHotkeyStatusTexts(s1, s2);
        _onSettingsSynced();
    }

    private void UpdateHotkeyStatusTexts(HotkeyRegistrationState lookupState, HotkeyRegistrationState toggleState)
    {
        (LookupHotkeyStatus, IsLookupHotkeyError) = FormatHotkeyStatus(_settings.LookupHotkey, lookupState, isLookup: true);
        (ToggleHotkeyStatus, IsToggleHotkeyError) = FormatHotkeyStatus(_settings.ToggleWindowHotkey, toggleState, isLookup: false);
    }

    private static (string Text, bool IsError) FormatHotkeyStatus(
        string rawHotkey,
        HotkeyRegistrationState state,
        bool isLookup)
    {
        var display = HotkeyParser.FormatForDisplay(rawHotkey);
        return state switch
        {
            HotkeyRegistrationState.Unset => ("未设置（点击右侧框录制）", false),
            HotkeyRegistrationState.Active => FormatActiveHotkeyStatus(rawHotkey, isLookup),
            HotkeyRegistrationState.Duplicate => ($"⚠ 与另一项快捷键重复（{display}），请更换键位", true),
            HotkeyRegistrationState.Invalid => ("⚠ 快捷键格式无效，请点击右侧框重新录制", true),
            _ => ($"⚠ {display} 已被其他软件占用，可改用双击 Ctrl / 双击 Ctrl+C / 鼠标侧键", true)
        };
    }

    private static (string Text, bool IsError) FormatActiveHotkeyStatus(string rawHotkey, bool isLookup)
    {
        if (HotkeyParser.TryParse(rawHotkey, out var b))
        {
            return b.Kind switch
            {
                HotkeyKind.DoubleTapCtrlC => (isLookup
                    ? "✓ 已生效（选中文本连按两次 Ctrl+C 即可查译，零冲突）"
                    : "✓ 已生效（连按两次 Ctrl+C 触发，零冲突）", false),
                HotkeyKind.DoubleTapModifier => (isLookup
                    ? "✓ 已生效（连按两次修饰键查译，零冲突且保护剪贴板）"
                    : "✓ 已生效（零键位冲突，不干扰任何软件）", false),
                HotkeyKind.MouseButton => (isLookup
                    ? "✓ 已生效（单手鼠标按键查译，零键盘冲突）"
                    : "✓ 已生效（鼠标按键触发，零键盘冲突）", false),
                _ => (isLookup
                    ? "✓ 已生效（选中文本按下即可查译，完整保护剪贴板）"
                    : "✓ 已生效", false)
            };
        }

        return ("✓ 已生效", false);
    }

    partial void OnEnableAutoMouseSelectionChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.EnableAutoMouseSelection = value;
        _settingsStore.Save(_settings);
        _selectionService.SetAutoMouseSelection(value);
        _onSettingsSynced();
    }

    partial void OnEnablePdfTextCleaningChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.EnablePdfTextCleaning = value;
        _settingsStore.Save(_settings);
    }

    partial void OnEnableAcademicGlossaryChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.EnableAcademicGlossary = value;
        _settingsStore.Save(_settings);
    }

    partial void OnEnableChineseToEnglishChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.EnableChineseToEnglish = value;
        _settingsStore.Save(_settings);
    }

    partial void OnShowEnglishDefinitionChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.ShowEnglishDefinition = value;
        _settingsStore.Save(_settings);
    }

    partial void OnIncludeWebDefinitionsChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.IncludeWebDefinitions = value;
        _settingsStore.Save(_settings);
    }

    partial void OnEnableSentenceTranslationChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.EnableSentenceTranslation = value;
        _settingsStore.Save(_settings);
        if (!value) _ = _llamaService.StopAsync();
        else _ = _llamaService.WarmUpAsync(_settings);
    }

    partial void OnUseGpuChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.UseGpu = value;
        _settingsStore.Save(_settings);
        if (_settings.EnableSentenceTranslation)
        {
            _ = _llamaService.RestartWithSettingsAsync(_settings);
        }
    }

    partial void OnAutoUnloadOnIdleChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.AutoUnloadOnIdle = value;
        _settingsStore.Save(_settings);
    }

    partial void OnIsIdle3MinChanged(bool value) { if (!_isInitializing && value) SaveIdleMinutes(3); }
    partial void OnIsIdle5MinChanged(bool value) { if (!_isInitializing && value) SaveIdleMinutes(5); }
    partial void OnIsIdle10MinChanged(bool value) { if (!_isInitializing && value) SaveIdleMinutes(10); }
    partial void OnIsIdle30MinChanged(bool value) { if (!_isInitializing && value) SaveIdleMinutes(30); }

    private void SaveIdleMinutes(int minutes)
    {
        _settings.IdleUnloadMinutes = minutes;
        _settingsStore.Save(_settings);
    }

    private void SetIdleRadioFlags(int minutes)
    {
        IsIdle3Min = minutes <= 3;
        IsIdle5Min = minutes is > 3 and <= 5;
        IsIdle10Min = minutes is > 5 and <= 15;
        IsIdle30Min = minutes > 15;
    }

    [RelayCommand]
    private void OpenGlossariesFolder()
    {
        var sourcePath = _settingsStore.ResolveGlossarySourcePath(_settings);
        var folder = Directory.Exists(sourcePath) ? sourcePath : Path.GetDirectoryName(sourcePath);
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void ReloadGlossary()
    {
        var sourcePath = _settingsStore.ResolveGlossarySourcePath(_settings);
        _glossaryStore.EnsureLoaded(sourcePath, forceReload: true);
        RefreshStatuses();
    }

    [RelayCommand]
    private void BrowseGlossaryFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择包含 *.csv 术语表的目录"
        };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _settings.CustomGlossaryPath = dlg.FolderName;
            _settingsStore.Save(_settings);
            _glossaryStore.EnsureLoaded(dlg.FolderName, forceReload: true);
            RefreshStatuses();
        }
    }

    [RelayCommand]
    private void ResetGlossaryPath()
    {
        _settings.CustomGlossaryPath = string.Empty;
        _settingsStore.Save(_settings);
        var sourcePath = _settingsStore.ResolveGlossarySourcePath(_settings);
        _glossaryStore.EnsureLoaded(sourcePath, forceReload: true);
        RefreshStatuses();
    }

    [RelayCommand]
    private async Task BrowseModelAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择本地 GGUF 翻译模型",
            Filter = "GGUF 模型 (*.gguf)|*.gguf|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() == true)
        {
            _settings.CustomModelPath = dlg.FileName;
            _settingsStore.Save(_settings);
            RefreshStatuses();
            if (_settings.EnableSentenceTranslation)
            {
                await _llamaService.RestartWithSettingsAsync(_settings);
            }
        }
    }

    [RelayCommand]
    private async Task ResetModelAsync()
    {
        _settings.CustomModelPath = string.Empty;
        _settingsStore.Save(_settings);
        RefreshStatuses();
        if (_settings.EnableSentenceTranslation)
        {
            await _llamaService.RestartWithSettingsAsync(_settings);
        }
    }

    [RelayCommand]
    private async Task RestartEngineAsync()
    {
        await _llamaService.RestartWithSettingsAsync(_settings);
    }

    [RelayCommand]
    private async Task UnloadEngineNowAsync()
    {
        await _llamaService.StopAsync();
    }

    public void RefreshStatuses()
    {
        var dbPath = _settingsStore.ResolveDatabasePath(_settings);
        DatabaseStatus = File.Exists(dbPath)
            ? $"✓ local_dict.db ({new FileInfo(dbPath).Length / 1048576.0:F1} MB)"
            : $"✗ 未找到词库: {dbPath}";

        HasCustomGlossaryPath = !string.IsNullOrWhiteSpace(_settings.CustomGlossaryPath);
        var glossarySource = _settingsStore.ResolveGlossarySourcePath(_settings);
        var count = _glossaryStore.EnsureLoaded(glossarySource);
        if (count > 0)
        {
            var fileCount = _glossaryStore.LoadedFileCount;
            var namesPreview = string.Join(", ", _glossaryStore.LoadedFileNames.Take(2));
            if (fileCount > 2) namesPreview += $" 等 {fileCount} 个文件";
            GlossaryStatus = $"✓ 已加载 {count} 条术语（{fileCount} 个词表：{namesPreview}）";
        }
        else
        {
            GlossaryStatus = "未检测到 *.csv 术语表（将 CSV 放入目录即可自动热加载）";
        }

        HasCustomModelPath = !string.IsNullOrWhiteSpace(_settings.CustomModelPath);
        var modelPath = _settingsStore.ResolveModelPath(_settings);
        var serverExe = _settingsStore.ResolveLlamaServerPath();
        if (File.Exists(modelPath) && File.Exists(serverExe))
        {
            ModelStatus = $"✓ {Path.GetFileName(modelPath)} ({new FileInfo(modelPath).Length / 1048576.0:F0} MB)";
        }
        else if (!File.Exists(modelPath))
        {
            ModelStatus = "纯词典模式（可点击下方「选择模型」加载本地 .gguf）";
        }
        else
        {
            ModelStatus = "未检测到本地 llama-server.exe 推理引擎";
        }
    }
}
