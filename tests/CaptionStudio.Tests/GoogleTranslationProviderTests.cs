using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="GoogleTranslationProvider"/> and
/// <see cref="GoogleProviderOptions"/>. Every test uses a fake
/// <see cref="HttpMessageHandler"/>; none of them touch the network or the
/// real system.
/// </summary>
public class GoogleTranslationProviderTests
{
    private const string Endpoint = "https://translation.googleapis.com/language/translate/v2";
    private const string UnreadableReplyError = "The service returned an unreadable reply.";
    private const string CannotConnectError = "Could not connect to the translation service.";
    private const string TimedOutError = "The translation service timed out.";
    private const string MissingKeyError = "Enter a Google API key.";
    private const string UnsupportedLanguageError = "This language is not supported.";
    private const string RefusedError = "Google refused the request. Check the API key, that Cloud Translation is turned on, and your quota.";
    private const string TooManyRequestsError = "Too many requests. Please try again later.";

    // --------------------------------------------------------------- request

    [Fact]
    public async Task TranslateAsync_EnglishToSpanish_SendsExactRequest()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("Gracias")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request("Thank you"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Gracias", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Endpoint, request.RequestUri!.ToString());

        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("""{"q":"Thank you","source":"en","target":"es","format":"text"}""", body);
    }

    [Fact]
    public async Task TranslateAsync_SpanishToEnglish_SendsExactRequest()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("Thank you")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request("Gracias", "Spanish", "English"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Thank you", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Endpoint, request.RequestUri!.ToString());

        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("""{"q":"Gracias","source":"es","target":"en","format":"text"}""", body);
    }

    [Fact]
    public async Task TranslateAsync_WithApiKey_SendsKeyHeaderOnly()
    {
        const string apiKey = "secret-key";
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("hola")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: apiKey));

        await provider.TranslateAsync(Request());

        var request = Assert.Single(handler.Requests);
        Assert.True(request.Headers.TryGetValues("x-goog-api-key", out var values));
        Assert.Equal(new[] { apiKey }, values);

        // The key is not in the address and not on the default headers.
        Assert.DoesNotContain(apiKey, request.RequestUri!.ToString());
        Assert.False(http.DefaultRequestHeaders.Contains("x-goog-api-key"));

        // No other header carries the key either.
        foreach (var header in request.Headers)
        {
            if (string.Equals(header.Key, "x-goog-api-key", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var value in header.Value)
            {
                Assert.DoesNotContain(apiKey, value);
            }
        }
    }

    [Fact]
    public async Task TranslateAsync_QuotesAccentsAndAmpersand_ArriveUnchanged()
    {
        const string caption = "Tom & \"Jerry\" café";
        var handler = new FakeHandler(Replying(
            HttpStatusCode.OK,
            """{"data":{"translations":[{"translatedText":"Tom & \"Jerry\" café"}]}}"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request(caption));

        Assert.True(result.IsSuccess);
        Assert.Equal(caption, result.Text);

        // The body keeps the characters literal: only the JSON-required
        // backslash escapes appear, never \u0026 or \u00e9.
        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("""{"q":"Tom & \"Jerry\" café","source":"en","target":"es","format":"text"}""", body);
        Assert.DoesNotContain("\\u00", body);
    }

    [Fact]
    public async Task TranslateAsync_Context_IsNeverSent()
    {
        var context = new[]
        {
            new TranslationContextItem("Hello", "Hola"),
            new TranslationContextItem("Goodbye", "Hasta luego"),
        };
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("hola")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        await provider.TranslateAsync(new TranslationRequest("Thank you", "English", "Spanish", context));

        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("""{"q":"Thank you","source":"en","target":"es","format":"text"}""", body);
        Assert.DoesNotContain("Hello", body);
        Assert.DoesNotContain("Hola", body);
        Assert.DoesNotContain("Goodbye", body);
        Assert.DoesNotContain("Hasta", body);
    }

    [Theory]
    [InlineData("English", "en")]
    [InlineData("english", "en")]
    [InlineData("eNgLiSh", "en")]
    [InlineData("Spanish", "es")]
    [InlineData("SPANISH", "es")]
    [InlineData("sPaNiSh", "es")]
    public async Task TranslateAsync_LanguageNames_IgnoreCase(string displayName, string expectedCode)
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("hola")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        await provider.TranslateAsync(new TranslationRequest("Thank you", displayName, "Spanish", Array.Empty<TranslationContextItem>()));
        var body = Assert.Single(handler.RequestBodies);
        Assert.Contains("\"source\":\"" + expectedCode + "\"", body);

        handler.Requests.Clear();
        handler.RequestBodies.Clear();

        await provider.TranslateAsync(new TranslationRequest("Thank you", "English", displayName, Array.Empty<TranslationContextItem>()));
        body = Assert.Single(handler.RequestBodies);
        Assert.Contains("\"target\":\"" + expectedCode + "\"", body);
    }

    [Fact]
    public async Task TranslateAsync_PortugueseToSimplifiedChinese_SendsGoogleCodes()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, GoogleReply("你好")));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request("Olá", "Portuguese", "Chinese (Simplified)"));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            """{"q":"Olá","source":"pt","target":"zh-CN","format":"text"}""",
            Assert.Single(handler.RequestBodies));
    }

    [Theory]
    [InlineData("Klingon", "Spanish")]
    [InlineData("English", "Klingon")]
    [InlineData("", "English")]
    [InlineData("English", "")]
    [InlineData("en", "es")]
    public async Task TranslateAsync_UnsupportedLanguage_FailsAndSendsNothing(string source, string target)
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No request should be sent for an unsupported language."));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(new TranslationRequest("Thank you", source, target, Array.Empty<TranslationContextItem>()));

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(UnsupportedLanguageError, result.Error);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TranslateAsync_BlankText_ReturnsOkWithoutSendingAnything(string text)
    {
        // If the provider sent a request anyway, this handler throws instead
        // of hanging, so the test fails loudly.
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No request should be sent for blank text."));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request(text));

        Assert.True(result.IsSuccess);
        Assert.Equal(string.Empty, result.Text);
        Assert.Null(result.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TranslateAsync_BlankTextIsCheckedBeforeBlankKey_ReturnsOk()
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No request should be sent for blank text."));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: "   "));

        var result = await provider.TranslateAsync(Request("   "));

        Assert.True(result.IsSuccess);
        Assert.Equal(string.Empty, result.Text);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TranslateAsync_BlankKey_FailsAndSendsNothing(string apiKey)
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("No request should be sent for a blank key."));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: apiKey));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(MissingKeyError, result.Error);
        Assert.Empty(handler.Requests);
    }

    // --------------------------------------------------------------- reply

    [Fact]
    public async Task TranslateAsync_TrimsTranslatedText()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """{"data":{"translations":[{"translatedText":"  Hola mundo  "}]}}"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal("Hola mundo", result.Text);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task TranslateAsync_HtmlEntitiesInReply_AreNeverDecoded()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """{"data":{"translations":[{"translatedText":"Tom &amp; Jerry"}]}}"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal("Tom &amp; Jerry", result.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"a string\"")]
    [InlineData("42")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[] }")]
    [InlineData("{\"data\":\"str\"}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"data\":{\"translations\":[]}}")]
    [InlineData("{\"data\":{\"translations\":null}}")]
    [InlineData("{\"data\":{\"translations\":{}}}")]
    [InlineData("{\"data\":{\"translations\":\"x\"}}")]
    [InlineData("{\"data\":{\"translations\":[{}]}}")]
    [InlineData("{\"data\":{\"translations\":[null]}}")]
    [InlineData("{\"data\":{\"translations\":[42]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":null}]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":42}]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":true}]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":[\"hi\"]}]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":\"\"}]}}")]
    [InlineData("{\"data\":{\"translations\":[{\"translatedText\":\"   \"}]}}")]
    public async Task TranslateAsync_MalformedReply_FailsAsUnreadable(string body)
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, body));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(UnreadableReplyError, result.Error);
    }

    // --------------------------------------------------------------- failures

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, RefusedError)]
    [InlineData(HttpStatusCode.Unauthorized, RefusedError)]
    [InlineData(HttpStatusCode.Forbidden, RefusedError)]
    [InlineData(HttpStatusCode.TooManyRequests, TooManyRequestsError)]
    [InlineData(HttpStatusCode.InternalServerError, "The service returned status 500.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "The service returned status 503.")]
    public async Task TranslateAsync_ErrorStatus_FailsWithPlainSentence(HttpStatusCode status, string expected)
    {
        var handler = new FakeHandler(Replying(status, "{\"error\":{\"message\":\"boom\"}}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public async Task TranslateAsync_ErrorStatus_NeverLeaksKeyTextOrBody()
    {
        const string apiKey = "super-secret-key";
        const string caption = "How much is the medicine?";
        var handler = new FakeHandler(Replying(
            HttpStatusCode.BadRequest,
            "{\"error\":{\"message\":\"key super-secret-key rejected caption How much is the medicine?\"}}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: apiKey));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Equal(RefusedError, result.Error);
        Assert.DoesNotContain(apiKey, result.Error);
        Assert.DoesNotContain(caption, result.Error);
        Assert.DoesNotContain("boom", result.Error);
        Assert.DoesNotContain("rejected", result.Error);
    }

    [Fact]
    public async Task TranslateAsync_UnreadableReply_NeverLeaksKeyTextOrBody()
    {
        const string apiKey = "super-secret-key";
        const string caption = "How much is the medicine?";
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, "{\"oops\":\"super-secret-key How much is the medicine?\"}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: apiKey));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Equal(UnreadableReplyError, result.Error);
        Assert.DoesNotContain(apiKey, result.Error);
        Assert.DoesNotContain(caption, result.Error);
        Assert.DoesNotContain("oops", result.Error);
    }

    [Fact]
    public async Task TranslateAsync_ConnectionFailure_FailsWithoutLeaking()
    {
        const string apiKey = "super-secret-key";
        const string caption = "secret caption text";
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("connect failed for super-secret-key"));
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(apiKey: apiKey));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(CannotConnectError, result.Error);
        Assert.DoesNotContain(apiKey, result.Error);
        Assert.DoesNotContain(caption, result.Error);
    }

    // --------------------------------------------------------------- cancellation

    [Fact]
    public async Task TranslateAsync_CallerCancels_ThrowsOperationCanceledException()
    {
        var handler = new FakeHandler(WaitingForCancellation());
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options());
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.TranslateAsync(Request(), cts.Token));
    }

    [Fact]
    public async Task TranslateAsync_Timeout_FailsWithTimeoutSentence()
    {
        var handler = new FakeHandler(WaitingForCancellation());
        using var http = new HttpClient(handler);
        var provider = new GoogleTranslationProvider(http, Options(timeout: TimeSpan.FromMilliseconds(50)));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(TimedOutError, result.Error);
        Assert.Single(handler.Requests);
    }

    // --------------------------------------------------------------- options

    [Fact]
    public void GoogleProviderOptions_DefaultsAreSafeAndHidden()
    {
        var options = new GoogleProviderOptions { ApiKey = "super-secret-key" };

        Assert.Equal(TimeSpan.FromSeconds(15), options.Timeout);
        Assert.DoesNotContain("super-secret-key", options.ToString()!);
        Assert.DoesNotContain("super-secret", options.ToString()!);
    }

    // --------------------------------------------------------------- helpers

    private static GoogleProviderOptions Options(
        string apiKey = "test-key",
        TimeSpan? timeout = null) => new()
    {
        ApiKey = apiKey,
        Timeout = timeout ?? TimeSpan.FromSeconds(15),
    };

    private static TranslationRequest Request(
        string text = "How much is the medicine?",
        string sourceLanguage = "English",
        string targetLanguage = "Spanish") => new(
            text,
            sourceLanguage,
            targetLanguage,
            Array.Empty<TranslationContextItem>());

    private static HttpResponseMessage JsonReply(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private static string GoogleReply(string translatedText) =>
        JsonSerializer.Serialize(new { data = new { translations = new[] { new { translatedText } } } });

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Replying(
        HttpStatusCode status,
        string body) =>
        (_, _) => Task.FromResult(JsonReply(status, body));

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> WaitingForCancellation() =>
        async (_, cancellationToken) =>
        {
            // Hold the request open until the token is cancelled, the way a
            // slow or unreachable service would.
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The fake handler should only end through cancellation.");
        };

    /// <summary>
    /// An <see cref="HttpMessageHandler"/> that records every request and
    /// delegates the reply to a test-supplied function.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public List<HttpRequestMessage> Requests { get; } = new();

        public List<string> RequestBodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestBodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            Requests.Add(request);
            return await _respond(request, cancellationToken).ConfigureAwait(false);
        }
    }
}