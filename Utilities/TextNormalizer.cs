using System.Text;
using System.Text.RegularExpressions;

namespace AutodeskLocalizationPilot.Utilities;

/// <summary>
/// How text is compared for one language (languages.json "TextComparison").
/// The defaults reproduce the comparison used for German and Italian before CHS was added.
/// </summary>
public sealed record TextComparison
{
    /// <summary>"NFC" (default) or "NFKC". NFKC folds full-width forms: "ＡＢＣ１２３" → "ABC123", "（" → "(".</summary>
    public string NormalizationForm { get; init; } = "NFC";
    /// <summary>
    /// Drop whitespace next to CJK characters and punctuation: "自定义和  AutoLISP" equals "自定义和AutoLISP",
    /// "命令：LINE（直线）" equals "命令: LINE (直线)" (full-width punctuation carries its own spacing).
    /// </summary>
    public bool IgnoreSpacesAroundCjk { get; init; }
    /// <summary>Treat CJK and ASCII punctuation as equal: "。" = ".", "、" = ",", "「」" = quotes.</summary>
    public bool FoldCjkPunctuation { get; init; }
}

/// <summary>Normalizes text for comparison and detects which script a string is written in.</summary>
public sealed class TextNormalizer
{
    public static readonly TextNormalizer Default = new(new TextComparison());

    private readonly TextComparison options;
    public TextNormalizer(TextComparison? options) => this.options = options ?? new TextComparison();

    private static readonly Dictionary<char, string> CjkPunctuation = new()
    {
        ['。'] = ".", ['、'] = ",", ['，'] = ",", ['：'] = ":", ['；'] = ";", ['！'] = "!", ['？'] = "?",
        ['「'] = "\"", ['」'] = "\"", ['『'] = "\"", ['』'] = "\"", ['“'] = "\"", ['”'] = "\"", ['‘'] = "'", ['’'] = "'",
        ['（'] = "(", ['）'] = ")", ['【'] = "[", ['】'] = "]", ['《'] = "<", ['》'] = ">", ['〈'] = "<", ['〉'] = ">",
        ['—'] = "-", ['－'] = "-", ['～'] = "~", ['…'] = "...", ['・'] = "·", ['　'] = " ",
    };

    // CJK ideographs, kana, Hangul and CJK punctuation blocks.
    private const string Cjk = @"⺀-〿぀-ヿ㐀-䶿一-鿿가-힯豈-﫿＀-￯";
    private static readonly Regex SpaceBeforeCjk = new($@"\s+(?=[{Cjk}\p{{P}}])", RegexOptions.Compiled);
    private static readonly Regex SpaceAfterCjk = new($@"(?<=[{Cjk}\p{{P}}])\s+", RegexOptions.Compiled);

    /// <summary>Normalized form for exact comparison: case and spelling still matter.</summary>
    public string Normalize(string? text)
    {
        var s = (text ?? "").Normalize(options.NormalizationForm.Equals("NFKC", StringComparison.OrdinalIgnoreCase)
            ? NormalizationForm.FormKC : NormalizationForm.FormC);
        if (options.FoldCjkPunctuation)
        {
            var b = new StringBuilder(s.Length);
            foreach (var ch in s) b.Append(CjkPunctuation.TryGetValue(ch, out var r) ? r : ch.ToString());
            s = b.ToString();
        }
        s = string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (options.IgnoreSpacesAroundCjk)
            s = SpaceAfterCjk.Replace(SpaceBeforeCjk.Replace(s, ""), "");
        return s;
    }

    public bool ExactEqual(string? a, string? b) => Normalize(a) == Normalize(b);

    /// <summary>Loose comparison used for review statuses (case-insensitive), as before.</summary>
    public bool LooseEqual(string? a, string? b) => Normalize(a).ToUpperInvariant() == Normalize(b).ToUpperInvariant();

    /// <summary>
    /// True when <paramref name="text"/> contains at least one character of the script, e.g. "Han".
    /// Empty <paramref name="script"/> means "no script requirement" and always returns true.
    /// </summary>
    public static bool ContainsScript(string? text, string? script)
    {
        if (string.IsNullOrWhiteSpace(script)) return true;
        var pattern = script.ToLowerInvariant() switch
        {
            "han" => @"[㐀-䶿一-鿿豈-﫿]",
            "hiragana" or "katakana" or "kana" => @"[぀-ヿ]",
            "hangul" => @"[가-힯ᄀ-ᇿ]",
            "cyrillic" => @"[Ѐ-ӿ]",
            "latin" => @"[A-Za-zÀ-ɏ]",
            _ => throw new InvalidOperationException($"Unknown ExpectedScript '{script}' (use Han, Kana, Hangul, Cyrillic or Latin)"),
        };
        return Regex.IsMatch(text ?? "", pattern);
    }

    /// <summary>Has letters of a Latin alphabet and none of the expected script: likely left in English.</summary>
    public static bool LooksUntranslated(string? text, string? script) =>
        !string.IsNullOrWhiteSpace(script) && Regex.IsMatch(text ?? "", @"\p{L}{2,}") && !ContainsScript(text, script);
}
