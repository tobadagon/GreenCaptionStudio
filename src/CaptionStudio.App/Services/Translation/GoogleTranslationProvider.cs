using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Translation provider for the official Google Cloud Translation Basic (v2)
/// API, using the user's own API key. Posts one request per caption text and
/// never logs anything. <see cref="TranslationRequest.Context"/> is ignored:
/// the v2 API has no context parameter, so earlier exchanges are never sent.
///
/// Failure policy: expected failures (no connection, timeout, missing key,
/// unsupported language, refused request, rate limit, other status codes,
/// unreadable replies) come back as <see cref="TranslationResult.Fail"/> with
/// a short plain sentence. The sentence never contains the API key, the
/// caption text or the response body. Only caller cancellation propagates as
/// an <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class GoogleTranslationProvider : ITranslationProvider
{
    /// <summary>
    /// The fixed v2 endpoint. The API key never appears in the address; it
    /// travels only in the per-request x-goog-api-key header.
    /// </summary>
    private const string Endpoint = "https://translation.googleapis.com/language/translate/v2";

    private const string CannotConnectError = "Could not connect to the translation service.";
    private const string TimedOutError = "The translation service timed out.";
    private const string MissingKeyError = "Enter a Google API key.";
    private const string UnsupportedLanguageError = "This language is not supported.";
    private const string RefusedError = "Google refused the request. Check the API key, that Cloud Translation is turned on, and your quota.";
    private const string TooManyRequestsError = "Too many requests. Please try again later.";
    private const string UnreadableReplyError = "The service returned an unreadable reply.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,

        // Keeps quotes, accents and & literal in the body so the caption
        // text arrives unchanged; Google accepts them as UTF-8 JSON.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly HttpClient http;
    private readonly GoogleProviderOptions options;

    /// <summary>
    /// Creates the provider. The HttpClient is supplied by the caller and
    /// must not carry an x-goog-api-key default header; the provider adds
    /// the API key per request instead.
    /// </summary>
    /// <param name="http">The HTTP client used for the request.</param>
    /// <param name="options">API key and timeout settings.</param>
    public GoogleTranslationProvider(HttpClient http, GoogleProviderOptions options)
    {
        this.http = http;
        this.options = options;
    }

    /// <inheritdoc/>
    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The text is checked first: a blank caption never reaches the
        // network, even when the language or the key is also wrong.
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

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            return TranslationResult.Fail(MissingKeyError);
        }

        using var timeoutCts = new CancellationTokenSource(options.Timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            using var message = BuildRequest(request.Text, sourceCode, targetCode);
            using var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false);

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
    /// Maps a display language name to a Google language code, ignoring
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

    private HttpRequestMessage BuildRequest(string text, string sourceCode, string targetCode)
    {
        var payload = new GoogleRequest(text, sourceCode, targetCode, "text");
        var json = JsonSerializer.Serialize(payload, JsonOptions);

        var message = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        // The key rides on this request only, never on the address and never
        // on HttpClient.DefaultRequestHeaders.
        message.Headers.TryAddWithoutValidation("x-goog-api-key", options.ApiKey);

        return message;
    }

    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        // Google reports a wrong key, a service that is not turned on and a
        // used-up quota all with these three statuses.
        HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => RefusedError,
        HttpStatusCode.TooManyRequests => TooManyRequestsError,
        _ => $"The service returned status {(int)status}.",
    };

    /// <summary>
    /// Reads data.translations[0].translatedText and trims it. A missing
    /// value, a non-string, a blank translation or any unexpected JSON shape
    /// fails as unreadable. The text is returned as it arrived: HTML
    /// entities are never decoded (the request sends format=text, so Google
    /// should not return any).
    /// </summary>
    private static TranslationResult ParseReply(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return TranslationResult.Fail(UnreadableReplyError);
        }

        using (document)
        {
            try
            {
                var translated = document.RootElement
                    .GetProperty("data")
                    .GetProperty("translations")[0]
                    .GetProperty("translatedText");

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

    /// <summary>
    /// The v2 request body. The property is named Q so the camelCase naming
    /// policy writes it as "q"; format is always "text" because without it
    /// Google returns HTML entities.
    /// </summary>
    private sealed record GoogleRequest(string Q, string Source, string Target, string Format);
}