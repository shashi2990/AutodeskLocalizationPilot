using System.Text;
using System.Text.Json;

namespace AutodeskLocalizationPilot.Utilities;

public sealed record TranslationResult(
    string English, string ExpectedTranslation, string ActualTranslation,
    string Status, string EnglishPath, string TargetPath)
{
    public string MatchMethod { get; init; } = "";
    public string Diagnostic { get; init; } = "";
}

public static class TranslationAudit
{
    private sealed record Item(string Text, string Path, int Index, string Key, string Kind, string Href)
    {
        public string NormalizedHref { get; } = NormalizeHref(Href);
    }

    /// <summary>
    /// Pairs every source string with its target-language element and classifies it.
    /// <paramref name="translations"/> is the machine-translation reference (review only).
    /// <paramref name="approved"/> holds approved translations (TestData/&lt;culture&gt;.json): for those strings the
    /// target text must match exactly, otherwise the result is <c>INCORRECT_TRANSLATION</c> or <c>MISSING_TRANSLATION</c>.
    /// </summary>
    public static List<TranslationResult> Compare(JsonElement english, JsonElement german,
        Dictionary<string, string> translations, IReadOnlyDictionary<string, string>? approved = null)
    {
        var en = Extract(english);
        var de = Extract(german);
        if (de.Count == 0)
            throw new InvalidOperationException("No target-language strings extracted; inspect the target page JSON and page readiness.");
        var used = new HashSet<int>();
        var output = new List<TranslationResult>();
        foreach (var source in en)
        {
            var hasReference = translations.TryGetValue(source.Text, out var reference)
                && !string.IsNullOrWhiteSpace(reference);
            var expected = hasReference ? reference! : "";
            Item? match = null;
            string method = "", diagnostic = "";
            var available = de.Where(x => !used.Contains(x.Index)).ToList();
            string? approvedText = null;
            bool isApproved = approved != null && approved.TryGetValue(source.Text, out approvedText) && !string.IsNullOrWhiteSpace(approvedText);
            // An approved string is looked up by its approved text first, so a shifted DOM position
            // (e.g. an extra element earlier on the target page) cannot pair it with the wrong element.
            if (isApproved && source.Kind != "navigation")
            {
                match = available.FirstOrDefault(x => x.Kind == source.Kind && ExactEqual(x.Text, approvedText!));
                if (match != null) method = "APPROVED_TEXT";
            }
            // Navigation IDs survive translation and are more reliable than nth-of-type paths.
            if (match == null && source.Kind == "navigation" && !string.IsNullOrWhiteSpace(source.Key))
            {
                var candidates = available.Where(x => x.Kind == "navigation" && x.Key == source.Key).ToList();
                if (candidates.Count == 1) { match = candidates[0]; method = "NAVIGATION_ID"; }
                else diagnostic = candidates.Count > 1
                    ? "Duplicate navigation ID in target snapshot; ambiguous match"
                    : "Navigation ID not found in target snapshot; check target DOM and capture timing";
            }
            if (match == null && source.Kind != "navigation" && !string.IsNullOrWhiteSpace(source.Href))
            {
                var href = source.NormalizedHref;
                var candidates = available.Where(x => x.Kind == source.Kind &&
                    x.NormalizedHref.Length > 0 && x.NormalizedHref == href).ToList();
                if (candidates.Count == 1) { match = candidates[0]; method = "NORMALIZED_HREF"; }
            }
            if (match == null && source.Kind != "navigation" && !string.IsNullOrWhiteSpace(source.Path))
            {
                match = available.FirstOrDefault(x => x.Kind == source.Kind && x.Path == source.Path);
                if (match != null) method = "DOM_PATH";
            }
            if (match == null && source.Kind != "navigation" && hasReference)
            {
                match = available.FirstOrDefault(x => x.Kind == source.Kind && Equal(x.Text, expected));
                if (match != null) method = "REFERENCE_TEXT";
            }
            if (match == null && source.Kind != "navigation")
            {
                match = available.FirstOrDefault(x => x.Kind == source.Kind && Equal(x.Text, source.Text));
                if (match != null) method = "SAME_TEXT";
            }
            if (match != null) used.Add(match.Index);
            string status;
            if (isApproved) expected = approvedText!;
            if (isApproved && (match == null || string.IsNullOrWhiteSpace(match.Text)))
            {
                status = "APPROVED_NOT_FOUND_REVIEW";
                diagnostic = $"Approved translation '{approvedText}' expected, but no target element was matched; check the page";
            }
            else if (isApproved)
            {
                // Approved translations are an oracle: a mismatch is a defect, not a review item.
                if (ExactEqual(match!.Text, approvedText!)) status = "APPROVED_MATCH";
                else if (ExactEqual(match.Text, source.Text) && !ExactEqual(approvedText!, source.Text))
                { status = "MISSING_TRANSLATION"; diagnostic = $"Still in the source language; approved translation is '{approvedText}'"; }
                else
                { status = "INCORRECT_TRANSLATION"; diagnostic = $"Expected approved translation '{approvedText}'"; }
                method = string.IsNullOrEmpty(method) ? "APPROVED" : method;
            }
            else if (match == null)
            {
                status = "EXTRACTION_MISSING_REVIEW";
                diagnostic = string.IsNullOrEmpty(diagnostic)
                    ? "No reliable matching target element found; verify capture and page structure"
                    : diagnostic;
            }
            else if (string.IsNullOrWhiteSpace(match.Text))
                status = "TEXT_EMPTY_REVIEW";
            else if (hasReference && Equal(match.Text, expected))
                status = "PASS_EXACT";
            else if (hasReference && Equal(match.Text, source.Text))
                status = "UNTRANSLATED_REVIEW";
            else if (hasReference)
                status = "DIFFERENT_WORDING_REVIEW";
            else if (Equal(match.Text, source.Text))
                status = "SAME_TEXT_REVIEW";
            else
                status = "NO_REFERENCE_REVIEW";
            output.Add(new TranslationResult(source.Text, expected, match?.Text ?? "",
                status, source.Path, match?.Path ?? "")
            { MatchMethod = method, Diagnostic = diagnostic });
        }
        foreach (var target in de.Where(x => !used.Contains(x.Index)))
            output.Add(new TranslationResult("", "", target.Text, "UNMATCHED_TARGET_REVIEW", "", target.Path)
            { Diagnostic = "Target string not associated with a source element" });
        return output;
    }

    private static List<Item> Extract(JsonElement root)
    {
        if (!root.TryGetProperty("strings", out var strings) || strings.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Expected a 'strings' JSON array in page audit.");
        var items = new List<Item>();
        foreach (var element in strings.EnumerateArray())
        {
            var value = Get(element, "text").Trim();
            if (string.IsNullOrWhiteSpace(value) ||
                value.All(c => char.IsPunctuation(c) || char.IsSymbol(c) || char.IsWhiteSpace(c))) continue;
            var kind = Get(element, "kind");
            if (kind.Length == 0) kind = "content"; // Compatible with older snapshots.
            var key = Get(element, "key");
            if (key.Length == 0 && Get(element, "navigationId") is { Length: > 0 } id)
                key = "nav:" + id;
            items.Add(new Item(value, Get(element, "path"), items.Count, key, kind, Get(element, "href")));
        }
        return items;
    }

    private static string Get(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static bool Equal(string a, string b) => Normalize(a) == Normalize(b);
    // Approved translations: whitespace is normalized, letter case and spelling must match.
    private static bool ExactEqual(string a, string b) =>
        string.Join(" ", a.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) ==
        string.Join(" ", b.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string Normalize(string text) => string.Join(" ",
        text.Normalize(NormalizationForm.FormC).Trim()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>Locale codes used by the Autodesk help site (its language menu). Only these are treated as locales in URLs.</summary>
    internal const string HelpLocaleCodes = "ENU|CHS|CHT|CSY|DEU|ESP|FRA|HUN|ITA|JPN|KOR|PLK|PTB|RUS";

    // Help URLs look like /view/ACD/2027/ENU/?guid=GUID-...: the locale sits after the
    // product and year, and the topic identity lives in the guid query parameter.
    internal static string NormalizeHref(string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return "";
        string path, query;
        // Require http(s): on Unix, "/view/..." would otherwise parse as a file:// URI.
        if (Uri.TryCreate(href, UriKind.Absolute, out var absolute) &&
            absolute.Scheme is "http" or "https")
        {
            path = absolute.AbsolutePath;
            query = absolute.Query;
        }
        else
        {
            var noFragment = href.Split('#')[0];
            var q = noFragment.IndexOf('?');
            path = q < 0 ? noFragment : noFragment[..q];
            query = q < 0 ? "" : noFragment[q..];
        }
        path = path.Replace('\\', '/');
        path = System.Text.RegularExpressions.Regex.Replace(path,
            @"(?i)(/cloudhelp/\d{4}/|/view/[^/]+/(?:\d{4}/)?)(" + HelpLocaleCodes + @")(?=/|$)", "$1{locale}");
        var guid = System.Text.RegularExpressions.Regex.Match(query, @"(?i)[?&]guid=([^&]+)");
        var key = path.TrimEnd('/');
        if (guid.Success) key += "?guid=" + Uri.UnescapeDataString(guid.Groups[1].Value);
        return key.ToUpperInvariant();
    }

    /// <summary>Statuses that fail CI: only approved-translation mismatches (machine translation never fails).</summary>
    public static bool IsFailure(TranslationResult result) => result.Status is "MISSING_TRANSLATION" or "INCORRECT_TRANSLATION";

    /// <summary>Loads approved translations: a flat JSON object of source string → target string ("_comment" keys ignored).</summary>
    public static Dictionary<string, string> LoadApproved(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return new();
        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path),
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip }) ?? new();
        return raw.Where(kv => !kv.Key.StartsWith('_')).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    public static void WriteCsv(string path, IEnumerable<TranslationResult> results)
    {
        static string Q(string? value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("English,ExpectedTranslation,ActualTranslation,Status,EnglishPath,TargetPath,MatchMethod,Diagnostic");
        foreach (var r in results)
            writer.WriteLine(string.Join(",", Q(r.English), Q(r.ExpectedTranslation),
                Q(r.ActualTranslation), Q(r.Status), Q(r.EnglishPath), Q(r.TargetPath),
                Q(r.MatchMethod), Q(r.Diagnostic)));
    }
}
