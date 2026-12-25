using System.Text.RegularExpressions;
using SoftInk.Models;

namespace SoftInk.Services;

public static partial class EcdictParser
{
    [GeneratedRegex(@"^(?<pos>(?:[a-z]{1,6}\.)|(?:vt\.|vi\.|adj\.|adv\.|prep\.|conj\.|pron\.|num\.|art\.|int\.|abbr\.|aux\.|pl\.|suf\.|pref\.|comb\.|det\.|inf\.|part\.|linkv\.|modalv\.))\s*(?<rest>.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex PosPrefixRegex();

    [GeneratedRegex(@"^(?<tag>\[[^\]]+\])\s*(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex BracketPrefixRegex();

    private static readonly Dictionary<string, string> PosNormalization = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a."] = "adj.",
        ["ad."] = "adv.",
        ["adj."] = "adj.",
        ["adv."] = "adv.",
        ["n."] = "n.",
        ["v."] = "v.",
        ["vt."] = "vt.",
        ["vi."] = "vi.",
        ["prep."] = "prep.",
        ["conj."] = "conj.",
        ["pron."] = "pron.",
        ["num."] = "num.",
        ["art."] = "art.",
        ["int."] = "int.",
        ["abbr."] = "abbr.",
        ["pl."] = "pl.",
        ["aux."] = "aux.",
        ["det."] = "det.",
        ["suf."] = "suf.",
        ["pref."] = "pref.",
        ["comb."] = "comb.",
        ["inf."] = "inf.",
        ["part."] = "part.",
        ["linkv."] = "linkv.",
        ["modalv."] = "modalv."
    };

    private static readonly Dictionary<string, string> TagLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zk"] = "中考",
        ["gk"] = "高考",
        ["cet4"] = "CET4",
        ["cet6"] = "CET6",
        ["ky"] = "考研",
        ["toefl"] = "TOEFL",
        ["ielts"] = "IELTS",
        ["gre"] = "GRE"
    };

    public static List<ParsedSymbol> ParsePhonetics(string? rawPhonetic)
    {
        var symbols = new List<ParsedSymbol>();
        if (string.IsNullOrWhiteSpace(rawPhonetic)) return symbols;

        var splitIdx = rawPhonetic.IndexOf("(?@)", StringComparison.Ordinal);
        if (splitIdx >= 0)
        {
            var ukPart = CleanSinglePhonetic(rawPhonetic[..splitIdx].TrimEnd(';', ' '));
            var usPart = CleanSinglePhonetic(rawPhonetic[(splitIdx + 4)..]);
            if (!string.IsNullOrWhiteSpace(ukPart)) symbols.Add(new ParsedSymbol("英", ukPart));
            if (!string.IsNullOrWhiteSpace(usPart)) symbols.Add(new ParsedSymbol("美", usPart));
            return symbols;
        }

        var cleaned = CleanSinglePhonetic(rawPhonetic);
        if (!string.IsNullOrWhiteSpace(cleaned))
        {
            symbols.Add(new ParsedSymbol("IPA", cleaned));
        }

        return symbols;
    }

    public static string CleanSinglePhonetic(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return raw.Trim()
            .Trim('/', '[', ']')
            .Replace('^', 'ɡ')
            .Replace('\u04D9', 'ə')
            .Replace(':', 'ː')
            .Replace('\'', 'ˈ')
            .Replace(',', 'ˌ')
            .Trim();
    }

    public static List<ParsedMeaning> ParseTranslation(string? rawTranslation, bool includeWebDefinitions)
    {
        var result = new List<ParsedMeaning>();
        if (string.IsNullOrWhiteSpace(rawTranslation)) return result;

        var normalized = rawTranslation.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\r\n", "\n");
        var lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var hasNonWeb = lines.Any(l => !l.StartsWith("[网络]", StringComparison.Ordinal));

        foreach (var line in lines)
        {
            var isWeb = line.StartsWith("[网络]", StringComparison.Ordinal);
            if (isWeb && !includeWebDefinitions && hasNonWeb) continue;

            string pos;
            string body;

            var posMatch = PosPrefixRegex().Match(line);
            if (posMatch.Success)
            {
                var rawPos = posMatch.Groups["pos"].Value;
                pos = PosNormalization.TryGetValue(rawPos, out var norm) ? norm : rawPos.ToLowerInvariant();
                body = posMatch.Groups["rest"].Value.Trim();
            }
            else
            {
                var bracketMatch = BracketPrefixRegex().Match(line);
                if (bracketMatch.Success)
                {
                    var rawTag = bracketMatch.Groups["tag"].Value;
                    pos = rawTag == "[网络]" ? "Web" : rawTag;
                    body = bracketMatch.Groups["rest"].Value.Trim();
                }
                else
                {
                    pos = string.Empty;
                    body = line;
                }
            }

            if (!string.IsNullOrWhiteSpace(body))
            {
                AddMeaning(result, pos, body);
            }
        }

        return result;
    }

    public static void AddMeaning(List<ParsedMeaning> list, string pos, string meaningText, bool isAcademic = false)
    {
        var cleaned = meaningText.Trim().TrimEnd(';', '；');
        if (string.IsNullOrWhiteSpace(cleaned)) return;

        var existing = list.FirstOrDefault(m =>
            string.Equals(m.PartOfSpeech, pos, StringComparison.OrdinalIgnoreCase) &&
            m.IsAcademic == isAcademic);
        if (existing is null)
        {
            existing = new ParsedMeaning(pos, [], isAcademic);
            list.Add(existing);
        }

        if (!existing.Means.Contains(cleaned, StringComparer.Ordinal))
        {
            existing.Means.Add(cleaned);
        }
    }

    public static ParsedInflections ParseExchange(string? rawExchange)
    {
        var inflections = new ParsedInflections();
        if (string.IsNullOrWhiteSpace(rawExchange)) return inflections;

        foreach (var part in rawExchange.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colonIdx = part.IndexOf(':');
            if (colonIdx <= 0 || colonIdx >= part.Length - 1) continue;

            var code = part[..colonIdx].Trim();
            var value = part[(colonIdx + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(value)) continue;

            switch (code)
            {
                case "s": AddUnique(inflections.Plurals, value); break;
                case "p": AddUnique(inflections.PastTense, value); break;
                case "d": AddUnique(inflections.PastParticiple, value); break;
                case "i": AddUnique(inflections.PresentParticiple, value); break;
                case "3": AddUnique(inflections.ThirdPersonSingular, value); break;
                case "r":
                case "b": AddUnique(inflections.Comparative, value); break;
                case "t":
                case "z": AddUnique(inflections.Superlative, value); break;
                case "0": inflections.Lemma ??= value; break;
            }
        }

        return inflections;
    }

    public static List<string> FormatTags(string? rawTag, int collins, int oxford)
    {
        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(rawTag))
        {
            foreach (var token in rawTag.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TagLabels.TryGetValue(token, out var label))
                {
                    AddUnique(tags, label);
                }
            }
        }
        if (oxford > 0) AddUnique(tags, "牛津3000");
        if (collins > 0) AddUnique(tags, $"柯林斯★{collins}");
        return tags;
    }

    public static string FormatConciseGloss(string? rawTranslation)
    {
        if (string.IsNullOrWhiteSpace(rawTranslation)) return string.Empty;
        var normalized = rawTranslation.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\r\n", "\n");
        var lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var nonWeb = lines.Where(l => !l.StartsWith("[网络]", StringComparison.Ordinal)).ToList();
        var effective = nonWeb.Count > 0 ? nonWeb : lines.ToList();
        var joined = string.Join("；", effective.Take(2));
        return joined.Length > 72 ? joined[..72] + "…" : joined;
    }

    private static void AddUnique(List<string> target, string value)
    {
        if (!target.Contains(value, StringComparer.OrdinalIgnoreCase)) target.Add(value);
    }
}
