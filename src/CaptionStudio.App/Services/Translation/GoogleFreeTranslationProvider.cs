using System.Net;
using System.Net.Http;
using System.Text.Json;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Translation provider for Google's free translate endpoint
/// (<c>https://clients5.google.com/translate_a/t</c> with the client name
/// <c>dict-chrome-ex</c>). No API key, no account, no
/// request headers beyond what the content type adds.
///
/// <para>
/// <b>This address is not documented by Google.</b> Google does not promise it will stay available, and it can
/// change or be limited at any time without notice. The app treats every
/// reply as untrusted: only the two known reply shapes are accepted and
/// anything else is reported as an unreadable reply.
/// </para>
///
/// <para>
/// The caption text is sent in the request body as a form-urlencoded field
/// named <c>q</c>, never in the address, so the text stays out of the request
/// URI. There are no retries and nothing is ever logged.
/// <see cref="TranslationRequest.Context"/> is ignored: the endpoint has no
/// context parameter, so earlier exchanges are never sent.
/// </para>
///
/// <para>
/// Failure policy: expected failures (no connection, timeout, unsupported
/// language, limiting, other status codes, unreadable replies) come back as
/// <see cref="TranslationResult.Fail"/> with a short plain sentence. The
/// sentence never contains the caption text or the response body. Only caller
/// cancellation propagates as an <see cref="OperationCanceledException"/>.
/// </para>
/// </summary>
public sealed class GoogleFreeTranslationProvider : ITranslationProvider
{
    /// <summary>
    /// The fixed free endpoint, with the language codes filled in per
    /// request. The endpoint is undocumented and may change at any time.
    /// </summary>
    private const string EndpointBase = "https://clients5.google.com/translate_a/t?client=dict-chrome-ex";

    private const string CannotConnectError = "Could not connect to the translation service.";
    private const string TimedOutError = "The translation service timed out.";
    private const string UnsupportedLanguageError = "This language is not supported.";
    private const string UnreadableReplyError = "The service returned an unreadable reply.";

    /// <summary>
    /// The sentence returned when Google limits the free service (HTTP 403 or
    /// 429): the address is unofficial, so Google may throttle or block it.
    /// </summary>
    public const string LimitingError =
        "Google is limiting the free service right now. Try again later, or choose another service in Settings.";

    private readonly HttpClient http;
    private readonly TimeSpan timeout;

    /// <summary>
    /// Creates the provider. The HttpClient is supplied by the caller and must
    /// not carry default headers; the provider adds none of its own.
    /// </summary>
    /// <param name="http">The HTTP client used for the request.</param>
    /// <param name="timeout">The longest the whole exchange may take.</param>
    public GoogleFreeTranslationProvider(HttpClient http, TimeSpan timeout)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.timeout = timeout;
    }

    /// <inheritdoc/>
    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The text is checked first: a blank caption never reaches the
        // network, even when the language is also wrong.
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return TranslationResult.Ok(string.Empty);
        }

        string? sourceCode = ResolveLanguageCode(request.SourceLanguage);
        string? targetCode = ResolveLanguageCode(request.TargetLanguage);
        if (sourceCode is null || targetCode is null)
        {
            return TranslationResult.Fail(UnsupportedLanguageError);
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            using var message = BuildRequest(request.Text, sourceCode, targetCode);
            using var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return TranslationResult.Fail(LimitingError);
            }

            if (!response.IsSuccessStatusCode)
            {
                return TranslationResult.Fail(DescribeStatus(response.StatusCode));
            }

            var body = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            return ParseReply(body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the internal timeout fired; the caller is still waiting.
            return TranslationResult.Fail(TimedOutError);
        }
        catch (HttpRequestException ex) when (ex.InnerException is OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TranslationResult.Fail(TimedOutError);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TranslationResult.Fail(CannotConnectError);
        }
    }

    /// <summary>
    /// Maps a display language name to the endpoint's language code, ignoring
    /// case. Only English ("en") and Spanish ("es") are supported; any
    /// other name returns null.
    /// </summary>
    private static string? ResolveLanguageCode(string language)
    {
        if (string.Equals(language, "English", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        if (string.Equals(language, "Spanish", StringComparison.OrdinalIgnoreCase))
        {
            return "es";
        }

        return null;
    }

    private static HttpRequestMessage BuildRequest(string text, string sourceCode, string targetCode)
    {
        // The language codes ride on the address (they are not caption
        // text); the text itself only ever travels in the body.
        var url = $"{EndpointBase}&sl={sourceCode}&tl={targetCode}";

        // One form field, q: the text is URL-encoded by the content, so
        // accents, &, +, % and quotes arrive unchanged and never appear in
        // the address. No headers are added beyond the content type.
        var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", text) });

        return new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = content,
        };
    }

    private static string DescribeStatus(HttpStatusCode status) =>
        $"The service returned status {(int)status}.";

    /// <summary>
    /// Reads the translated text from the reply. The two known shapes
    /// are <c>["Buen día."]</c> and <c>[["Gracias.","en"]]</c>: a JSON array
    /// whose first item is the string, or whose first item is an array whose
    /// first item is the string. Anything else, a blank translation or a
    /// reply that is not JSON fails as unreadable. The text is returned as
    /// it arrived, trimmed: HTML entities are never decoded.
    /// </summary>
    private static TranslationResult ParseReply(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException)
        {
            return TranslationResult.Fail(UnreadableReplyError);
        }

        using (document)
        {
            try
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
                {
                    return TranslationResult.Fail(UnreadableReplyError);
                }

                var first = root[0];
                JsonElement translated;
                if (first.ValueKind == JsonValueKind.String)
                {
                    translated = first;
                }
                else if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0)
                {
                    translated = first[0];
                }
                else
                {
                    return TranslationResult.Fail(UnreadableReplyError);
                }

                if (translated.ValueKind != JsonValueKind.String)
                {
                    return TranslationResult.Fail(UnreadableReplyError);
                }

                var text = translated.GetString()!.Trim();
                return string.IsNullOrEmpty(text)
                    ? TranslationResult.Fail(UnreadableReplyError)
                    : TranslationResult.Ok(text);
            }
            catch (KeyNotFoundException)
            {
                return TranslationResult.Fail(UnreadableReplyError);
            }
            catch (IndexOutOfRangeException)
            {
                return TranslationResult.Fail(UnreadableReplyError);
            }
            catch (InvalidOperationException)
            {
                return TranslationResult.Fail(UnreadableReplyError);
            }
        }
    }
}