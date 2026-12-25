using System.Net;
using System.Net.Http;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="GoogleFreeTranslationProvider"/>. Every test uses a
/// fake <see cref="HttpMessageHandler"/>; none of them touch the network or
/// the real system. The free endpoint is undocumented, so the tests pin the
/// exact address and form body the provider must send, and treat every reply
/// shape as untrusted.
/// </summary>
public class GoogleFreeTranslationProviderTests
{
    private const string EndpointBase = "https://clients5.google.com/translate_a/t?client=dict-chrome-ex";
    private const string UnreadableReplyError = "The service returned an unreadable reply.";
    private const string CannotConnectError = "Could not connect to the translation service.";
    private const string TimedOutError = "The translation service timed out.";
    private const string UnsupportedLanguageError = "This language is not supported.";
    private const string LimitingError =
        "Google is limiting the free service right now. Try again later, or choose another service in Settings.";

    // --------------------------------------------------------------- the exact request

    [Fact]
    public async Task TranslateAsync_EnglishToSpanish_SendsExactAddressAndBody()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["Gracias"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Thank you"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Gracias", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(EndpointBase + "&sl=en&tl=es", request.RequestUri!.ToString());

        // The text travels only in the form field q, URL-encoded: spaces
        // become +, the standard form encoding.
        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("q=Thank+you", body);

        // The text is never in the address.
        Assert.DoesNotContain("Thank", request.RequestUri!.Query);
        Assert.DoesNotContain("you", request.RequestUri!.Query);
    }

    [Fact]
    public async Task TranslateAsync_SpanishToEnglish_SendsExactAddressAndBody()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["Thank you"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Gracias", "Spanish", "English"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Thank you", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(EndpointBase + "&sl=es&tl=en", request.RequestUri!.ToString());

        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("q=Gracias", body);
        Assert.DoesNotContain("Gracias", request.RequestUri!.Query);
    }

    [Fact]
    public async Task TranslateAsync_AccentsAmpersandPlusPercentAndQuotes_EncodedInBodyOnly()
    {
        // Every character the form encoding must escape, in one caption.
        const string caption = "Tom & \"Jerry\" café + 50% más";
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["Tom & \"Jerry\" café + 50% más"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.True(result.IsSuccess);
        Assert.Equal(caption, result.Text);

        // The exact form body: spaces as +, & as %26, " as %22, + as %2B,
        // % as %25, é as %C3%A9, á as %C3%A1. The characters arrive
        // unchanged on the server side; the address carries none of them.
        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal(
            "q=Tom+%26+%22Jerry%22+caf%C3%A9+%2B+50%25+m%C3%A1s",
            body);

        var request = Assert.Single(handler.Requests);
        var uri = request.RequestUri!.ToString();
        Assert.Equal(EndpointBase + "&sl=en&tl=es", uri);   // the address carries none of it
        Assert.DoesNotContain("Tom", uri);
        Assert.DoesNotContain("Jerry", uri);
        Assert.DoesNotContain("caf", uri);
    }

    [Fact]
    public async Task TranslateAsync_LanguageNames_IgnoreCase_InTheAddress()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["hola"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        await provider.TranslateAsync(new TranslationRequest("Thank you", "eNgLiSh", "SPANISH", Array.Empty<TranslationContextItem>()));
        Assert.Equal(EndpointBase + "&sl=en&tl=es", Assert.Single(handler.Requests).RequestUri!.ToString());

        handler.Requests.Clear();
        handler.RequestBodies.Clear();

        await provider.TranslateAsync(new TranslationRequest("Gracias", "sPaNiSh", "eNgLiSh", Array.Empty<TranslationContextItem>()));
        Assert.Equal(EndpointBase + "&sl=es&tl=en", Assert.Single(handler.Requests).RequestUri!.ToString());
    }

    [Fact]
    public async Task TranslateAsync_PortugueseToSimplifiedChinese_SendsGoogleCodes()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["你好"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Olá", "Portuguese", "Chinese (Simplified)"));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            EndpointBase + "&sl=pt&tl=zh-CN",
            Assert.Single(handler.Requests).RequestUri!.ToString());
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
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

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
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(text));

        Assert.True(result.IsSuccess);
        Assert.Equal(string.Empty, result.Text);
        Assert.Null(result.Error);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TranslateAsync_Context_IsNeverSent()
    {
        var context = new[]
        {
            new TranslationContextItem("Hello", "Hola"),
            new TranslationContextItem("Goodbye", "Hasta luego"),
        };
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["hola"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        await provider.TranslateAsync(new TranslationRequest("Thank you", "English", "Spanish", context));

        var body = Assert.Single(handler.RequestBodies);
        Assert.Equal("q=Thank+you", body);
        Assert.DoesNotContain("Hello", body);
        Assert.DoesNotContain("Hola", body);
        Assert.DoesNotContain("Goodbye", body);
        Assert.DoesNotContain("Hasta", body);

        var uri = Assert.Single(handler.Requests).RequestUri!.ToString();
        Assert.DoesNotContain("Hello", uri);
        Assert.DoesNotContain("Hola", uri);
    }

    // --------------------------------------------------------------- the reply shapes

    [Fact]
    public async Task TranslateAsync_ReplyIsAPlainStringArray_ReturnsTheText()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["Buen día."]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Good day."));

        Assert.True(result.IsSuccess);
        Assert.Equal("Buen día.", result.Text);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task TranslateAsync_ReplyIsANestedArray_ReturnsTheText()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """[["Gracias.","en"]]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Thank you."));

        Assert.True(result.IsSuccess);
        Assert.Equal("Gracias.", result.Text);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task TranslateAsync_ReplyHasSurroundingWhitespace_IsTrimmed()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """[  "  Hola mundo  ", "en" ]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Hello world"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Hola mundo", result.Text);
    }

    [Fact]
    public async Task TranslateAsync_HtmlEntitiesInReply_AreNeverDecoded()
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """["Tom &amp; Jerry"]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request("Tom & Jerry"));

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
    [InlineData("true")]
    [InlineData("[[]]")]
    [InlineData("[null]")]
    [InlineData("[42]")]
    [InlineData("[true]")]
    [InlineData("[{}]")]
    [InlineData("""[[""]]""")]
    [InlineData("""[["   "]]""")]
    public async Task TranslateAsync_MalformedReply_FailsAsUnreadable(string body)
    {
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, body));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(UnreadableReplyError, result.Error);
    }

    [Fact]
    public async Task TranslateAsync_NestedReplyWithExtraElements_ReturnsTheFirstString()
    {
        // The documented nested shape is [["text","lang"]]; a reply that
        // carries more elements after the language is still accepted, because
        // only the first string is read.
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, """[["hi", "en", "extra"]]"""));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal("hi", result.Text);
        Assert.Null(result.Error);
    }

    // --------------------------------------------------------------- failures

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task TranslateAsync_ForbiddenOrTooManyRequests_FailsWithTheLimitingSentence(HttpStatusCode status)
    {
        var handler = new FakeHandler(Replying(status, "{\"error\":\"limited\"}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(LimitingError, result.Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "The service returned status 400.")]
    [InlineData(HttpStatusCode.Unauthorized, "The service returned status 401.")]
    [InlineData(HttpStatusCode.NotFound, "The service returned status 404.")]
    [InlineData(HttpStatusCode.InternalServerError, "The service returned status 500.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "The service returned status 503.")]
    [InlineData(HttpStatusCode.GatewayTimeout, "The service returned status 504.")]
    public async Task TranslateAsync_OtherErrorStatus_FailsWithTheStatusCode(HttpStatusCode status, string expected)
    {
        var handler = new FakeHandler(Replying(status, "{\"error\":\"boom\"}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(expected, result.Error);
    }

    [Fact]
    public async Task TranslateAsync_LimitingError_NeverLeaksTextOrBody()
    {
        const string caption = "How much is the medicine?";
        var handler = new FakeHandler(Replying(
            HttpStatusCode.TooManyRequests,
            "quota exceeded for caption How much is the medicine? secret-body"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Equal(LimitingError, result.Error);
        Assert.DoesNotContain(caption, result.Error);
        Assert.DoesNotContain("quota", result.Error);
        Assert.DoesNotContain("secret-body", result.Error);
    }

    [Fact]
    public async Task TranslateAsync_OtherErrorStatus_NeverLeaksTextOrBody()
    {
        const string caption = "How much is the medicine?";
        var handler = new FakeHandler(Replying(
            HttpStatusCode.BadRequest,
            "{\"error\":\"rejected caption How much is the medicine?\"}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Equal("The service returned status 400.", result.Error);
        Assert.DoesNotContain(caption, result.Error);
        Assert.DoesNotContain("rejected", result.Error);
    }

    [Fact]
    public async Task TranslateAsync_UnreadableReply_NeverLeaksTextOrBody()
    {
        const string caption = "How much is the medicine?";
        var handler = new FakeHandler(Replying(HttpStatusCode.OK, "{\"oops\":\"secret caption How much is the medicine?\"}"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Equal(UnreadableReplyError, result.Error);
        Assert.DoesNotContain(caption, result.Error);
        Assert.DoesNotContain("oops", result.Error);
        Assert.DoesNotContain("secret", result.Error);
    }

    [Fact]
    public async Task TranslateAsync_ConnectionFailure_FailsWithoutLeaking()
    {
        const string caption = "secret caption text";
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("connect failed for secret caption text"));
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));

        var result = await provider.TranslateAsync(Request(caption));

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(CannotConnectError, result.Error);
        Assert.DoesNotContain(caption, result.Error);
    }

    // --------------------------------------------------------------- cancellation

    [Fact]
    public async Task TranslateAsync_CallerCancels_ThrowsOperationCanceledException()
    {
        var handler = new FakeHandler(WaitingForCancellation());
        using var http = new HttpClient(handler);
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromSeconds(15));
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
        var provider = new GoogleFreeTranslationProvider(http, TimeSpan.FromMilliseconds(50));

        var result = await provider.TranslateAsync(Request());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(TimedOutError, result.Error);
        Assert.Single(handler.Requests);
    }

    // --------------------------------------------------------------- helpers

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