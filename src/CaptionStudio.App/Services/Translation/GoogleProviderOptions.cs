namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Connection settings for the Google Cloud Translation Basic (v2) provider.
/// This is deliberately a class, not a record: a record's generated
/// ToString would print every property, leaking the API key into logs and
/// diagnostics. The default ToString of a class prints only the type name.
/// </summary>
public sealed class GoogleProviderOptions
{
    /// <summary>
    /// The Google Cloud API key, sent on every request as the
    /// <c>x-goog-api-key</c> header only. Never placed into the request
    /// address, into <c>HttpClient.DefaultRequestHeaders</c>, or into errors
    /// or <c>ToString</c>.
    /// </summary>
    public required string ApiKey { get; set; }

    /// <summary>
    /// How long to wait for a reply before failing with a timeout.
    /// Defaults to 15 seconds.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
}