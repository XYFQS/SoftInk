namespace SoftInk.Models;

public enum LookupStatus
{
    None,
    Success,
    NoResult,
    Error
}

public sealed record WordRow(
    long Id,
    string Word,
    string WordLower,
    string Sw,
    string Phonetic,
    string Pos,
    string Translation,
    string Definition,
    int Collins,
    int Oxford,
    string Tag,
    int Bnc,
    int Frq,
    string Exchange,
    int RankScore
);

public sealed record ParsedSymbol(string Label, string Phonetic);

public sealed record ParsedMeaning(string PartOfSpeech, List<string> Means, bool IsAcademic = false)
{
    public string JoinedMeans => string.Join("；", Means);
}

public sealed record InflectionGroup(string Title, List<string> Forms);

public sealed class ParsedInflections
{
    public List<string> Plurals { get; } = [];
    public List<string> PastTense { get; } = [];
    public List<string> PastParticiple { get; } = [];
    public List<string> PresentParticiple { get; } = [];
    public List<string> ThirdPersonSingular { get; } = [];
    public List<string> Comparative { get; } = [];
    public List<string> Superlative { get; } = [];
    public string? Lemma { get; set; }

    public List<InflectionGroup> ToDisplayGroups()
    {
        var groups = new List<InflectionGroup>();
        if (Plurals.Count > 0) groups.Add(new("复数", [.. Plurals]));
        if (PastTense.Count > 0) groups.Add(new("过去式", [.. PastTense]));
        if (PastParticiple.Count > 0) groups.Add(new("过去分词", [.. PastParticiple]));
        if (PresentParticiple.Count > 0) groups.Add(new("现在分词", [.. PresentParticiple]));
        if (ThirdPersonSingular.Count > 0) groups.Add(new("第三人称单数", [.. ThirdPersonSingular]));
        if (Comparative.Count > 0) groups.Add(new("比较级", [.. Comparative]));
        if (Superlative.Count > 0) groups.Add(new("最高级", [.. Superlative]));
        return groups;
    }
}

public sealed class LookupOutput
{
    public LookupStatus Status { get; set; } = LookupStatus.NoResult;
    public bool IsChineseToEnglish { get; set; }
    public string Headword { get; set; } = string.Empty;
    public List<ParsedSymbol> Symbols { get; } = [];
    public List<ParsedMeaning> Meanings { get; } = [];
    public ParsedInflections Inflections { get; } = new();
    public List<string> Tags { get; } = [];
    public List<string> Notes { get; } = [];
    public string? ErrorMessage { get; set; }
}
