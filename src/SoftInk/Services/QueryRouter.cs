namespace SoftInk.Services;

public enum QueryIntent
{
    Empty,
    DictionaryFirst,
    SentenceDirect
}

/// <summary>
/// Intelligently classifies selected or typed text into fast local dictionary lookup
/// versus offline neural sentence translation.
/// </summary>
public static class QueryRouter
{
    private static readonly char[] SentencePunctChars = [',', ';', '?', '!', '，', '。', '！', '？', '；', '：'];

    public static QueryIntent Classify(string? rawInput, bool enablePdfClean)
    {
        var sentence = TextCleaner.CleanForSentence(rawInput, enablePdfClean);
        if (string.IsNullOrWhiteSpace(sentence)) return QueryIntent.Empty;

        // Multi-paragraph text is always sentence translation
        if (sentence.Contains('\n')) return QueryIntent.SentenceDirect;

        if (TextCleaner.IsPredominantlyChinese(sentence))
        {
            var zhCount = TextCleaner.CountChineseChars(sentence);
            if (zhCount <= 6 && sentence.IndexOfAny(SentencePunctChars) < 0 && sentence.Length <= 10)
            {
                return QueryIntent.DictionaryFirst;
            }
            return QueryIntent.SentenceDirect;
        }

        // English / mixed Latin input
        var trimmed = TextCleaner.TrimOuterPunctuation(sentence);
        if (string.IsNullOrWhiteSpace(trimmed)) return QueryIntent.Empty;

        // If internal sentence punctuation exists (like ", " or ". "), treat as sentence
        if (trimmed.IndexOfAny(SentencePunctChars) >= 0 || trimmed.Contains(". ", StringComparison.Ordinal))
        {
            return QueryIntent.SentenceDirect;
        }

        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Up to 3 words (e.g. "evapotranspiration", "vapor pressure deficit", "radiative forcing") -> check dictionary first!
        if (words.Length <= 3 && trimmed.Length <= 48)
        {
            return QueryIntent.DictionaryFirst;
        }

        return QueryIntent.SentenceDirect;
    }
}
