using System.Net;
using System.Net.Http;
using System.Text;
using AutodeskLocalizationPilot.Utilities;
using NUnit.Framework;

namespace AutodeskLocalizationPilot.Tests;

[TestFixture]
public sealed class AuthenticationUnitTests
{
    private const string FakeKey = "unit-test-placeholder-key";
    private sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request, Calls));
        }
    }

    private static HttpResponseMessage Reply(int code, string body = "") => new((HttpStatusCode)code)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private const string SuccessBody = """[{"translations":[{"text":"Hilfe","to":"de"}]}]""";

    [TestCase(null, "region")]
    [TestCase(" ", "region")]
    [TestCase(FakeKey, null)]
    public async Task MissingCredentialsNeverSendRequest(string? key, string? region)
    {
        var stub = new StubHandler((_, _) => throw new AssertionException("Unexpected request"));
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, key, region);
        Assert.That(service.IsConfigured, Is.False);
        Assert.That(await service.PreflightAsync(), Is.False);
        Assert.That(stub.Calls, Is.Zero);
    }

    [Test]
    public async Task KeyOnlyInHeadersAndPreflightWorks()
    {
        var stub = new StubHandler((request, _) =>
        {
            Assert.That(request.RequestUri!.Host, Is.EqualTo("api.cognitive.microsofttranslator.com"));
            Assert.That(request.RequestUri.Scheme, Is.EqualTo("https"));
            Assert.That(request.RequestUri.Query, Does.Not.Contain(FakeKey));
            Assert.That(request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single(), Is.EqualTo(FakeKey));
            Assert.That(request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single(), Is.EqualTo("region"));
            Assert.That(request.Headers.Authorization, Is.Null);
            return Reply(200, SuccessBody);
        });
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region");
        Assert.That(await service.PreflightAsync(), Is.True);
        Assert.That(stub.Calls, Is.EqualTo(1));
    }

    [TestCase(401)]
    [TestCase(403)]
    [TestCase(302)]
    public async Task PermanentFailureStopsAndDoesNotLogResponseBody(int code)
    {
        var stub = new StubHandler((_, _) => Reply(code, FakeKey));
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region");
        var result = await service.TranslateAllAsync(Enumerable.Range(0, 60).Select(i => i.ToString()));
        Assert.That(result, Is.Empty);
        Assert.That(stub.Calls, Is.EqualTo(1));
        Assert.That(string.Join(" ", service.Errors), Does.Not.Contain(FakeKey));
        Assert.That(service.Errors.Single(), Does.Contain(code.ToString()));
    }

    [TestCase(429)]
    [TestCase(503)]
    public async Task TransientFailureRetriesAndRecovers(int code)
    {
        var stub = new StubHandler((_, call) => call == 1 ? Reply(code) : Reply(200, SuccessBody));
        using var client = new HttpClient(stub);
        var waits = new List<TimeSpan>();
        var service = new TranslationService(client, FakeKey, "region", delay: (duration, _) =>
        { waits.Add(duration); return Task.CompletedTask; });
        var result = await service.TranslateAllAsync(new[] { "Help" });
        Assert.That(result["Help"], Is.EqualTo("Hilfe"));
        Assert.That(stub.Calls, Is.EqualTo(2));
        Assert.That(waits, Has.Count.EqualTo(1));
        Assert.That(service.Errors, Is.Empty);
    }

    [Test]
    public async Task LongRetryAfterDoesNotRetryPrematurely()
    {
        var stub = new StubHandler((_, _) =>
        {
            var response = Reply(429);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return response;
        });
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region", delay: (_, _) => throw new AssertionException("Unexpected retry"));
        Assert.That(await service.TranslateAllAsync(new[] { "Help" }), Is.Empty);
        Assert.That(stub.Calls, Is.EqualTo(1));
    }

    [TestCase(true, true, false, 5, 5, 0, "COMPLETE")]
    [TestCase(true, false, false, 5, 0, 0, "FAILED")]
    [TestCase(true, true, false, 5, 4, 0, "FAILED")]
    [TestCase(true, true, false, 5, 5, 1, "FAILED")]
    [TestCase(true, true, true, 5, 5, 0, "FAILED")]
    [TestCase(true, true, false, 0, 0, 0, "FAILED")]
    [TestCase(false, false, false, 5, 0, 0, "REVIEW")]
    [TestCase(false, true, false, 5, 4, 0, "REVIEW")]
    public void CoveragePolicy(bool required, bool configured, bool requestFailed,
        int requested, int translated, int errors, string expected)
    {
        Assert.That(TranslationService.CoverageStatus(required, configured, requestFailed,
            requested, translated, errors), Is.EqualTo(expected));
    }

    [TestCase("not-json")]
    [TestCase("[]")]
    [TestCase("[{\"translations\":[{\"text\":\"Help\",\"to\":\"en\"}]}]")]
    [TestCase("[{\"translations\":[{\"text\":\"\",\"to\":\"de\"}]}]")]
    public async Task InvalidSuccessfulResponseFailsPreflightSafely(string body)
    {
        var stub = new StubHandler((_, _) => Reply(200, body));
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region");
        Assert.That(await service.PreflightAsync(), Is.False);
        Assert.That(service.Errors.Single(), Is.EqualTo("Batch of 1 strings failed: invalid translation response."));
    }

    [Test]
    public async Task MalformedSecondBatchPreservesFirstBatch()
    {
        var good = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 50)
            .Select(i => new { translations = new[] { new { text = "Hilfe " + i, to = "de" } } }));
        var stub = new StubHandler((_, call) => call == 1 ? Reply(200, good) : Reply(200, FakeKey));
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region");
        var result = await service.TranslateAllAsync(Enumerable.Range(0, 51).Select(i => "source " + i));
        Assert.That(result, Has.Count.EqualTo(50));
        Assert.That(service.Errors.Single(), Does.Not.Contain(FakeKey));
    }

    [Test]
    public async Task RetryExhaustionIsBounded()
    {
        var stub = new StubHandler((_, _) => Reply(503));
        using var client = new HttpClient(stub);
        var service = new TranslationService(client, FakeKey, "region", delay: (_, _) => Task.CompletedTask);
        Assert.That(await service.PreflightAsync(), Is.False);
        Assert.That(stub.Calls, Is.EqualTo(3));
        Assert.That(service.Errors.Single(), Does.Contain("503"));
    }

    [TestCase(401, "ACCESS_RESTRICTED_REVIEW")]
    [TestCase(403, "ACCESS_RESTRICTED_REVIEW")]
    [TestCase(429, "RATE_LIMIT_REVIEW")]
    public void RestrictedHyperlinkRemainsExplicitReview(int code, string category)
    {
        const string en = "https://help.autodesk.com/view/ACD/2027/ENU/";
        const string de = "https://help.autodesk.com/view/ACD/2027/DEU/";
        var checks = new Dictionary<string, HyperlinkCheck>
        {
            [en] = new(en, "PASS", 200, en, ""),
            [de] = new(de, "SKIP", code, de, "")
        };
        var result = HyperlinkAudit.Compare(
            new() { new("Help", "", "p", en, en, en, "ENU", 0) },
            new() { new("Hilfe", "", "p", de, de, de, "DEU", 0) }, checks, "DEU").Single();
        Assert.That(result.Status, Is.EqualTo("SKIP"));
        Assert.That(result.Category, Is.EqualTo(category));
    }
}

[TestFixture, Category("Live"), Category("AzurePreflight")]
public sealed class AzureAuthenticationPreflightTests
{
    [Test]
    public async Task AzureCredentialsAreAccepted()
    {
        if (!TranslationService.IsRequired) Assert.Ignore("Set REQUIRE_AZURE_TRANSLATION=true to run the live preflight.");
        var service = new TranslationService();
        Assert.That(await service.PreflightAsync(), Is.True,
            "Azure Translator preflight failed. Check the configured key, region, network and quota. " +
            string.Join("; ", service.Errors));
    }
}
