using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SoftInk.Models;

namespace SoftInk.Services;

/// <summary>
/// Thread-safe, hot-reloading multi-file academic glossary store.
/// Supports loading an entire directory of *.csv glossary packs (e.g. general_academic.csv,
/// ecology_rs_cmip_ml.csv, or any user-contributed CSV) as well as a single CSV file.
/// </summary>
public sealed class GlossaryStore : IDisposable
{
    private sealed record Snapshot(
        string? SourcePath,
        string Fingerprint,
        int FileCount,
        IReadOnlyList<string> LoadedFileNames,
        List<GlossaryEntry> Entries,
        Dictionary<string, List<GlossaryEntry>> ExactIndex,
        Dictionary<string, List<GlossaryEntry>> SwIndex
    );

    private Snapshot _snapshot = new(
        null,
        string.Empty,
        0,
        [],
        [],
        new(StringComparer.OrdinalIgnoreCase),
        new(StringComparer.OrdinalIgnoreCase));
    private readonly object _reloadLock = new();
    private FileSystemWatcher? _watcher;
    private string? _watchedDir;
    private int _dirty = 1;
    private long _lastStatCheckTick;
    private const long FallbackStatThrottleMs = 5000;

    public int EntryCount => Volatile.Read(ref _snapshot).Entries.Count;
    public int LoadedFileCount => Volatile.Read(ref _snapshot).FileCount;
    public IReadOnlyList<string> LoadedFileNames => Volatile.Read(ref _snapshot).LoadedFileNames;
    public string? LoadedPath => Volatile.Read(ref _snapshot).SourcePath;

    /// <summary>
    /// Resolves the active glossary directory (or custom file/folder) and seeds default bundled CSV packs
    /// into %LocalAppData%\SoftInk\glossaries\ on first launch so users can freely edit or drop in new CSV files.
    /// </summary>
    public static string ResolveEffectiveGlossarySource(
        string configuredPath,
        string userAppDataDir,
        string bundledGlossariesDir)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return configuredPath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(userAppDataDir))
        {
            var userGlossariesDir = Path.Combine(userAppDataDir, "glossaries");
            try
            {
                Directory.CreateDirectory(userGlossariesDir);

                var hasAnyCsv = Directory.EnumerateFiles(userGlossariesDir, "*.csv").Any();
                if (!hasAnyCsv && Directory.Exists(bundledGlossariesDir))
                {
                    foreach (var srcFile in Directory.EnumerateFiles(bundledGlossariesDir, "*.csv"))
                    {
                        var destFile = Path.Combine(userGlossariesDir, Path.GetFileName(srcFile));
                        if (!File.Exists(destFile))
                        {
                            File.Copy(srcFile, destFile, overwrite: false);
                        }
                    }
                }

                if (Directory.EnumerateFiles(userGlossariesDir, "*.csv").Any())
                {
                    return userGlossariesDir;
                }
            }
            catch
            {
                // Fall back to bundled directory
            }
        }

        return bundledGlossariesDir;
    }

    public int EnsureLoaded(string? sourcePath, bool forceReload = false)
    {
        var current = Volatile.Read(ref _snapshot);
        if (!forceReload &&
            Volatile.Read(ref _dirty) == 0 &&
            current.Entries.Count > 0 &&
            string.Equals(current.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase) &&
            (Environment.TickCount64 - Interlocked.Read(ref _lastStatCheckTick)) < FallbackStatThrottleMs)
        {
            return current.Entries.Count;
        }

        var files = DiscoverCsvFiles(sourcePath);
        if (files.Count == 0)
        {
            if (forceReload || current.Entries.Count > 0)
            {
                Volatile.Write(
                    ref _snapshot,
                    new Snapshot(
                        sourcePath,
                        string.Empty,
                        0,
                        [],
                        [],
                        new(StringComparer.OrdinalIgnoreCase),
                        new(StringComparer.OrdinalIgnoreCase)));
            }
            Volatile.Write(ref _dirty, 0);
            Interlocked.Exchange(ref _lastStatCheckTick, Environment.TickCount64);
            return 0;
        }

        var fingerprint = ComputeFingerprint(files);
        if (!forceReload &&
            string.Equals(current.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            Volatile.Write(ref _dirty, 0);
            Interlocked.Exchange(ref _lastStatCheckTick, Environment.TickCount64);
            return current.Entries.Count;
        }

        lock (_reloadLock)
        {
            EnsureWatcherLocked(sourcePath);
            files = DiscoverCsvFiles(sourcePath);
            fingerprint = ComputeFingerprint(files);
            current = _snapshot;
            if (!forceReload &&
                string.Equals(current.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                Volatile.Write(ref _dirty, 0);
                Interlocked.Exchange(ref _lastStatCheckTick, Environment.TickCount64);
                return current.Entries.Count;
            }

            var entries = new List<GlossaryEntry>();
            var loadedNames = new List<string>(files.Count);

            foreach (var file in files)
            {
                try
                {
                    entries.AddRange(ParseCsvFile(file));
                    loadedNames.Add(Path.GetFileName(file));
                }
                catch
                {
                    // Skip a single malformed/locked CSV without breaking other glossary packs
                }
            }

            var exactIndex = new Dictionary<string, List<GlossaryEntry>>(StringComparer.OrdinalIgnoreCase);
            var swIndex = new Dictionary<string, List<GlossaryEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                IndexKey(exactIndex, swIndex, entry.Term, entry);
                foreach (var alias in entry.Aliases)
                {
                    IndexKey(exactIndex, swIndex, alias, entry);
                }
            }

            Volatile.Write(
                ref _snapshot,
                new Snapshot(sourcePath, fingerprint, loadedNames.Count, loadedNames, entries, exactIndex, swIndex));
            Volatile.Write(ref _dirty, 0);
            Interlocked.Exchange(ref _lastStatCheckTick, Environment.TickCount64);
            return entries.Count;
        }
    }

    private void EnsureWatcherLocked(string? sourcePath)
    {
        var dir = Directory.Exists(sourcePath)
            ? sourcePath
            : File.Exists(sourcePath) ? Path.GetDirectoryName(sourcePath) : null;

        if (string.Equals(_watchedDir, dir, StringComparison.OrdinalIgnoreCase))
            return;

        _watcher?.Dispose();
        _watcher = null;
        _watchedDir = null;

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        try
        {
            var fsw = new FileSystemWatcher(dir, "*.csv")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            fsw.Created += (_, _) => Volatile.Write(ref _dirty, 1);
            fsw.Changed += (_, _) => Volatile.Write(ref _dirty, 1);
            fsw.Deleted += (_, _) => Volatile.Write(ref _dirty, 1);
            fsw.Renamed += (_, _) => Volatile.Write(ref _dirty, 1);
            _watcher = fsw;
            _watchedDir = dir;
        }
        catch
        {
            // Fall back cleanly to periodic stat checks
        }
    }

    public void Dispose()
    {
        lock (_reloadLock)
        {
            _watcher?.Dispose();
            _watcher = null;
            _watchedDir = null;
        }
    }

    public List<GlossaryEntry> LookupEnglish(string query)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.Entries.Count == 0 || string.IsNullOrWhiteSpace(query)) return [];

        var trimmed = query.Trim();
        if (snap.ExactIndex.TryGetValue(trimmed, out var exactHits)) return [.. exactHits];

        var sw = TextCleaner.NormalizeSw(trimmed);
        if (sw.Length >= 2 && snap.SwIndex.TryGetValue(sw, out var swHits)) return [.. swHits];

        return [];
    }

    public List<(GlossaryEntry Entry, bool IsExact)> LookupChinese(string query, int maxResults)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.Entries.Count == 0 || string.IsNullOrWhiteSpace(query)) return [];

        var q = query.Trim();
        var scored = new List<(GlossaryEntry Entry, int Score, bool IsExact)>();

        foreach (var entry in snap.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Zh)) continue;
            var zhParts = entry.Zh.Split(['；', ';', '、', '（', '）', '(', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (zhParts.Any(p => string.Equals(p, q, StringComparison.Ordinal)))
            {
                scored.Add((entry, 100, true));
            }
            else if (entry.Zh.StartsWith(q, StringComparison.Ordinal))
            {
                scored.Add((entry, 80, false));
            }
            else if (entry.Zh.Contains(q, StringComparison.Ordinal))
            {
                scored.Add((entry, 50, false));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Zh.Length)
            .Take(maxResults)
            .Select(x => (x.Entry, x.IsExact))
            .ToList();
    }

    /// <summary>
    /// Finds academic glossary terms occurring inside a sentence so the local neural model can apply exact domain terminology.
    /// </summary>
    public List<(string SourceTerm, string TargetTerm, string Domain)> FindTermsInSentence(
        string sentence,
        bool isChineseSource,
        int maxTerms = 8)
    {
        var snap = Volatile.Read(ref _snapshot);
        if (snap.Entries.Count == 0 || string.IsNullOrWhiteSpace(sentence)) return [];

        var hits = new List<(string SourceTerm, string TargetTerm, string Domain)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (isChineseSource)
        {
            foreach (var entry in snap.Entries)
            {
                var zhCandidates = entry.Zh.Split(['；', ';', '（', '）', '(', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var zh in zhCandidates)
                {
                    if (zh.Length >= 2 && sentence.Contains(zh, StringComparison.Ordinal) && seen.Add(zh))
                    {
                        hits.Add((zh, entry.Term, entry.Domain));
                        break;
                    }
                }
                if (hits.Count >= maxTerms) break;
            }
        }
        else
        {
            foreach (var entry in snap.Entries)
            {
                var primaryZh = entry.Zh.Split(['；', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? entry.Zh;
                var candidates = new List<string> { entry.Term };
                candidates.AddRange(entry.Aliases);

                foreach (var term in candidates)
                {
                    if (term.Length < 2) continue;
                    // Short 2-3 char uppercase acronyms require case-sensitive whole-word matching to avoid false positives (e.g. "ES", "RF", "SM", "EC", "DA")
                    var isShortAcronym = term.Length <= 3 && term.All(c => char.IsUpper(c) || char.IsDigit(c));
                    var options = isShortAcronym ? RegexOptions.None : RegexOptions.IgnoreCase;
                    var pattern = $@"(?<![A-Za-z0-9]){Regex.Escape(term)}(?![A-Za-z0-9])";
                    if (Regex.IsMatch(sentence, pattern, options) && seen.Add(term))
                    {
                        hits.Add((term, primaryZh, entry.Domain));
                        break;
                    }
                }
                if (hits.Count >= maxTerms) break;
            }
        }

        return hits;
    }

    private static List<string> DiscoverCsvFiles(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return [];

        if (File.Exists(sourcePath))
        {
            return [sourcePath];
        }

        if (Directory.Exists(sourcePath))
        {
            return Directory
                .EnumerateFiles(sourcePath, "*.csv", SearchOption.TopDirectoryOnly)
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        return [];
    }

    private static string ComputeFingerprint(List<string> files)
    {
        var sb = new StringBuilder(files.Count * 64);
        foreach (var f in files)
        {
            try
            {
                var info = new FileInfo(f);
                sb.Append(f).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append(';');
            }
            catch
            {
                sb.Append(f).Append("|err;");
            }
        }
        return sb.ToString();
    }

    private static void IndexKey(
        Dictionary<string, List<GlossaryEntry>> exactIndex,
        Dictionary<string, List<GlossaryEntry>> swIndex,
        string key,
        GlossaryEntry entry)
    {
        var trimmed = key.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        if (!exactIndex.TryGetValue(trimmed, out var list))
        {
            list = [];
            exactIndex[trimmed] = list;
        }
        if (!list.Contains(entry)) list.Add(entry);

        var sw = TextCleaner.NormalizeSw(trimmed);
        if (sw.Length >= 2)
        {
            if (!swIndex.TryGetValue(sw, out var swList))
            {
                swList = [];
                swIndex[sw] = swList;
            }
            if (!swList.Contains(entry)) swList.Add(entry);
        }
    }

    private static List<GlossaryEntry> ParseCsvFile(string csvPath)
    {
        var entries = new List<GlossaryEntry>();
        using var stream = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var headerSkipped = false;
        while (reader.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;

            var fields = ParseCsvLine(line);
            if (!headerSkipped)
            {
                headerSkipped = true;
                if (fields.Count > 0 && string.Equals(fields[0].Trim(), "term", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            if (fields.Count < 6) continue;

            var term = fields[0].Trim();
            var aliasesRaw = fields[1].Trim();
            var domain = fields[2].Trim();
            var pos = fields[3].Trim();
            var phonetic = fields[4].Trim();
            var zh = fields[5].Trim();
            var enNote = fields.Count > 6 ? fields[6].Trim() : string.Empty;

            if (string.IsNullOrWhiteSpace(term) || string.IsNullOrWhiteSpace(zh)) continue;

            var aliases = string.IsNullOrWhiteSpace(aliasesRaw)
                ? (IReadOnlyList<string>)[]
                : aliasesRaw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            entries.Add(new GlossaryEntry(
                term,
                aliases,
                string.IsNullOrWhiteSpace(domain) ? "科研术语" : domain,
                pos,
                phonetic,
                zh,
                enNote));
        }

        return entries;
    }

    internal static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>(7);
        var sb = new StringBuilder(line.Length);
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQuotes = false;
                }
                else sb.Append(ch);
            }
            else
            {
                if (ch == '"') inQuotes = true;
                else if (ch == ',') { fields.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(ch);
            }
        }

        fields.Add(sb.ToString());
        return fields;
    }
}
