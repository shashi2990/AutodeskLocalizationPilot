
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace AutodeskLocalizationPilot.Utilities;

public sealed class TranslationService
{
    private readonly string from;
    private readonly string to;

    /// <param name="to">Azure Translator language code of the target, e.g. "de" or "it".</param>
    public TranslationService(string to = "de", string from = "en")
    {
        this.to = to;
        this.from = from;
    }

    private static readonly HttpClient Client = new();

    private readonly string? apiKey =
        Environment.GetEnvironmentVariable(
            "AZURE_TRANSLATOR_KEY");

    private readonly string? region =
        Environment.GetEnvironmentVariable(
            "AZURE_TRANSLATOR_REGION");

    /// <summary>Batches that failed without stopping the whole translation run.</summary>
    public List<string> Errors { get; } = new();

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(apiKey) &&
        !string.IsNullOrWhiteSpace(region);

    public async Task<Dictionary<string, string>>
        TranslateAllAsync(IEnumerable<string> strings)
    {
        var results = new Dictionary<string, string>();

        if (!IsConfigured)
            throw new InvalidOperationException(
                "Azure Translator is not configured. " +
                "Set AZURE_TRANSLATOR_KEY and " +
                "AZURE_TRANSLATOR_REGION.");

        var uniqueStrings = strings
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // Batch requests to avoid sending all page text at once, and stay under
        // Azure's per-request limits (1,000 elements / 50,000 characters).
        foreach (var batch in Batches(uniqueStrings))
        {
            var requestBody = batch
                .Select(text => new { Text = text })
                .ToArray();

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://api.cognitive.microsofttranslator.com/" +
                $"translate?api-version=3.0&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}");

            request.Headers.Add(
                "Ocp-Apim-Subscription-Key", apiKey);

            request.Headers.Add(
                "Ocp-Apim-Subscription-Region", region);

            request.Content =
                JsonContent.Create(requestBody);

            HttpResponseMessage response;
            try
            {
                response = await Client.SendAsync(request);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Network trouble is likely to hit every later batch: keep what we have.
                Errors.Add($"Translation stopped after {results.Count} strings: {ex.Message}");
                break;
            }
            using var _ = response;

            if (!response.IsSuccessStatusCode)
            {
                // Auth and quota problems affect every batch: stop, but keep earlier batches.
                if ((int)response.StatusCode is 401 or 403 or 429)
                {
                    Errors.Add($"Translation stopped after {results.Count} strings: HTTP {(int)response.StatusCode}");
                    break;
                }
                // Anything else (e.g. 400 for an oversized batch) only loses this batch.
                Errors.Add($"Batch of {batch.Length} strings failed: HTTP {(int)response.StatusCode} " +
                    await response.Content.ReadAsStringAsync());
                continue;
            }

            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync());

            var translatedItems =
                document.RootElement.EnumerateArray().ToList();

            if (translatedItems.Count != batch.Length)
                throw new InvalidOperationException(
                    "Translator response count does not " +
                    "match the requested string count.");

            for (int i = 0; i < batch.Length; i++)
            {
                var translations = translatedItems[i]
                    .GetProperty("translations")
                    .EnumerateArray();

                var german = translations
                    .First()
                    .GetProperty("text")
                    .GetString() ?? "";

                results[batch[i]] = german;
            }
        }

        return results;
    }

    internal const int MaxItemsPerRequest = 50;
    internal const int MaxCharactersPerRequest = 40_000;

    internal static IEnumerable<string[]> Batches(IReadOnlyList<string> strings)
    {
        var batch = new List<string>();
        int characters = 0;
        foreach (var text in strings)
        {
            if (batch.Count > 0 &&
                (batch.Count >= MaxItemsPerRequest || characters + text.Length > MaxCharactersPerRequest))
            {
                yield return batch.ToArray();
                batch.Clear();
                characters = 0;
            }
            // A single string longer than the limit still goes alone, so if Azure rejects
            // it only that string loses its reference.
            batch.Add(text);
            characters += text.Length;
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }
}
