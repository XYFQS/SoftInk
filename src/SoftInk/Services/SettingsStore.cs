using System.IO;
using System.Text.Json;
using SoftInk.Models;

namespace SoftInk.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string UserDataDir { get; }
    public string SettingsFilePath { get; }
    public string AppBaseDir { get; }

    public SettingsStore()
    {
        AppBaseDir = AppContext.BaseDirectory;
        UserDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoftInk");
        SettingsFilePath = Path.Combine(UserDataDir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.WindowWidth = Math.Clamp(loaded.WindowWidth, 356, 1200);
                    loaded.WindowHeight = Math.Clamp(loaded.WindowHeight, 260, 1000);
                    loaded.IdleUnloadMinutes = Math.Clamp(loaded.IdleUnloadMinutes, 1, 120);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted config
        }

        var defaults = new AppSettings();
        Save(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(UserDataDir);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Ignore transient IO failures
        }
    }

    public string ResolveDatabasePath(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.CustomDatabasePath))
            return settings.CustomDatabasePath.Trim();

        return FindAssetFile("Data", "local_dict.db");
    }

    public string ResolveGlossarySourcePath(AppSettings settings)
    {
        var bundledDir = FindAssetDirectory(Path.Combine("Data", "glossaries"));
        return GlossaryStore.ResolveEffectiveGlossarySource(settings.CustomGlossaryPath, UserDataDir, bundledDir);
    }

    public string ResolveLlamaServerPath()
    {
        return FindAssetFile(Path.Combine("Runtime", "llama"), "llama-server.exe");
    }

    public string ResolveModelPath(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.CustomModelPath))
            return settings.CustomModelPath.Trim();

        var primary = FindAssetFile("Models", "HY-MT1.5-1.8B-Q4_K_M.gguf");
        if (File.Exists(primary)) return primary;

        // Auto-discover any .gguf model placed in Models/
        foreach (var root in GetSearchRoots())
        {
            var modelsDir = Path.Combine(root, "Models");
            if (Directory.Exists(modelsDir))
            {
                var first = Directory.EnumerateFiles(modelsDir, "*.gguf").FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(first)) return first;
            }
        }

        return primary;
    }

    private string FindAssetFile(string relativeDir, string fileName)
    {
        foreach (var root in GetSearchRoots())
        {
            var candidate = Path.Combine(root, relativeDir, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return Path.Combine(AppBaseDir, relativeDir, fileName);
    }

    private string FindAssetDirectory(string relativeDir)
    {
        foreach (var root in GetSearchRoots())
        {
            var candidate = Path.Combine(root, relativeDir);
            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "*.csv").Any())
            {
                return candidate;
            }
        }
        return Path.Combine(AppBaseDir, relativeDir);
    }

    private IEnumerable<string> GetSearchRoots()
    {
        yield return AppBaseDir;
        var dir = new DirectoryInfo(AppBaseDir);
        for (var i = 0; i < 6 && dir.Parent is not null; i++)
        {
            dir = dir.Parent;
            yield return dir.FullName;
            yield return Path.Combine(dir.FullName, "local_assets");
        }
    }
}
