using System.Text;
using System.Text.RegularExpressions;

namespace SoftInk.Services;

/// <summary>
/// Cleans text copied from scientific PDFs, browsers, and editors for both
/// word dictionary lookup and sentence-level translation.
/// </summary>
public static partial class TextCleaner
{
    [GeneratedRegex(@"([A-Za-z])-\s*[\r\n]+\s*([A-Za-z])", RegexOptions.Compiled)]
    private static partial Regex PdfHyphenBreakRegex();

    [GeneratedRegex(@"[ \t]*\r?\n[ \t]*\r?\n[ \t]*", RegexOptions.Compiled)]
    private static partial Regex ParagraphBreakRegex();

    [GeneratedRegex(@"[\r\n]+", RegexOptions.Compiled)]
    private static partial Regex LineBreaksRegex();

    [GeneratedRegex(@"[ \t]{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpacesRegex();

    [GeneratedRegex(@"[\u4e00-\u9fff]+", RegexOptions.Compiled)]
    private static partial Regex CjkRunRegex();

    private const string OuterPunctuation = " \t\r\n.,;:!?\"'()[]{}<>«»“”‘’。，、；：！？（）【】《》—–…·";

    /// <summary>
    /// Cleans raw text for single-word / short-phrase dictionary lookup.
    /// </summary>
    public static string CleanForWord(string? raw, bool enablePdfCleaning)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = NormalizeUnicodeArtifacts(raw);

        if (enablePdfCleaning)
        {
            text = PdfHyphenBreakRegex().Replace(text, "$1$2");
            text = LineBreaksRegex().Replace(text, " ");
        }
        else
        {
            text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }

        text = MultiSpacesRegex().Replace(text, " ").Trim();
        return TrimOuterPunctuation(text);
    }

    /// <summary>
    /// Cleans raw text for sentence/paragraph translation while preserving punctuation and paragraph breaks.
    /// </summary>
    public static string CleanForSentence(string? raw, bool enablePdfCleaning)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = NormalizeUnicodeArtifacts(raw).Trim();
        if (!enablePdfCleaning)
        {
            return text;
        }

        // 1. Rejoin hyphen-broken words across PDF line wraps
        text = PdfHyphenBreakRegex().Replace(text, "$1$2");

        // 2. Preserve real paragraph breaks with a temporary marker, unwrap single PDF line breaks
        const string paraMarker = "\uE000";
        text = ParagraphBreakRegex().Replace(text, paraMarker);
        text = LineBreaksRegex().Replace(text, " ");
        text = MultiSpacesRegex().Replace(text, " ");
        text = text.Replace(paraMarker, "\n\n").Trim();

        return text;
    }

    public static string NormalizeUnicodeArtifacts(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\uFB00': sb.Append("ff"); break;
                case '\uFB01': sb.Append("fi"); break;
                case '\uFB02': sb.Append("fl"); break;
                case '\uFB03': sb.Append("ffi"); break;
                case '\uFB04': sb.Append("ffl"); break;
                case '\uFB05':
                case '\uFB06': sb.Append("st"); break;
                case '\u00A0':
                case '\u2002':
                case '\u2003':
                case '\u2009':
                    sb.Append(' ');
                    break;
                case '\u00AD':
                case '\u200B':
                case '\uFEFF':
                    break;
                case '\u2018':
                case '\u2019':
                    sb.Append('\'');
                    break;
                case '\u2010':
                case '\u2011':
                case '\u2012':
                case '\u2212':
                    sb.Append('-');
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }

    public static string TrimOuterPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var start = 0;
        var end = text.Length - 1;
        while (start <= end && OuterPunctuation.Contains(text[start])) start++;
        while (end >= start && OuterPunctuation.Contains(text[end])) end--;
        return start > end ? string.Empty : text.Substring(start, end - start + 1);
    }

    public static bool ContainsChinese(string text)
    {
        foreach (var ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF') return true;
        }
        return false;
    }

    public static int CountChineseChars(string text)
    {
        var count = 0;
        foreach (var ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF') count++;
        }
        return count;
    }

    public static bool IsPredominantlyChinese(string text)
    {
        var zh = 0;
        var latin = 0;
        foreach (var ch in text)
        {
            if (ch >= '\u4E00' && ch <= '\u9FFF') zh++;
            else if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')) latin++;
        }
        return zh > 0 && zh * 2 >= latin;
    }

    public static string NormalizeSw(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (ch is >= 'A' and <= 'Z') sb.Append((char)(ch + 32));
        }
        return sb.ToString();
    }

    public static string BuildCjkFtsQuery(string query)
    {
        var phrases = new List<string>();
        foreach (Match m in CjkRunRegex().Matches(query))
        {
            var seg = m.Value;
            if (seg.Length == 1)
            {
                phrases.Add($"\"{seg}\"");
            }
            else
            {
                var grams = new List<string>(seg.Length - 1);
                for (var i = 0; i < seg.Length - 1; i++)
                {
                    grams.Add(seg.Substring(i, 2));
                }
                phrases.Add("\"" + string.Join(' ', grams) + "\"");
            }
        }
        return string.Join(" AND ", phrases);
    }
}
