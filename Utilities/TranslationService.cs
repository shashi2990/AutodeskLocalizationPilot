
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
        : this(SharedClient, Environment.GetEnvironmentVariable("AZURE_TRANSLATOR_KEY"),
            Environment.GetEnvironmentVariable("AZURE_TRANSLATOR_REGION"), to, from)
    {
    }

    // A subscription key must never follow a redirect to another host.
    private static readonly HttpClient SharedClient = new(
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30) };

    private readonly HttpClient client;
    private readonly string? apiKey;
    private readonly string? region;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    internal TranslationService(HttpClient client, string? apiKey, string? region,
        string to = "de", string from = "en",
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.client = client;
        this.apiKey = apiKey;
        this.region = region;
        this.to = to;
        this.from = from;
        this.delay = delay ?? ((duration, cancellation) => Task.Delay(duration, cancellation));
    }

    public static bool IsRequired => string.Equals(
        Environment.GetEnvironmentVariable("REQUIRE_AZURE_TRANSLATION"),
        "true", StringComparison.OrdinalIgnoreCase);

    public async Task<bool> PreflightAsync(CancellationToken cancellationToken = default)
    {
        Errors.Clear();
        if (!IsConfigured)
        {
            Errors.Add("Azure Translator configuration is missing.");
            return false;
        }
        var result = await TranslateAllAsync(new[] { "Help" }, cancellationToken);
        return Errors.Count == 0 && result.TryGetValue("Help", out var value)
            && !string.IsNullOrWhiteSpace(value);
    }

    /// <summary>Batches that failed without stopping the whole translation run.</summary>
    public List<string> Errors { get; } = new();

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(apiKey) &&
        !string.IsNullOrWhiteSpace(region);

    public async Task<Dictionary<string, string>>
        TranslateAllAsync(IEnumerable<string> strings, CancellationToken cancellationToken = default)
    {
        Errors.Clear();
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

            HttpResponseMessage? response = await SendBatchAsync(requestBody, cancellationToken);
            if (response is null)
            {
                Errors.Add($"Translation stopped after {results.Count} strings: network failure or timeout.");
                break;
            }
            using var _ = response;

            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                // Never put an untrusted response body or raw exception in Allure.
                Errors.Add($"Batch of {batch.Length} strings failed: HTTP {code}.");
                if (code is 401 or 403 or 429 || code is >= 300 and < 400) break;
                continue;
            }

            // Parse atomically: a malformed response cannot discard earlier successful batches
            // or leave partially accepted results from this batch.
            try
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken));
                var items = document.RootElement.EnumerateArray().ToArray();
                if (items.Length != batch.Length)
                    throw new InvalidOperationException("Unexpected translation count.");

                var values = new string[batch.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    var translation = items[i].GetProperty("translations").EnumerateArray()
                        .First(x => string.Equals(x.GetProperty("to").GetString(), to,
                            StringComparison.OrdinalIgnoreCase));
                    values[i] = translation.GetProperty("text").GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(values[i]))
                        throw new InvalidOperationException("Empty translation.");
                }

                for (int i = 0; i < batch.Length; i++)
                    results[batch[i]] = values[i];
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
            {
                Errors.Add($"Batch of {batch.Length} strings failed: invalid translation response.");
            }
        }

        return results;
    }

    private async Task<HttpResponseMessage?> SendBatchAsync(object body, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "https://api.cognitive.microsofttranslator.com/" +
                $"translate?api-version=3.0&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}");
            request.Headers.Add("Ocp-Apim-Subscription-Key", apiKey);
            request.Headers.Add("Ocp-Apim-Subscription-Region", region);
            request.Content = JsonContent.Create(body);
            TimeSpan wait = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
            try
            {
                var response = await client.SendAsync(request, cancellationToken);
                int code = (int)response.StatusCode;
                if (attempt == maxAttempts || code is not (429 or 500 or 502 or 503 or 504))
                    return response;
                var retryAfter = response.Headers.RetryAfter;
                var requested = retryAfter?.Delta ??
                    (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.Zero);
                if (requested > TimeSpan.FromSeconds(30)) return response; // avoid retrying before the server's window
                if (requested > wait) wait = requested;
                response.Dispose();
            }
            catch (HttpRequestException)
            {
                if (attempt == maxAttempts) return null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt == maxAttempts) return null;
            }
            await delay(wait, cancellationToken);
        }
        return null;
    }

    internal static string CoverageStatus(bool required, bool configured, bool requestFailed,
        int requested, int translated, int errors) =>
        configured && !requestFailed && requested > 0 && translated == requested && errors == 0
            ? "COMPLETE" : required ? "FAILED" : "REVIEW";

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
