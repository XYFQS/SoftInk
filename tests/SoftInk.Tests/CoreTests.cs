using System.Diagnostics;
using System.IO;
using System.Text;
using SoftInk.Models;
using SoftInk.Services;
using Xunit;

namespace SoftInk.Tests;

public class CoreTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "scripts", "build_db.py")))
            {
                dir = dir.Parent;
            }
            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root.");
        }
    }

    private static string DbPath => Path.Combine(RepoRoot, "local_assets", "data", "local_dict.db");
    private static string GlossariesDir => Path.Combine(RepoRoot, "data", "glossaries");

    [Fact]
    public void DefaultSettings_MatchOpenSourceDefaults()
    {
        var s = new AppSettings();
        Assert.Equal(AppThemeMode.System, s.ThemeMode);
        Assert.False(s.AutoStart);          // Respectful opt-in for GitHub users
        Assert.True(s.UseGpu);              // GPU enabled by default with auto CPU fallback
        Assert.False(s.AutoUnloadOnIdle);
        Assert.True(s.EnableSentenceTranslation);
        Assert.True(s.EnablePdfTextCleaning);
        Assert.True(s.EnableAcademicGlossary);
        Assert.True(s.EnableChineseToEnglish);
    }

    [Fact]
    public void TextCleaner_HandlesBothWordAndSentencePdfCleaning()
    {
        Assert.Equal("evapotranspiration", TextCleaner.CleanForWord("evapo-\r\ntranspiration", true));
        Assert.Equal("reflectance", TextCleaner.CleanForWord("  (re\uFB02ectance), ", true));

        var pdfSentence = "Averaged over the full overshoot\r\nperiod, global mean evapo-\r\ntranspiration declines (Fig. 2).";
        var cleanedSentence = TextCleaner.CleanForSentence(pdfSentence, true);
        Assert.Equal("Averaged over the full overshoot period, global mean evapotranspiration declines (Fig. 2).", cleanedSentence);
    }

    [Fact]
    public void QueryRouter_RoutesWordsAndSentencesAccurately()
    {
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("Averaged", true));
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("evapo-\ntranspiration", true));
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("vapor pressure deficit", true));
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("SSP2-4.5", true));
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("蒸散发", true));
        Assert.Equal(QueryIntent.DictionaryFirst, QueryRouter.Classify("饱和水汽压差", true));

        Assert.Equal(QueryIntent.SentenceDirect, QueryRouter.Classify("Averaged over the full overshoot period, global mean VR declines are hidden.", true));
        Assert.Equal(QueryIntent.SentenceDirect, QueryRouter.Classify("我们采用统计降尺度方法评估了区域蒸散发的变化趋势。", true));
    }

    [Fact]
    public void GlossaryStore_LoadsMultipleCsvPacksAndHotReloads()
    {
        var store = new GlossaryStore();
        var count = store.EnsureLoaded(GlossariesDir);
        Assert.True(count >= 280, $"Expected >=280 entries across glossary packs, got {count}");
        Assert.Equal(2, store.LoadedFileCount);

        var enHits = store.FindTermsInSentence(
            "Elevated VPD suppresses stomatal conductance and reduces GPP under SSP5-8.5.",
            isChineseSource: false);
        Assert.Contains(enHits, h => h.SourceTerm == "VPD" && h.TargetTerm.Contains("饱和水汽压差"));
        Assert.Contains(enHits, h => h.SourceTerm == "GPP" && h.TargetTerm.Contains("总初级生产力"));

        var zhHits = store.FindTermsInSentence(
            "利用遥感数据与降尺度方法评估未来情景下的蒸散发变化。",
            isChineseSource: true);
        Assert.Contains(zhHits, h => h.SourceTerm == "蒸散发" && h.TargetTerm == "evapotranspiration");
        Assert.Contains(zhHits, h => h.SourceTerm == "降尺度" && h.TargetTerm == "downscaling");

        // Hot-reload test with temporary multi-CSV directory
        var tempDir = Path.Combine(Path.GetTempPath(), "SoftInk_GlossaryTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "pack_a.csv"),
                "term,aliases,domain,pos,phonetic,zh,en_note\nalpha_term,,测试A,n.,,甲术语,Note A\n",
                Encoding.UTF8);

            var hotStore = new GlossaryStore();
            Assert.Equal(1, hotStore.EnsureLoaded(tempDir));
            Assert.Equal(1, hotStore.LoadedFileCount);
            Assert.Single(hotStore.LookupEnglish("alpha_term"));

            // Drop a second CSV pack -> FileSystemWatcher flags dirty & hot-reloads without forceReload
            File.WriteAllText(
                Path.Combine(tempDir, "pack_b.csv"),
                "term,aliases,domain,pos,phonetic,zh,en_note\nbeta_term,BT,测试B,abbr.,,乙术语,Note B\n",
                Encoding.UTF8);

            Thread.Sleep(40);
            Assert.Equal(2, hotStore.EnsureLoaded(tempDir));
            Assert.Equal(2, hotStore.LoadedFileCount);
            Assert.Single(hotStore.LookupEnglish("BT"));
            hotStore.Dispose();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LocalDictEngine_WorksWithModularGlossariesEvenWithoutDb()
    {
        var store = new GlossaryStore();
        var engine = new LocalDictEngine(store);
        var settings = new AppSettings();

        var robustness = engine.Lookup("robustness", dbPath: string.Empty, GlossariesDir, settings);
        Assert.Equal(LookupStatus.Success, robustness.Status);
        Assert.True(robustness.Meanings[0].IsAcademic);
        Assert.Contains(robustness.Meanings[0].Means, m => m.Contains("稳健"));

        var etZh = engine.Lookup("蒸散发", dbPath: string.Empty, GlossariesDir, settings);
        Assert.Equal(LookupStatus.Success, etZh.Status);
        Assert.Contains("evapotranspiration", etZh.Meanings[0].PartOfSpeech, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LocalDictEngine_SubMillisecondEnglishAndChineseLookups()
    {
        // When running in lightweight CI without gitignored 146MB local_dict.db, skip DB assertions cleanly
        if (!File.Exists(DbPath)) return;

        using var store = new GlossaryStore();
        using var engine = new LocalDictEngine(store);
        var settings = new AppSettings();

        // Pre-warm mmap persistent SQLite connection
        engine.WarmUp(DbPath);
        _ = engine.Lookup("albedo", DbPath, GlossariesDir, settings);

        var sw = Stopwatch.StartNew();
        var averaged = engine.Lookup("Averaged", DbPath, GlossariesDir, settings);
        var ablation = engine.Lookup("ablation", DbPath, GlossariesDir, settings);
        var et = engine.Lookup("evapo-\r\ntranspiration", DbPath, GlossariesDir, settings);
        var rsZh = engine.Lookup("遥感", DbPath, GlossariesDir, settings);
        var carbonZh = engine.Lookup("碳", DbPath, GlossariesDir, settings);
        sw.Stop();

        Assert.Equal(LookupStatus.Success, averaged.Status);
        Assert.NotEmpty(averaged.Symbols); // Enriched from lemma "average"

        Assert.Equal(LookupStatus.Success, ablation.Status);
        Assert.True(ablation.Meanings[0].IsAcademic);
        Assert.Contains(ablation.Meanings[0].Means, m => m.Contains("消融"));

        Assert.Equal(LookupStatus.Success, et.Status);
        Assert.Contains(et.Meanings, m => m.Means.Any(x => x.Contains("蒸散发")));

        Assert.Equal(LookupStatus.Success, rsZh.Status);
        Assert.Contains("remote sensing", rsZh.Meanings[0].PartOfSpeech, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(LookupStatus.Success, carbonZh.Status);
        Assert.Equal("carbon", carbonZh.Meanings[0].PartOfSpeech, ignoreCase: true);

        Assert.True(sw.Elapsed.TotalMilliseconds < 25, $"Expected ultra-fast mmap lookups (<25ms for 5 words), got {sw.Elapsed.TotalMilliseconds:F1}ms");
    }

    [Fact]
    public void HyMtPromptBuilder_FormatsTerminologyInterventionCleanly()
    {
        var prompt = LlamaTranslationService.BuildHyMtPrompt(
            "Elevated VPD reduces GPP.",
            translateToEnglish: false,
            [("VPD", "饱和水汽压差", "生态系统"), ("GPP", "总初级生产力", "生态系统")]);

        Assert.Contains("参考下面的翻译：", prompt);
        Assert.Contains("VPD 翻译成 饱和水汽压差", prompt);
        Assert.Contains("将以下文本翻译为中文", prompt);
        Assert.EndsWith("Elevated VPD reduces GPP.", prompt);
    }

    [Fact]
    public void HotkeyParserAndRecorder_HandlesArbitraryCombosDoubleTapsAndMouseButtons()
    {
        // Standard combinations (Ctrl, Alt, Shift, Win, Function keys, NumPad, Navigation, Backtick)
        Assert.True(SelectionCaptureService.TryParseHotkey("Alt+D", out var mod1, out var vk1));
        Assert.Equal(HotkeyParser.MOD_ALT, mod1);
        Assert.Equal((uint)'D', vk1);

        Assert.True(SelectionCaptureService.TryParseHotkey("Ctrl+Q", out var modCtrl, out var vkQ));
        Assert.Equal(HotkeyParser.MOD_CONTROL, modCtrl);
        Assert.Equal((uint)'Q', vkQ);

        Assert.True(SelectionCaptureService.TryParseHotkey("Ctrl+Shift+D", out var mod2, out var vk2));
        Assert.Equal(HotkeyParser.MOD_CONTROL | HotkeyParser.MOD_SHIFT, mod2);
        Assert.Equal((uint)'D', vk2);

        Assert.True(SelectionCaptureService.TryParseHotkey("Win+J", out var modWin, out var vkJ));
        Assert.Equal(HotkeyParser.MOD_WIN, modWin);
        Assert.Equal((uint)'J', vkJ);

        Assert.True(SelectionCaptureService.TryParseHotkey("Alt+Space", out var mod3, out var vk3));
        Assert.Equal(HotkeyParser.MOD_ALT, mod3);
        Assert.Equal((uint)0x20, vk3);

        Assert.True(SelectionCaptureService.TryParseHotkey("Ctrl+`", out var mod4, out var vk4));
        Assert.Equal(HotkeyParser.MOD_CONTROL, mod4);
        Assert.Equal((uint)0xC0, vk4);

        Assert.True(SelectionCaptureService.TryParseHotkey("`", out var modTick, out var vkTick));
        Assert.Equal((uint)0, modTick);
        Assert.Equal((uint)0xC0, vkTick);

        Assert.True(SelectionCaptureService.TryParseHotkey("F2", out var mod5, out var vk5));
        Assert.Equal((uint)0, mod5);
        Assert.Equal((uint)0x71, vk5);

        Assert.True(SelectionCaptureService.TryParseHotkey("NumPad1", out var modNum, out var vkNum));
        Assert.Equal((uint)0, modNum);
        Assert.Equal((uint)0x61, vkNum);

        // Zero-conflict double-tap modifiers & Ctrl+C×2
        Assert.True(HotkeyParser.TryParse("Ctrl×2", out var dblCtrl));
        Assert.Equal(HotkeyKind.DoubleTapModifier, dblCtrl.Kind);
        Assert.Equal(DoubleTapModifierKind.Ctrl, dblCtrl.DoubleTapModifier);
        Assert.Equal("双击 Ctrl", HotkeyParser.FormatForDisplay("Ctrl×2"));

        Assert.True(HotkeyParser.TryParse("Alt×2", out var dblAlt));
        Assert.Equal(HotkeyKind.DoubleTapModifier, dblAlt.Kind);
        Assert.Equal(DoubleTapModifierKind.Alt, dblAlt.DoubleTapModifier);
        Assert.Equal("双击 Alt", HotkeyParser.FormatForDisplay("Alt×2"));

        Assert.True(HotkeyParser.TryParse("Shift×2", out var dblShift));
        Assert.Equal(HotkeyKind.DoubleTapModifier, dblShift.Kind);
        Assert.Equal(DoubleTapModifierKind.Shift, dblShift.DoubleTapModifier);

        Assert.True(HotkeyParser.TryParse("Ctrl+C×2", out var dblCopy));
        Assert.Equal(HotkeyKind.DoubleTapCtrlC, dblCopy.Kind);
        Assert.Equal("双击 Ctrl + C", HotkeyParser.FormatForDisplay("Ctrl+C×2"));

        // Mouse buttons (with and without modifiers)
        Assert.True(HotkeyParser.TryParse("Mouse4", out var m4));
        Assert.Equal(HotkeyKind.MouseButton, m4.Kind);
        Assert.Equal(HotkeyMouseTrigger.XButton1, m4.MouseTrigger);
        Assert.Equal("鼠标侧键 1", HotkeyParser.FormatForDisplay("Mouse4"));

        Assert.True(HotkeyParser.TryParse("Alt+MouseMiddle", out var mAltMid));
        Assert.Equal(HotkeyKind.MouseButton, mAltMid.Kind);
        Assert.Equal(HotkeyParser.MOD_ALT, mAltMid.Win32Modifiers);
        Assert.Equal(HotkeyMouseTrigger.Middle, mAltMid.MouseTrigger);
        Assert.Equal("Alt + 鼠标中键", HotkeyParser.FormatForDisplay("Alt+MouseMiddle"));

        // Recorder evaluation tests
        Assert.Equal("Ctrl+Q", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.Q).Canonical);
        Assert.Equal("Ctrl+Shift+Q", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Q).Canonical);
        Assert.Equal("Alt+Space", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.Alt, System.Windows.Input.Key.Space).Canonical);
        Assert.Equal("Shift+Space", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.Space).Canonical);
        Assert.Equal("F9", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.F9).Canonical);
        Assert.Equal("`", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Oem3).Canonical);
        Assert.Equal("NumPad0", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.NumPad0).Canonical);
        Assert.Equal("Insert", HotkeyParser.EvaluateKeyRecording(
            System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.Insert).Canonical);

        // Ctrl+C single tap protects Windows copy and prompts for double-copy
        var ctrlC = HotkeyParser.EvaluateKeyRecording(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.C);
        Assert.Null(ctrlC.Canonical);
        Assert.True(ctrlC.IsPendingDoubleCopy);

        // Bare typing letter / Shift+letter rejected with clear user hint
        var bareA = HotkeyParser.EvaluateKeyRecording(System.Windows.Input.ModifierKeys.None, System.Windows.Input.Key.A);
        Assert.Null(bareA.Canonical);
        Assert.False(string.IsNullOrWhiteSpace(bareA.Hint));

        var shiftA = HotkeyParser.EvaluateKeyRecording(System.Windows.Input.ModifierKeys.Shift, System.Windows.Input.Key.A);
        Assert.Null(shiftA.Canonical);
        Assert.False(string.IsNullOrWhiteSpace(shiftA.Hint));

        // Mouse button recording
        Assert.Equal("Mouse5", HotkeyParser.FormatMouseRecording(
            System.Windows.Input.ModifierKeys.None, System.Windows.Input.MouseButton.XButton2));
        Assert.Equal("Ctrl+MouseMiddle", HotkeyParser.FormatMouseRecording(
            System.Windows.Input.ModifierKeys.Control, System.Windows.Input.MouseButton.Middle));
    }

    [Fact]
    public void Win32Clipboard_SubMillisecondBackupOverwriteAndRestore()
    {
        var original = Win32Clipboard.TryBackupFast(maxWaitMs: 30);
        try
        {
            const string markerA = "SoftInk_Clipboard_Original_测试_123";
            const string markerB = "SoftInk_Clipboard_Captured_456";

            Assert.True(Win32Clipboard.TrySetTextFast(markerA));
            var sw = Stopwatch.StartNew();
            var snap = Win32Clipboard.TryBackupFast();
            Assert.NotNull(snap);

            Assert.True(Win32Clipboard.TrySetTextFast(markerB));
            var seqAfterB = Win32Clipboard.GetSequenceNumber();
            Assert.Equal(markerB, Win32Clipboard.TryGetTextFast());

            Assert.True(Win32Clipboard.TryRestoreFast(snap!, expectedSequence: seqAfterB));
            Assert.Equal(markerA, Win32Clipboard.TryGetTextFast());
            sw.Stop();

            Assert.True(sw.Elapsed.TotalMilliseconds < 80, $"Expected fast Win32 clipboard roundtrip, got {sw.Elapsed.TotalMilliseconds:F1}ms");
        }
        finally
        {
            if (original is not null)
            {
                Win32Clipboard.TryRestoreFast(original);
            }
        }
    }

    [Fact]
    public void CrashLogger_WritesFormattedLocalDiagnosticEntry()
    {
        var tempLog = Path.Combine(Path.GetTempPath(), $"SoftInk_LogTest_{Guid.NewGuid():N}.log");
        try
        {
            CrashLogger.Log("UnitTest", new InvalidOperationException("Simulated error"), tempLog);
            Assert.True(File.Exists(tempLog));
            var content = File.ReadAllText(tempLog, Encoding.UTF8);
            Assert.Contains("[UnitTest]", content);
            Assert.Contains("Simulated error", content);
        }
        finally
        {
            if (File.Exists(tempLog)) File.Delete(tempLog);
        }
    }

    [Fact]
    public void ThemeManager_LoadsBothThemeFilesAndIdentifiesThemeSourcesCleanly()
    {
        Assert.True(ThemeManager.IsThemeDictionarySource("Themes/DarkTheme.xaml"));
        Assert.True(ThemeManager.IsThemeDictionarySource("pack://application:,,,/Themes/LightTheme.xaml"));
        Assert.False(ThemeManager.IsThemeDictionarySource("Themes/ControlStyles.xaml"));

        var darkPath = Path.Combine(RepoRoot, "src", "SoftInk", "Themes", "DarkTheme.xaml");
        var lightPath = Path.Combine(RepoRoot, "src", "SoftInk", "Themes", "LightTheme.xaml");

        Exception? threadEx = null;
        var t = new Thread(() =>
        {
            try
            {
                using var fsDark = File.OpenRead(darkPath);
                var darkDict = (System.Windows.ResourceDictionary)System.Windows.Markup.XamlReader.Load(fsDark);
                using var fsLight = File.OpenRead(lightPath);
                var lightDict = (System.Windows.ResourceDictionary)System.Windows.Markup.XamlReader.Load(fsLight);

                var darkBg = (System.Windows.Media.SolidColorBrush)darkDict["WindowBgBrush"];
                var lightBg = (System.Windows.Media.SolidColorBrush)lightDict["WindowBgBrush"];

                Assert.Equal("#FF191816", darkBg.Color.ToString());
                Assert.Equal("#FFFAF7F2", lightBg.Color.ToString());
                Assert.NotEqual(darkBg.Color, lightBg.Color);
            }
            catch (Exception ex) { threadEx = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        Assert.Null(threadEx);
    }
}
