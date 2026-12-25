using System.IO;
using Microsoft.Data.Sqlite;
using SoftInk.Models;

namespace SoftInk.Services;

/// <summary>
/// Thread-safe offline dictionary lookup engine combining Layer 1 (Academic Glossary CSV)
/// and Layer 2 (ECDICT SQLite database with lemma mapping and CJK bigram FTS5).
/// </summary>
public sealed class LocalDictEngine : IDisposable
{
    private const string SelectWordColumns = """
        SELECT id, word, word_lower, sw, phonetic, pos, translation, definition,
               collins, oxford, tag, bnc, frq, exchange, rank_score
        FROM words
        """;

    private readonly GlossaryStore _glossary;
    private readonly object _dbLock = new();
    private SqliteConnection? _sharedConn;
    private string? _sharedConnPath;

    public LocalDictEngine(GlossaryStore glossary)
    {
        _glossary = glossary;
    }

    /// <summary>
    /// Pre-opens the read-only mmap SQLite connection and warms root B-tree pages in background
    /// so even the very first hotkey lookup finishes in &lt;1ms.
    /// </summary>
    public void WarmUp(string? dbPath)
    {
        if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath)) return;
        try
        {
            lock (_dbLock)
            {
                var conn = GetOrOpenConnectionLocked(dbPath);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id FROM words WHERE word_lower = 'the' LIMIT 1";
                _ = cmd.ExecuteScalar();
            }
        }
        catch
        {
        }
    }

    public LookupOutput Lookup(
        string rawQuery,
        string dbPath,
        string? glossaryPath,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var cleaned = TextCleaner.CleanForWord(rawQuery, settings.EnablePdfTextCleaning);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return new LookupOutput { Status = LookupStatus.NoResult };
        }

        if (settings.EnableAcademicGlossary && !string.IsNullOrWhiteSpace(glossaryPath))
        {
            _glossary.EnsureLoaded(glossaryPath);
        }

        var hasDb = !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath);
        if (!hasDb && (!settings.EnableAcademicGlossary || _glossary.EntryCount == 0))
        {
            return new LookupOutput
            {
                Status = LookupStatus.Error,
                ErrorMessage = $"未找到本地词库文件: {dbPath}"
            };
        }

        if (TextCleaner.ContainsChinese(cleaned))
        {
            if (!settings.EnableChineseToEnglish)
            {
                return new LookupOutput { Status = LookupStatus.NoResult };
            }
            return LookupChineseToEnglish(cleaned, dbPath, hasDb, settings, cancellationToken);
        }

        return LookupEnglishToChinese(cleaned, dbPath, hasDb, settings, cancellationToken);
    }

    private LookupOutput LookupEnglishToChinese(
        string query,
        string dbPath,
        bool hasDb,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var output = new LookupOutput();
        var glossaryHits = settings.EnableAcademicGlossary ? _glossary.LookupEnglish(query) : [];

        WordRow? primaryRow = null;
        WordRow? lemmaRow = null;
        string? resolvedViaLemma = null;

        if (hasDb)
        {
            lock (_dbLock)
            {
                var conn = GetOrOpenConnectionLocked(dbPath);
                cancellationToken.ThrowIfCancellationRequested();

                primaryRow = QueryByWordLower(conn, query.ToLowerInvariant(), cancellationToken);

                if (primaryRow is null)
                {
                    var sw = TextCleaner.NormalizeSw(query);
                    if (sw.Length >= 2) primaryRow = QueryBySw(conn, sw, cancellationToken);
                }

                if (primaryRow is null)
                {
                    var lemma = QueryLemma(conn, query.ToLowerInvariant(), cancellationToken);
                    if (!string.IsNullOrWhiteSpace(lemma))
                    {
                        primaryRow = QueryByWordLower(conn, lemma, cancellationToken);
                        if (primaryRow is not null) resolvedViaLemma = primaryRow.Word;
                    }
                }

                if (primaryRow is null)
                {
                    foreach (var candidate in GenerateFallbackCandidates(query.ToLowerInvariant()))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (glossaryHits.Count == 0 && settings.EnableAcademicGlossary)
                        {
                            var cg = _glossary.LookupEnglish(candidate);
                            if (cg.Count > 0) { glossaryHits = cg; resolvedViaLemma ??= cg[0].Term; }
                        }

                        var hit = QueryByWordLower(conn, candidate, cancellationToken);
                        if (hit is not null)
                        {
                            primaryRow = hit;
                            resolvedViaLemma ??= hit.Word;
                            break;
                        }
                    }
                }

                if (primaryRow is not null)
                {
                    var parsedEx = EcdictParser.ParseExchange(primaryRow.Exchange);
                    var baseLemma = parsedEx.Lemma ?? QueryLemma(conn, primaryRow.WordLower, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(baseLemma) &&
                        !string.Equals(baseLemma, primaryRow.WordLower, StringComparison.OrdinalIgnoreCase))
                    {
                        if (glossaryHits.Count == 0 && settings.EnableAcademicGlossary)
                        {
                            glossaryHits = _glossary.LookupEnglish(baseLemma);
                        }

                        if (string.IsNullOrWhiteSpace(primaryRow.Phonetic) ||
                            string.IsNullOrWhiteSpace(primaryRow.Tag) ||
                            primaryRow.Translation.Length < 40)
                        {
                            lemmaRow = QueryByWordLower(conn, baseLemma.ToLowerInvariant(), cancellationToken);
                            if (lemmaRow is not null) resolvedViaLemma ??= lemmaRow.Word;
                        }
                    }
                }
            }
        }
        else if (glossaryHits.Count == 0 && settings.EnableAcademicGlossary)
        {
            foreach (var candidate in GenerateFallbackCandidates(query.ToLowerInvariant()))
            {
                var cg = _glossary.LookupEnglish(candidate);
                if (cg.Count > 0) { glossaryHits = cg; resolvedViaLemma = cg[0].Term; break; }
            }
        }

        if (glossaryHits.Count == 0 && primaryRow is null)
        {
            output.Status = LookupStatus.NoResult;
            return output;
        }

        output.Status = LookupStatus.Success;
        output.Headword = primaryRow?.Word ?? glossaryHits[0].Term;

        var phoneticSource = !string.IsNullOrWhiteSpace(primaryRow?.Phonetic)
            ? primaryRow!.Phonetic
            : !string.IsNullOrWhiteSpace(lemmaRow?.Phonetic)
                ? lemmaRow!.Phonetic
                : glossaryHits.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.Phonetic))?.Phonetic;

        output.Symbols.AddRange(EcdictParser.ParsePhonetics(phoneticSource));

        // Layer 1: Academic Glossary prioritized at top
        if (glossaryHits.Count > 0)
        {
            AddUnique(output.Tags, "科研术语");
            foreach (var entry in glossaryHits)
            {
                AddUnique(output.Tags, entry.Domain);
                var posLabel = string.IsNullOrWhiteSpace(entry.Pos)
                    ? entry.Domain
                    : $"{entry.Domain} · {entry.Pos}";

                foreach (var part in entry.Zh.Split(['；', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    EcdictParser.AddMeaning(output.Meanings, posLabel, part, isAcademic: true);
                }

                var noteParts = new List<string>();
                if (!string.Equals(entry.Term, output.Headword, StringComparison.OrdinalIgnoreCase))
                    noteParts.Add(entry.Term);
                if (entry.Aliases.Count > 0)
                    noteParts.Add($"别名: {string.Join(", ", entry.Aliases)}");
                if (!string.IsNullOrWhiteSpace(entry.EnNote))
                    noteParts.Add(entry.EnNote);
                if (noteParts.Count > 0)
                    AddUnique(output.Notes, $"[{entry.Domain}] " + string.Join(" — ", noteParts));
            }
        }

        // Layer 2: ECDICT
        if (primaryRow is not null)
        {
            MergeMeanings(output.Meanings, EcdictParser.ParseTranslation(primaryRow.Translation, settings.IncludeWebDefinitions));
            MergeInflections(output.Inflections, EcdictParser.ParseExchange(primaryRow.Exchange));
            foreach (var t in EcdictParser.FormatTags(primaryRow.Tag, primaryRow.Collins, primaryRow.Oxford))
                AddUnique(output.Tags, t);
        }

        if (lemmaRow is not null)
        {
            MergeMeanings(output.Meanings, EcdictParser.ParseTranslation(lemmaRow.Translation, settings.IncludeWebDefinitions));
            MergeInflections(output.Inflections, EcdictParser.ParseExchange(lemmaRow.Exchange));
            foreach (var t in EcdictParser.FormatTags(lemmaRow.Tag, lemmaRow.Collins, lemmaRow.Oxford))
                AddUnique(output.Tags, t);
        }

        if (!string.IsNullOrWhiteSpace(resolvedViaLemma) &&
            !string.Equals(resolvedViaLemma, query, StringComparison.OrdinalIgnoreCase))
        {
            AddUnique(output.Notes, $"词形还原 → {resolvedViaLemma}");
        }

        if (settings.ShowEnglishDefinition)
        {
            var defRaw = !string.IsNullOrWhiteSpace(primaryRow?.Definition) ? primaryRow!.Definition : lemmaRow?.Definition;
            if (!string.IsNullOrWhiteSpace(defRaw))
            {
                foreach (var dl in defRaw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(2))
                    AddUnique(output.Notes, $"EN: {dl}");
            }
        }

        return output;
    }

    private LookupOutput LookupChineseToEnglish(
        string query,
        string dbPath,
        bool hasDb,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var output = new LookupOutput
        {
            Headword = query,
            IsChineseToEnglish = true
        };

        var maxResults = Math.Clamp(settings.MaxReverseResults, 1, 20);
        var seenWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var exactGlossary = new List<GlossaryEntry>();
        var partialGlossary = new List<GlossaryEntry>();
        if (settings.EnableAcademicGlossary)
        {
            foreach (var (entry, isExact) in _glossary.LookupChinese(query, maxResults))
            {
                if (isExact) exactGlossary.Add(entry);
                else partialGlossary.Add(entry);
            }
        }

        var exactEcdict = new List<(WordRow Row, int Score)>();
        var partialEcdict = new List<(WordRow Row, int Score)>();
        if (hasDb)
        {
            var ftsQuery = TextCleaner.BuildCjkFtsQuery(query);
            if (!string.IsNullOrWhiteSpace(ftsQuery))
            {
                List<WordRow> candidates;
                lock (_dbLock)
                {
                    var conn = GetOrOpenConnectionLocked(dbPath);
                    candidates = QueryChineseFts(conn, ftsQuery, Math.Max(maxResults * 8, 48), cancellationToken);
                }

                foreach (var w in candidates)
                {
                    var (score, isExact) = ScoreReverseCandidate(w, query);
                    if (isExact) exactEcdict.Add((w, score));
                    else partialEcdict.Add((w, score));
                }

                exactEcdict = exactEcdict.OrderByDescending(x => x.Score).ThenBy(x => x.Row.Word.Length).ToList();
                partialEcdict = partialEcdict.OrderByDescending(x => x.Score).ThenBy(x => x.Row.Word.Length).ToList();
            }
        }

        void AppendGlossary(GlossaryEntry entry)
        {
            if (output.Meanings.Count >= maxResults || !seenWords.Add(entry.Term)) return;

            AddUnique(output.Tags, "中→英");
            AddUnique(output.Tags, "科研术语");
            AddUnique(output.Tags, entry.Domain);

            var aliasSuffix = entry.Aliases.Count > 0 ? $" ({entry.Aliases[0]})" : string.Empty;
            var posLabel = $"{entry.Term}{aliasSuffix}";
            var meanParts = new List<string> { $"[{entry.Domain}]" };
            if (!string.IsNullOrWhiteSpace(entry.Pos)) meanParts.Add(entry.Pos);
            if (!string.IsNullOrWhiteSpace(entry.Phonetic)) meanParts.Add($"/{EcdictParser.CleanSinglePhonetic(entry.Phonetic)}/");
            meanParts.Add(entry.Zh);

            EcdictParser.AddMeaning(output.Meanings, posLabel, string.Join(" ", meanParts), isAcademic: true);

            if (output.Notes.Count < 2 && !string.IsNullOrWhiteSpace(entry.EnNote))
                AddUnique(output.Notes, $"{entry.Term}: {entry.EnNote}");
        }

        void AppendEcdict(WordRow row)
        {
            if (output.Meanings.Count >= maxResults || !seenWords.Add(row.Word)) return;
            if (row.Word.EndsWith('s') && seenWords.Contains(row.Word[..^1])) return;

            AddUnique(output.Tags, "中→英");
            var gloss = EcdictParser.FormatConciseGloss(row.Translation);
            var phonetic = EcdictParser.CleanSinglePhonetic(row.Phonetic);
            var displayMean = string.IsNullOrWhiteSpace(phonetic) ? gloss : $"/{phonetic}/  {gloss}";
            EcdictParser.AddMeaning(output.Meanings, row.Word, displayMean);
        }

        foreach (var g in exactGlossary) AppendGlossary(g);
        foreach (var e in exactEcdict) AppendEcdict(e.Row);
        foreach (var g in partialGlossary) AppendGlossary(g);
        foreach (var e in partialEcdict) AppendEcdict(e.Row);

        output.Status = output.Meanings.Count > 0 ? LookupStatus.Success : LookupStatus.NoResult;
        return output;
    }

    private static (int Score, bool IsExact) ScoreReverseCandidate(WordRow row, string query)
    {
        var score = row.RankScore;
        var tr = row.Translation;
        var isExact = false;

        var segments = tr.Split(['\n', ';', '；', ',', '，', '、', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Any(s => string.Equals(s, query, StringComparison.Ordinal)))
        {
            score += 25000;
            isExact = true;
        }
        else if (tr.Contains(query, StringComparison.Ordinal))
        {
            score += 6000;
        }

        if (tr.Contains("复数", StringComparison.Ordinal) ||
            tr.Contains("过去式", StringComparison.Ordinal) ||
            tr.Contains("过去分词", StringComparison.Ordinal) ||
            tr.Contains("现在分词", StringComparison.Ordinal))
        {
            score -= 8000;
            isExact = false;
        }

        if (row.Word.Length <= 20 && !row.Word.Contains('\'')) score += 1000;
        return (score, isExact);
    }

    private SqliteConnection GetOrOpenConnectionLocked(string dbPath)
    {
        if (_sharedConn is not null &&
            _sharedConn.State == System.Data.ConnectionState.Open &&
            string.Equals(_sharedConnPath, dbPath, StringComparison.OrdinalIgnoreCase))
        {
            return _sharedConn;
        }

        _sharedConn?.Dispose();
        _sharedConn = OpenReadOnlyConnection(dbPath);
        _sharedConnPath = dbPath;
        return _sharedConn;
    }

    private static SqliteConnection OpenReadOnlyConnection(string dbPath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        };
        var conn = new SqliteConnection(builder.ToString());
        conn.Open();

        // Memory-map read-only SQLite pages for sub-millisecond zero-syscall lookups
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA mmap_size = 268435456; PRAGMA cache_size = -16384; PRAGMA temp_store = MEMORY;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public void Dispose()
    {
        lock (_dbLock)
        {
            _sharedConn?.Dispose();
            _sharedConn = null;
            _sharedConnPath = null;
        }
    }

    private static WordRow? QueryByWordLower(SqliteConnection conn, string wordLower, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"{SelectWordColumns} WHERE word_lower = @w ORDER BY rank_score DESC LIMIT 1";
        cmd.Parameters.AddWithValue("@w", wordLower);
        ct.ThrowIfCancellationRequested();
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWordRow(reader) : null;
    }

    private static WordRow? QueryBySw(SqliteConnection conn, string sw, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"{SelectWordColumns} WHERE sw = @sw ORDER BY rank_score DESC LIMIT 1";
        cmd.Parameters.AddWithValue("@sw", sw);
        ct.ThrowIfCancellationRequested();
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWordRow(reader) : null;
    }

    private static string? QueryLemma(SqliteConnection conn, string formLower, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT lemma_lower FROM lemma_map WHERE form_lower = @f LIMIT 1";
        cmd.Parameters.AddWithValue("@f", formLower);
        ct.ThrowIfCancellationRequested();
        return cmd.ExecuteScalar() as string;
    }

    private static List<WordRow> QueryChineseFts(SqliteConnection conn, string ftsQuery, int limit, CancellationToken ct)
    {
        var list = new List<WordRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT w.id, w.word, w.word_lower, w.sw, w.phonetic, w.pos, w.translation, w.definition,
                   w.collins, w.oxford, w.tag, w.bnc, w.frq, w.exchange, w.rank_score
            FROM zh_fts f
            JOIN words w ON w.id = f.rowid
            WHERE zh_fts MATCH @q
            ORDER BY w.rank_score DESC
            LIMIT @lim
            """;
        cmd.Parameters.AddWithValue("@q", ftsQuery);
        cmd.Parameters.AddWithValue("@lim", limit);
        ct.ThrowIfCancellationRequested();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadWordRow(reader));
        return list;
    }

    private static WordRow ReadWordRow(SqliteDataReader r) => new(
        r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7),
        r.GetInt32(8), r.GetInt32(9), r.GetString(10), r.GetInt32(11),
        r.GetInt32(12), r.GetString(13), r.GetInt32(14));

    internal static IEnumerable<string> GenerateFallbackCandidates(string wordLower)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { wordLower };

        static IEnumerable<string> YieldUnique(HashSet<string> s, string? c)
        {
            if (!string.IsNullOrWhiteSpace(c) && c.Length >= 2 && s.Add(c)) yield return c;
        }

        var spellingPairs = new (string From, string To)[]
        {
            ("isation", "ization"), ("ization", "isation"),
            ("ised", "ized"), ("ized", "ised"),
            ("ising", "izing"), ("izing", "ising"),
            ("ise", "ize"), ("ize", "ise"),
            ("elling", "eling"), ("elled", "eled"),
            ("our", "or"), ("or", "our")
        };

        foreach (var (from, to) in spellingPairs)
        {
            if (wordLower.EndsWith(from, StringComparison.Ordinal) && wordLower.Length > from.Length + 2)
                foreach (var c in YieldUnique(seen, wordLower[..^from.Length] + to)) yield return c;
        }

        if (wordLower.EndsWith("ies", StringComparison.Ordinal) && wordLower.Length > 4)
            foreach (var c in YieldUnique(seen, wordLower[..^3] + "y")) yield return c;
        if (wordLower.EndsWith("ied", StringComparison.Ordinal) && wordLower.Length > 4)
            foreach (var c in YieldUnique(seen, wordLower[..^3] + "y")) yield return c;
        if (wordLower.EndsWith("es", StringComparison.Ordinal) && wordLower.Length > 4)
        {
            foreach (var c in YieldUnique(seen, wordLower[..^2])) yield return c;
            foreach (var c in YieldUnique(seen, wordLower[..^1])) yield return c;
        }
        if (wordLower.EndsWith("s", StringComparison.Ordinal) && !wordLower.EndsWith("ss", StringComparison.Ordinal) && wordLower.Length > 3)
            foreach (var c in YieldUnique(seen, wordLower[..^1])) yield return c;
        if (wordLower.EndsWith("ed", StringComparison.Ordinal) && wordLower.Length > 4)
        {
            foreach (var c in YieldUnique(seen, wordLower[..^2])) yield return c;
            foreach (var c in YieldUnique(seen, wordLower[..^1])) yield return c;
            if (wordLower.Length > 5 && wordLower[^3] == wordLower[^4])
                foreach (var c in YieldUnique(seen, wordLower[..^3])) yield return c;
        }
        if (wordLower.EndsWith("ing", StringComparison.Ordinal) && wordLower.Length > 5)
        {
            foreach (var c in YieldUnique(seen, wordLower[..^3])) yield return c;
            foreach (var c in YieldUnique(seen, wordLower[..^3] + "e")) yield return c;
            if (wordLower.Length > 6 && wordLower[^4] == wordLower[^5])
                foreach (var c in YieldUnique(seen, wordLower[..^4])) yield return c;
        }
    }

    private static void MergeMeanings(List<ParsedMeaning> target, List<ParsedMeaning> incoming)
    {
        foreach (var item in incoming)
            foreach (var m in item.Means)
                EcdictParser.AddMeaning(target, item.PartOfSpeech, m, item.IsAcademic);
    }

    private static void MergeInflections(ParsedInflections target, ParsedInflections incoming)
    {
        CopyUnique(target.Plurals, incoming.Plurals);
        CopyUnique(target.PastTense, incoming.PastTense);
        CopyUnique(target.PastParticiple, incoming.PastParticiple);
        CopyUnique(target.PresentParticiple, incoming.PresentParticiple);
        CopyUnique(target.ThirdPersonSingular, incoming.ThirdPersonSingular);
        CopyUnique(target.Comparative, incoming.Comparative);
        CopyUnique(target.Superlative, incoming.Superlative);
        target.Lemma ??= incoming.Lemma;
    }

    private static void CopyUnique(List<string> target, List<string> source)
    {
        foreach (var v in source) AddUnique(target, v);
    }

    private static void AddUnique(List<string> target, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !target.Contains(value, StringComparer.OrdinalIgnoreCase))
            target.Add(value);
    }
}
