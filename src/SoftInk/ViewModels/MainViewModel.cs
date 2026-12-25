using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SoftInk.Models;
using SoftInk.Services;

namespace SoftInk.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly SettingsStore _settingsStore;
    private readonly GlossaryStore _glossaryStore;
    private readonly LocalDictEngine _dictEngine;
    private readonly OfflineSpeechService _speechService;
    private readonly LlamaTranslationService _llamaService;
    private readonly SelectionCaptureService _selectionService;

    private CancellationTokenSource? _activeQueryCts;
    private bool _lastTranslatedToEnglish;

    public AppSettings Settings { get; }
    public SettingsViewModel SettingsVm { get; }

    public MainViewModel(
        AppSettings settings,
        SettingsStore settingsStore,
        ThemeManager themeManager,
        GlossaryStore glossaryStore,
        LocalDictEngine dictEngine,
        OfflineSpeechService speechService,
        LlamaTranslationService llamaService,
        SelectionCaptureService selectionService)
    {
        Settings = settings;
        _settingsStore = settingsStore;
        _glossaryStore = glossaryStore;
        _dictEngine = dictEngine;
        _speechService = speechService;
        _llamaService = llamaService;
        _selectionService = selectionService;

        SettingsVm = new SettingsViewModel(
            settings,
            settingsStore,
            themeManager,
            glossaryStore,
            llamaService,
            selectionService,
            SyncFromSettings);

        IsTopmost = settings.IsTopmost;
        IsAutoMouseSelectionEnabled = settings.EnableAutoMouseSelection;
        UpdateEngineBadge(llamaService.StatusText, llamaService.IsReady);
        UpdateHotkeyHints();

        _llamaService.StatusChanged += (status, ready) =>
        {
            _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                UpdateEngineBadge(status, ready);
            });
        };
    }

    [ObservableProperty] public partial bool IsSettingsOpen { get; set; }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        if (value)
        {
            SettingsVm.SyncExternalChanges();
        }
    }
    [ObservableProperty] public partial string InputText { get; set; } = string.Empty;
    [ObservableProperty] public partial string InputPlaceholder { get; set; } = string.Empty;
    [ObservableProperty] public partial string LookupHotkeyDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string ToggleHotkeyDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsTopmost { get; set; }
    [ObservableProperty] public partial bool IsAutoMouseSelectionEnabled { get; set; }
    [ObservableProperty] public partial bool IsEngineReady { get; set; }
    [ObservableProperty] public partial string EngineBadgeText { get; set; } = string.Empty;
    [ObservableProperty] public partial string EngineStatusTooltip { get; set; } = string.Empty;

    [ObservableProperty] public partial bool HasResult { get; set; }
    [ObservableProperty] public partial bool IsDictionaryView { get; set; }
    [ObservableProperty] public partial bool IsSentenceView { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool HasError { get; set; }
    [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty] public partial string ModeBadge { get; set; } = string.Empty;
    [ObservableProperty] public partial string LatencyText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CopyToastText { get; set; } = string.Empty;

    // Dictionary result fields
    [ObservableProperty] public partial string Headword { get; set; } = string.Empty;
    public ObservableCollection<ParsedSymbol> Symbols { get; } = [];
    public ObservableCollection<string> Tags { get; } = [];
    public ObservableCollection<ParsedMeaning> AcademicMeanings { get; } = [];
    public ObservableCollection<ParsedMeaning> GeneralMeanings { get; } = [];
    public ObservableCollection<InflectionGroup> InflectionGroups { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];

    // Sentence translation fields
    [ObservableProperty] public partial string SentenceTranslationText { get; set; } = string.Empty;
    [ObservableProperty] public partial string DirectionLabel { get; set; } = "英 → 中";
    public ObservableCollection<string> AppliedGlossaryChips { get; } = [];

    partial void OnIsTopmostChanged(bool value)
    {
        Settings.IsTopmost = value;
        _settingsStore.Save(Settings);
    }

    partial void OnIsAutoMouseSelectionEnabledChanged(bool value)
    {
        Settings.EnableAutoMouseSelection = value;
        _settingsStore.Save(Settings);
        _selectionService.SetAutoMouseSelection(value);
        SettingsVm.SyncExternalChanges();
    }

    [RelayCommand]
    private void ToggleSettings()
    {
        IsSettingsOpen = !IsSettingsOpen;
        if (IsSettingsOpen)
        {
            SettingsVm.SyncExternalChanges();
        }
    }

    [RelayCommand]
    public void OpenSettingsInline()
    {
        SettingsVm.SyncExternalChanges();
        IsSettingsOpen = true;
    }

    [RelayCommand]
    public void CloseSettingsInline()
    {
        IsSettingsOpen = false;
    }

    [RelayCommand]
    public async Task ExecuteQueryAsync()
    {
        IsSettingsOpen = false;
        await RunQueryAsync(InputText, forceSentence: false, forceDirectionToEnglish: null);
    }

    [RelayCommand]
    public async Task ForceSentenceTranslateAsync()
    {
        IsSettingsOpen = false;
        await RunQueryAsync(InputText, forceSentence: true, forceDirectionToEnglish: null);
    }

    [RelayCommand]
    public async Task FlipSentenceDirectionAsync()
    {
        IsSettingsOpen = false;
        await RunQueryAsync(InputText, forceSentence: true, forceDirectionToEnglish: !_lastTranslatedToEnglish);
    }

    [RelayCommand]
    public async Task LookupWordAsync(string? word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        IsSettingsOpen = false;
        InputText = word;
        await RunQueryAsync(word, forceSentence: false, forceDirectionToEnglish: null);
    }

    [RelayCommand]
    private void SpeakHeadword(string? accentHint)
    {
        if (string.IsNullOrWhiteSpace(Headword)) return;
        _speechService.Speak(Headword, accentHint);
    }

    [RelayCommand]
    private void ClearInput()
    {
        CancelActiveQuery();
        InputText = string.Empty;
        ResetView();
    }

    [RelayCommand]
    private void CopyResult()
    {
        var textToCopy = IsSentenceView
            ? SentenceTranslationText
            : BuildDictionaryCopyText();

        if (string.IsNullOrWhiteSpace(textToCopy)) return;

        if (Win32Clipboard.TrySetTextFast(textToCopy))
        {
            _ = ShowBriefToastAsync("已复制");
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(textToCopy);
            _ = ShowBriefToastAsync("已复制");
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenGlossariesFolder()
    {
        var sourcePath = _settingsStore.ResolveGlossarySourcePath(Settings);
        var target = Directory.Exists(sourcePath)
            ? sourcePath
            : Path.GetDirectoryName(sourcePath);

        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target)) return;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    /// <summary>
    /// Ultra-fast background-first hotkey capture handler:
    /// For words/phrases, executes sub-millisecond SQLite lookup OFF the UI thread BEFORE popping the window,
    /// then updates the UI and displays the window in ONE atomic frame (zero empty-flash, zero double layout!).
    /// For long sentences, displays the window immediately and streams tokens from local GPU/CPU.
    /// </summary>
    public void HandleCapturedSelectionFast(string capturedText, Action showWindowAction)
    {
        var cleanedDisplay = TextCleaner.CleanForSentence(capturedText, Settings.EnablePdfTextCleaning);
        var effectiveInput = string.IsNullOrWhiteSpace(cleanedDisplay) ? capturedText.Trim() : cleanedDisplay;
        if (string.IsNullOrWhiteSpace(effectiveInput)) return;

        var intent = QueryRouter.Classify(effectiveInput, Settings.EnablePdfTextCleaning);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        if (intent == QueryIntent.DictionaryFirst)
        {
            var sw = Stopwatch.StartNew();
            var dbPath = _settingsStore.ResolveDatabasePath(Settings);
            var glossarySource = _settingsStore.ResolveGlossarySourcePath(Settings);

            LookupOutput? outcome = null;
            Exception? lookupEx = null;
            try
            {
                outcome = _dictEngine.Lookup(effectiveInput, dbPath, glossarySource, Settings);
            }
            catch (Exception ex)
            {
                lookupEx = ex;
            }
            sw.Stop();

            if (lookupEx is null && outcome is { Status: LookupStatus.Success })
            {
                var finalOutcome = outcome;
                var elapsed = sw.Elapsed;
                _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () =>
                {
                    CancelActiveQuery();
                    IsSettingsOpen = false;
                    InputText = effectiveInput;
                    ResetView();
                    DisplayDictionaryResult(finalOutcome, elapsed);
                    showWindowAction();
                });
                return;
            }

            if (lookupEx is null && outcome is { Status: LookupStatus.Error })
            {
                var errMsg = outcome.ErrorMessage ?? "词库读取失败";
                _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () =>
                {
                    CancelActiveQuery();
                    IsSettingsOpen = false;
                    InputText = effectiveInput;
                    ResetView();
                    ShowError(errMsg);
                    showWindowAction();
                });
                return;
            }

            if (lookupEx is not null)
            {
                var errMsg = lookupEx.Message;
                _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () =>
                {
                    CancelActiveQuery();
                    IsSettingsOpen = false;
                    InputText = effectiveInput;
                    ResetView();
                    ShowError(errMsg);
                    showWindowAction();
                });
                return;
            }

            if (!Settings.EnableSentenceTranslation || !_llamaService.HasLocalEngineAndModel(Settings))
            {
                _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () =>
                {
                    CancelActiveQuery();
                    IsSettingsOpen = false;
                    InputText = effectiveInput;
                    ResetView();
                    ShowError("本地词库未收录该词条");
                    showWindowAction();
                });
                return;
            }
        }

        // Sentence translation (or fallback for unrecognized phrases): show window immediately & stream!
        _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, async () =>
        {
            IsSettingsOpen = false;
            InputText = effectiveInput;
            showWindowAction();
            await RunQueryAsync(effectiveInput, forceSentence: true, forceDirectionToEnglish: null);
        });
    }

    public async Task HandleCapturedSelectionAsync(string capturedText)
    {
        IsSettingsOpen = false;
        var cleanedDisplay = TextCleaner.CleanForSentence(capturedText, Settings.EnablePdfTextCleaning);
        InputText = string.IsNullOrWhiteSpace(cleanedDisplay) ? capturedText.Trim() : cleanedDisplay;
        await RunQueryAsync(InputText, forceSentence: false, forceDirectionToEnglish: null);
    }

    public void SyncFromSettings()
    {
        IsTopmost = Settings.IsTopmost;
        IsAutoMouseSelectionEnabled = Settings.EnableAutoMouseSelection;
        UpdateHotkeyHints();
    }

    private void UpdateEngineBadge(string status, bool ready)
    {
        IsEngineReady = ready;
        EngineStatusTooltip = $"本地离线句译引擎: {status}";
        if (ready)
        {
            EngineBadgeText = _llamaService.IsRunningWithGpu ? "GPU" : "CPU";
        }
        else if (status.Contains("纯词典"))
        {
            EngineBadgeText = "纯词典";
        }
        else if (status.Contains("加载") || status.Contains("切换"))
        {
            EngineBadgeText = "预热中";
        }
        else
        {
            EngineBadgeText = "待机";
        }
    }

    private void UpdateHotkeyHints()
    {
        LookupHotkeyDisplay = HotkeyParser.FormatForDisplay(Settings.LookupHotkey);
        ToggleHotkeyDisplay = HotkeyParser.FormatForDisplay(Settings.ToggleWindowHotkey);
        InputPlaceholder = string.IsNullOrWhiteSpace(LookupHotkeyDisplay)
            ? "输入单词或句子，按 Enter 查译..."
            : $"输入单词或句子，按 Enter 查译（{LookupHotkeyDisplay} 划词）";
    }

    private async Task RunQueryAsync(string rawInput, bool forceSentence, bool? forceDirectionToEnglish)
    {
        CancelActiveQuery();
        var cts = new CancellationTokenSource();
        _activeQueryCts = cts;
        var ct = cts.Token;

        ResetView();

        if (string.IsNullOrWhiteSpace(rawInput)) return;

        var intent = forceSentence
            ? QueryIntent.SentenceDirect
            : QueryRouter.Classify(rawInput, Settings.EnablePdfTextCleaning);

        if (intent == QueryIntent.Empty) return;

        if (intent == QueryIntent.DictionaryFirst)
        {
            var sw = Stopwatch.StartNew();
            var dbPath = _settingsStore.ResolveDatabasePath(Settings);
            var glossarySource = _settingsStore.ResolveGlossarySourcePath(Settings);

            try
            {
                var outcome = await Task.Run(
                    () => _dictEngine.Lookup(rawInput, dbPath, glossarySource, Settings, ct),
                    ct);
                sw.Stop();

                if (ct.IsCancellationRequested) return;

                if (outcome.Status == LookupStatus.Success)
                {
                    DisplayDictionaryResult(outcome, sw.Elapsed);
                    return;
                }

                if (outcome.Status == LookupStatus.Error)
                {
                    ShowError(outcome.ErrorMessage ?? "词库读取失败");
                    return;
                }

                if (!Settings.EnableSentenceTranslation || !_llamaService.HasLocalEngineAndModel(Settings))
                {
                    ShowError("本地词库未收录该词条");
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
                return;
            }
        }

        if (!Settings.EnableSentenceTranslation)
        {
            ShowError("当前为长句，请在设置中开启「离线整句翻译」");
            return;
        }

        await RunSentenceTranslationAsync(rawInput, forceDirectionToEnglish, ct);
    }

    private async Task RunSentenceTranslationAsync(string rawInput, bool? forceDirectionToEnglish, CancellationToken ct)
    {
        var cleaned = TextCleaner.CleanForSentence(rawInput, Settings.EnablePdfTextCleaning);
        if (string.IsNullOrWhiteSpace(cleaned)) return;

        var toEnglish = forceDirectionToEnglish ?? TextCleaner.IsPredominantlyChinese(cleaned);
        _lastTranslatedToEnglish = toEnglish;
        DirectionLabel = toEnglish ? "中 → 英" : "英 → 中";
        ModeBadge = _llamaService.IsReady
            ? (_llamaService.IsRunningWithGpu ? "HY-MT · GPU" : "HY-MT · CPU")
            : (Settings.UseGpu ? "HY-MT · GPU" : "HY-MT · CPU");
        LatencyText = _llamaService.IsReady ? "翻译中..." : "首次加载模型中...";
        HasResult = true;
        IsSentenceView = true;
        IsDictionaryView = false;
        IsBusy = true;
        SentenceTranslationText = string.Empty;
        AppliedGlossaryChips.Clear();

        try
        {
            var res = await _llamaService.TranslateSentenceAsync(
                cleaned,
                toEnglish,
                Settings,
                onTokenDelta: delta =>
                {
                    _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            SentenceTranslationText += delta;
                        }
                    });
                },
                cancellationToken: ct);

            if (ct.IsCancellationRequested) return;

            SentenceTranslationText = res.TranslatedText;
            ModeBadge = res.UsedGpu
                ? "HY-MT · GPU"
                : res.FallbackToCpu ? "HY-MT · CPU(回退)" : "HY-MT · CPU";
            LatencyText = $"{res.Elapsed.TotalSeconds:F2}s";

            AppliedGlossaryChips.Clear();
            foreach (var (src, dst, _) in res.AppliedTerms)
            {
                AppliedGlossaryChips.Add($"{src} → {dst}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void DisplayDictionaryResult(LookupOutput outcome, TimeSpan elapsed)
    {
        HasResult = true;
        IsDictionaryView = true;
        IsSentenceView = false;
        HasError = false;

        Headword = outcome.Headword;
        ModeBadge = outcome.IsChineseToEnglish ? "中 → 英" : "本地词典";
        LatencyText = elapsed.TotalMilliseconds < 1.0
            ? "<1ms"
            : $"{elapsed.TotalMilliseconds:F1}ms";

        foreach (var s in outcome.Symbols) Symbols.Add(s);
        foreach (var t in outcome.Tags) Tags.Add(t);
        foreach (var m in outcome.Meanings)
        {
            if (m.IsAcademic) AcademicMeanings.Add(m);
            else GeneralMeanings.Add(m);
        }
        foreach (var g in outcome.Inflections.ToDisplayGroups()) InflectionGroups.Add(g);
        foreach (var n in outcome.Notes) Notes.Add(n);
    }

    private void ShowError(string message)
    {
        HasResult = true;
        HasError = true;
        IsDictionaryView = false;
        IsSentenceView = false;
        IsBusy = false;
        ErrorMessage = message;
    }

    private void ResetView()
    {
        HasResult = false;
        HasError = false;
        IsDictionaryView = false;
        IsSentenceView = false;
        IsBusy = false;
        ErrorMessage = string.Empty;
        ModeBadge = string.Empty;
        LatencyText = string.Empty;
        Headword = string.Empty;
        SentenceTranslationText = string.Empty;

        Symbols.Clear();
        Tags.Clear();
        AcademicMeanings.Clear();
        GeneralMeanings.Clear();
        InflectionGroups.Clear();
        Notes.Clear();
        AppliedGlossaryChips.Clear();
    }

    private string BuildDictionaryCopyText()
    {
        if (string.IsNullOrWhiteSpace(Headword)) return string.Empty;
        var lines = new List<string> { Headword };
        if (Symbols.Count > 0)
            lines.Add(string.Join("  ", Symbols.Select(s => $"{s.Label} /{s.Phonetic}/")));
        foreach (var m in AcademicMeanings.Concat(GeneralMeanings))
            lines.Add(string.IsNullOrWhiteSpace(m.PartOfSpeech) ? m.JoinedMeans : $"{m.PartOfSpeech} {m.JoinedMeans}");
        return string.Join(Environment.NewLine, lines);
    }

    private async Task ShowBriefToastAsync(string text)
    {
        CopyToastText = text;
        await Task.Delay(1400);
        if (CopyToastText == text) CopyToastText = string.Empty;
    }

    private void CancelActiveQuery()
    {
        try { _activeQueryCts?.Cancel(); } catch { }
        _activeQueryCts?.Dispose();
        _activeQueryCts = null;
    }
}
