namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Encrypted storage for secrets such as translation API keys. Secrets go
/// here and never into the configuration file, a log or an exception message.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// Returns the stored value for <paramref name="name"/>, or null when no
    /// value is stored or the stored value cannot be read or decrypted.
    /// </summary>
    string? Get(string name);

    /// <summary>
    /// Stores <paramref name="value"/> under <paramref name="name"/>,
    /// replacing any value stored there before.
    /// </summary>
    void Set(string name, string value);

    /// <summary>
    /// Removes the value stored under <paramref name="name"/>. Removing a
    /// name that is not stored does nothing.
    /// </summary>
    void Remove(string name);
}