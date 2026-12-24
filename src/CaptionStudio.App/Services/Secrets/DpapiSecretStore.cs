using System.IO;
using System.Security.Cryptography;
using System.Text;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Secrets;

/// <summary>
/// <see cref="ISecretStore"/> backed by Windows DPAPI
/// (<see cref="ProtectedData"/>), CurrentUser scope.
///
/// DPAPI CurrentUser protects the stored files from other Windows users on
/// the same PC, and from anyone who copies the files to another PC: only
/// this Windows user, on this PC, can decrypt them. It does NOT protect
/// them from other programs running as the same user — any such program can
/// read the files and decrypt them. The entropy value adds no real barrier
/// on top: it is embedded in the program, so a program that can read the
/// files can also read the entropy.
///
/// One file per name in the store directory. Values are encrypted before
/// they touch the disk, written to a temporary file in the same folder and
/// then moved over the old file, so a crash can never leave a half-written
/// secret behind. An unreadable or damaged file reads back as null instead
/// of throwing. Secret values are never placed in exception messages or logs.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    /// <summary>
    /// Fixed, app-specific DPAPI entropy. Not a secret and not a real
    /// barrier: the value is embedded in the program, so any program running
    /// as the same user that can read the files can also read the entropy
    /// and decrypt them. Mixing it in only scopes the data to values this
    /// application itself wrote.
    /// </summary>
    private static readonly byte[] Entropy =
        "CaptionStudio.SecretStore.v1"u8.ToArray();

    private const string FileExtension = ".dat";

    private readonly string _directory;

    /// <summary>
    /// Creates a store rooted at <paramref name="directory"/>. The folder is
    /// created on the first write; reading never creates anything.
    /// </summary>
    public DpapiSecretStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    /// <inheritdoc />
    public string? Get(string name)
    {
        var path = GetFilePath(name);

        byte[] encrypted;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            encrypted = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        try
        {
            var decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decrypted);
        }
        catch (CryptographicException)
        {
            // Damaged file, wrong entropy or not readable by this user:
            // treat it as "no secret stored" rather than failing.
            return null;
        }
    }

    /// <inheritdoc />
    public void Set(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var path = GetFilePath(name);

        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);

        Directory.CreateDirectory(_directory);

        // Write to a temporary file in the same folder, then replace the old
        // file in one step, so a crash mid-write cannot corrupt the secret.
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, encrypted);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteTemporary(temporaryPath);
            throw;
        }
    }

    /// <inheritdoc />
    public void Remove(string name)
    {
        // File.Delete does nothing when the file does not exist.
        File.Delete(GetFilePath(name));
    }

    private string GetFilePath(string name)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException(
                "A secret name may contain only letters, digits, '-' and '_'.",
                nameof(name));
        }

        return Path.Combine(_directory, name + FileExtension);
    }

    private static bool IsValidName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var c in name)
        {
            var ok = (c >= 'a' && c <= 'z')
                     || (c >= 'A' && c <= 'Z')
                     || (c >= '0' && c <= '9')
                     || c == '-'
                     || c == '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static void TryDeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the write already failed; never mask that failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}