using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Translation provider for OpenAI-compatible chat completions APIs and
/// Ollama's native chat API (OpenAI, Ollama, LM Studio and others). Loopback
/// addresses and addresses on port 11434 are probed at /api/version before the
/// first translation. OpenAI-compatible requests send
/// "reasoning_effort":"none" to disable model thinking; Ollama requests send
/// "think":false. A 400 or 422 response to a request carrying the respective
/// field triggers one retry without it; a successful retry makes later
/// requests omit the field. Other statuses are not retried.
///
/// Failure policy: expected failures (no connection, timeout, rejected key,
/// missing model or address, rate limit, other status codes, unreadable
/// replies) come back as <see cref="TranslationResult.Fail"/> with a short
/// plain sentence. The sentence never contains the API key, the caption
/// text or the response body. Only caller cancellation propagates as an
/// <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class ChatTranslationProvider : ITranslationProvider, IPreloadableProvider
{
    private const string CannotConnectError = "Could not connect to the translation service.";
    private const string TimedOutError = "The translation service timed out.";
    private const string KeyRejectedError = "The API key was rejected.";
    private const string NotFoundError = "The model or address was not found. Check that the model name is exactly the one your service shows.";
    private const string TooManyRequestsError = "Too many requests. Please try again later.";
    private const string UnreadableReplyError = "The service returned an unreadable reply.";

    private const int OllamaStateUnknown = 0;
    private const int OllamaStateDetected = 1;
    private const int OllamaStateNotDetected = 2;

    private static readonly TimeSpan PreloadTimeout = TimeSpan.FromSeconds(120);

    private static readonly Regex ThinkBlockPattern = new(
        "<think>.*?</think>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string OpenThinkTag = "<think>";
    private const string CloseThinkTag = "</think>";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly HttpClient http;
    private readonly ChatProviderOptions options;
    private volatile bool omitReasoningEffort;
    private volatile bool omitThink;
    private volatile int ollamaState;

    private bool CanUseServerRoot => options.BaseUrl.IsLoopback || options.BaseUrl.Port == 11434;

    /// <summary>
    /// Creates the provider. The HttpClient is supplied by the caller and
    /// must not carry an Authorization default header; the provider adds
    /// the bearer token per request instead.
    /// </summary>
    /// <param name="http">The HTTP client used for the request.</param>
    /// <param name="options">Connection and prompt settings.</param>
    public ChatTranslationProvider(HttpClient http, ChatProviderOptions options)
    {
        this.http = http;
        this.options = options;
    }

    /// <inheritdoc/>
    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return TranslationResult.Ok(string.Empty);
        }

        using var timeoutCts = new CancellationTokenSource(options.Timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var symbolDelimited = options.PromptTemplate.Contains("🔤", StringComparison.Ordinal);

        try
        {
            var useOllama = false;
            if (CanUseServerRoot)
            {
                if (ollamaState == OllamaStateUnknown)
                {
                    useOllama = await DetectOllamaAsync(linkedCts.Token).ConfigureAwait(false);
                }
                else
                {
                    useOllama = ollamaState == OllamaStateDetected;
                }
            }

            if (useOllama)
            {
                var includeThink = !omitThink;
                using (var message = BuildOllamaRequest(request, symbolDelimited, includeThink))
                using (var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false))
                {
                    if (!includeThink ||
                        (response.StatusCode != HttpStatusCode.BadRequest &&
                         response.StatusCode != HttpStatusCode.UnprocessableEntity))
                    {
                        return await ReadResponseAsync(response, linkedCts.Token, symbolDelimited, true).ConfigureAwait(false);
                    }
                }

                using (var message = BuildOllamaRequest(request, symbolDelimited, false))
                using (var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        omitThink = true;
                    }

                    return await ReadResponseAsync(response, linkedCts.Token, symbolDelimited, true).ConfigureAwait(false);
                }
            }

            var includeReasoningEffort = !omitReasoningEffort;
            using (var message = BuildRequest(request, symbolDelimited, includeReasoningEffort))
            using (var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false))
            {
                if (!includeReasoningEffort ||
                    (response.StatusCode != HttpStatusCode.BadRequest &&
                     response.StatusCode != HttpStatusCode.UnprocessableEntity))
                {
                    return await ReadResponseAsync(response, linkedCts.Token, symbolDelimited).ConfigureAwait(false);
                }
            }

            using (var message = BuildRequest(request, symbolDelimited, false))
            using (var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false))
            {
                if (response.IsSuccessStatusCode)
                {
                    omitReasoningEffort = true;
                }

                return await ReadResponseAsync(response, linkedCts.Token, symbolDelimited).ConfigureAwait(false);
            }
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

    /// <inheritdoc/>
    public async Task PreloadAsync(CancellationToken cancellationToken)
    {
        // Preload only loopback addresses or the conventional Ollama port;
        // other remote servers are left untouched.
        if (!CanUseServerRoot)
        {
            return;
        }

        using var timeoutCts = new CancellationTokenSource(PreloadTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var message = BuildPreloadRequest())
            {
                using (var response = await http.SendAsync(message, linkedCts.Token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                }
            }

            // Check again after both request and response disposal. If the
            // caller cancelled at any point before this method returned, its
            // cancellation wins over a successful-looking response.
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception)
        {
            // Connection, status, server and timeout failures are irrelevant
            // to a preload. Preserve only cancellation requested by the caller.
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private async Task<bool> DetectOllamaAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var message = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(options.BaseUrl, "/api/version"));
        AddAuthorization(message);

        using var response = await http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        var isOllama = false;
        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            isOllama = IsOllamaVersion(body);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ollamaState = isOllama ? OllamaStateDetected : OllamaStateNotDetected;
        return isOllama;
    }

    private static bool IsOllamaVersion(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("version", out var version) &&
                   version.ValueKind == JsonValueKind.String &&
                   !string.IsNullOrEmpty(version.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<TranslationResult> ReadResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        bool symbolDelimited,
        bool ollama = false)
    {
        if (!response.IsSuccessStatusCode)
        {
            return TranslationResult.Fail(DescribeStatus(response.StatusCode));
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseReply(body, symbolDelimited, ollama);
    }

    private HttpRequestMessage BuildRequest(
        TranslationRequest request,
        bool symbolDelimited,
        bool includeReasoningEffort)
    {
        var payload = new ChatRequest(
            options.Model,
            options.Temperature,
            false,
            includeReasoningEffort ? "none" : null,
            BuildMessages(request, symbolDelimited));
        var json = JsonSerializer.Serialize(payload, JsonOptions);

        var message = new HttpRequestMessage(HttpMethod.Post, BuildRequestUri())
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        AddAuthorization(message);
        return message;
    }

    private HttpRequestMessage BuildOllamaRequest(
        TranslationRequest request,
        bool symbolDelimited,
        bool includeThink)
    {
        var payload = new OllamaChatRequest(
            options.Model,
            false,
            includeThink ? (bool?)false : null,
            "10m",
            new OllamaOptions(options.Temperature),
            BuildMessages(request, symbolDelimited));
        var json = JsonSerializer.Serialize(payload, JsonOptions);

        var message = new HttpRequestMessage(HttpMethod.Post, new Uri(options.BaseUrl, "/api/chat"))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        AddAuthorization(message);
        return message;
    }

    private List<ChatMessage> BuildMessages(TranslationRequest request, bool symbolDelimited)
    {
        var systemPrompt = options.PromptTemplate
            .Replace("{source}", request.SourceLanguage)
            .Replace("{target}", request.TargetLanguage);

        string Wrap(string text) => symbolDelimited ? "🔤 " + text + " 🔤" : text;

        var messages = new List<ChatMessage> { new("system", systemPrompt) };
        foreach (var item in request.Context)
        {
            messages.Add(new ChatMessage("user", Wrap(item.Source)));
            messages.Add(new ChatMessage("assistant", item.Translation));
        }

        messages.Add(new ChatMessage("user", Wrap(request.Text)));
        return messages;
    }

    private HttpRequestMessage BuildPreloadRequest()
    {
        // The generate endpoint is at the server root, not below the
        // OpenAI-compatible /v1 path used for translations. The fixed "Hi"
        // prompt and one-token limit make the preload wait for actual generation
        // without sending caption or translation prompt text.
        var message = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(options.BaseUrl, "/api/generate"))
        {
            Content = new StringContent(
                JsonSerializer.Serialize(
                    new
                    {
                        model = options.Model,
                        prompt = "Hi",
                        stream = false,
                        keep_alive = "10m",
                        options = new { num_predict = 1 },
                    },
                    JsonOptions),
                Encoding.UTF8,
                "application/json"),
        };
        AddAuthorization(message);
        return message;
    }

    private void AddAuthorization(HttpRequestMessage message)
    {
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + options.ApiKey);
        }
    }

    private Uri BuildRequestUri()
    {
        // Works with or without a trailing slash on the base URL.
        var trimmed = options.BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/');
        var suffix = options.BaseUrl.AbsolutePath == "/"
            ? "/v1/chat/completions"
            : "/chat/completions";
        return new Uri(trimmed + suffix + options.BaseUrl.Query, UriKind.Absolute);
    }

    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => KeyRejectedError,
        HttpStatusCode.NotFound => NotFoundError,
        HttpStatusCode.TooManyRequests => TooManyRequestsError,
        _ => $"The service returned status {(int)status}.",
    };

    private static TranslationResult ParseReply(string body, bool symbolDelimited, bool ollama = false)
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
                var content = ollama
                    ? document.RootElement.GetProperty("message").GetProperty("content")
                    : document.RootElement
                        .GetProperty("choices")[0]
                        .GetProperty("message")
                        .GetProperty("content");

                if (content.ValueKind != JsonValueKind.String)
                {
                    return TranslationResult.Fail(UnreadableReplyError);
                }

                var text = RemoveReasoning(content.GetString()!, symbolDelimited);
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
    /// Removes model reasoning from a reply, ignoring case. Complete
    /// &lt;think&gt;...&lt;/think&gt; blocks are dropped; a stray closing tag
    /// (the server omitted the opening one) drops everything up to and
    /// including the last closing tag; an opening tag that is still present
    /// afterwards means the reasoning was cut off, so the method returns
    /// null and the caller fails the reply. The result is trimmed.
    /// </summary>
    private static string? RemoveReasoning(string content, bool symbolDelimited)
    {
        var text = ThinkBlockPattern.Replace(content, string.Empty);

        var lastClose = text.LastIndexOf(CloseThinkTag, StringComparison.OrdinalIgnoreCase);
        if (lastClose >= 0)
        {
            text = text.Substring(lastClose + CloseThinkTag.Length);
        }

        if (text.Contains(OpenThinkTag, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (symbolDelimited)
        {
            text = text.Replace("🔤", string.Empty);
        }

        return text.Trim();
    }

    private sealed record ChatMessage(string Role, string Content);

    private sealed record ChatRequest(
        string Model,
        double Temperature,
        bool Stream,
        [property: JsonPropertyName("reasoning_effort"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        string? ReasoningEffort,
        IReadOnlyList<ChatMessage> Messages);

    private sealed record OllamaChatRequest(
        string Model,
        bool Stream,
        [property: JsonPropertyName("think"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        bool? Think,
        [property: JsonPropertyName("keep_alive")] string KeepAlive,
        OllamaOptions Options,
        IReadOnlyList<ChatMessage> Messages);

    private sealed record OllamaOptions(double Temperature);
}