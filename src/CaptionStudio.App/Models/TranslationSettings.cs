using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.Models;

/// <summary>
/// Translation settings for one worker: which service to use, and for an
/// AI model the OpenAI-compatible endpoint, the model, the prompt template
/// and the sampling knobs. Stored per worker in the configuration file. API
/// keys are never stored here — they live in the encrypted secret store
/// (<c>ISecretStore</c>) only, under a per-service name.
///
/// Like <see cref="ChatProviderOptions"/> this is deliberately a class, not a
/// record: a record's generated ToString would print every property.
/// </summary>
public sealed class TranslationSettings
{
    /// <summary>
    /// Which translation service this worker uses. Defaults to an AI model.
    /// </summary>
    public TranslationServiceKind Service { get; set; }

    /// <summary>
    /// Base address of the OpenAI-compatible API (for example
    /// http://localhost:11434/v1 for Ollama). Empty means "not chosen yet".
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>The model name sent with every request. Empty means "not chosen yet".</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>
    /// The system prompt template; {source} and {target} are replaced with
    /// the language names. Defaults to <see cref="ChatProviderOptions.DefaultPromptTemplate"/>.
    /// </summary>
    public string PromptTemplate { get; set; } = ChatProviderOptions.DefaultPromptTemplate;

    /// <summary>Sampling temperature, 0 to 2. Defaults to 0.2.</summary>
    public double Temperature { get; set; } = 0.2;

    /// <summary>How many recent exchanges to keep as context, 0 to 20. Defaults to 4.</summary>
    public int ContextSize { get; set; } = 4;

    /// <summary>How long to wait for a reply, in seconds, 1 to 120. Defaults to 15.</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// True when translation could run. For the Google services only the
    /// service choice matters (the key is not part of the settings, and the
    /// free service needs no key at all); for an AI model the worker must have
    /// both an address and a model, so either one blank means the worker is
    /// not configured yet.
    /// </summary>
    public bool IsConfigured => Service switch
    {
        TranslationServiceKind.Google or TranslationServiceKind.GoogleFree => true,
        _ => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model),
    };

    /// <summary>
    /// Checks every rule and returns one plain sentence per problem, or an
    /// empty list when the settings are valid. The sentences are written for
    /// non-technical people and never contain the offending values, so a URL
    /// that carries user info (which may hide credentials) is never echoed.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (Service == TranslationServiceKind.Google || Service == TranslationServiceKind.GoogleFree)
        {
            // The Google services have no address, model or instructions to
            // check; only the timeout is still part of the request.
            if (TimeoutSeconds < 1 || TimeoutSeconds > 120)
            {
                problems.Add("The timeout must be between 1 and 120 seconds.");
            }

            return problems;
        }

        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            problems.Add("Enter the service address.");
        }
        else if (!IsValidAddress(BaseUrl))
        {
            problems.Add("The service address must start with http:// or https:// and must not contain a user name or password.");
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            problems.Add("Enter the name of the model.");
        }

        var prompt = PromptTemplate ?? string.Empty;
        if (!prompt.Contains("{source}", StringComparison.Ordinal))
        {
            problems.Add("The instructions must contain {source}.");
        }

        if (!prompt.Contains("{target}", StringComparison.Ordinal))
        {
            problems.Add("The instructions must contain {target}.");
        }

        if (double.IsNaN(Temperature) || Temperature < 0 || Temperature > 2)
        {
            problems.Add("The temperature must be between 0 and 2.");
        }

        if (ContextSize < 0 || ContextSize > 20)
        {
            problems.Add("The context size must be between 0 and 20.");
        }

        if (TimeoutSeconds < 1 || TimeoutSeconds > 120)
        {
            problems.Add("The timeout must be between 1 and 120 seconds.");
        }

        return problems;
    }

    private static bool IsValidAddress(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && string.IsNullOrEmpty(uri.UserInfo);
    }
}