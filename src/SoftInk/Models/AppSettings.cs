namespace SoftInk.Models;

public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public sealed class AppSettings
{
    // --- Appearance ---
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public double WindowWidth { get; set; } = 472;
    public double WindowHeight { get; set; } = 484;
    public bool IsTopmost { get; set; } = true;

    // --- System & Startup (Respectful opt-in default for open-source users) ---
    public bool AutoStart { get; set; } = false;

    // --- Hotkeys & Selection ---
    public string LookupHotkey { get; set; } = "Alt+D";
    public string ToggleWindowHotkey { get; set; } = "Alt+G";
    public bool EnableAutoMouseSelection { get; set; } = false;
    public bool EnablePdfTextCleaning { get; set; } = true;

    // --- Local Dictionary & Multi-Glossary ---
    public bool EnableAcademicGlossary { get; set; } = true;
    public bool EnableChineseToEnglish { get; set; } = true;
    public bool ShowEnglishDefinition { get; set; } = false;
    public bool IncludeWebDefinitions { get; set; } = false;
    public int MaxReverseResults { get; set; } = 8;
    public string CustomDatabasePath { get; set; } = string.Empty;
    /// <summary>
    /// Optional custom path to either a glossaries directory (*.csv) or a single CSV file.
    /// Empty uses %LocalAppData%\SoftInk\glossaries\ (auto-seeded from bundled Data\glossaries\).
    /// </summary>
    public string CustomGlossaryPath { get; set; } = string.Empty;

    // --- Local Sentence Translation (HY-MT1.5-1.8B or any GGUF via llama.cpp) ---
    public bool EnableSentenceTranslation { get; set; } = true;
    public bool UseGpu { get; set; } = true;
    public bool AutoUnloadOnIdle { get; set; } = false;
    public int IdleUnloadMinutes { get; set; } = 5;
    public string CustomModelPath { get; set; } = string.Empty;
}
