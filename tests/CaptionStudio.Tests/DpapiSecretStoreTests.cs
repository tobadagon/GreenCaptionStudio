using System.IO;
using System.Text;
using CaptionStudio.App.Services.Secrets;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="DpapiSecretStore"/>. Every test gets a fresh folder
/// under the system temp path with a GUID name and deletes only that folder
/// afterwards. DPAPI runs under the current user; nothing else on the real
/// system is touched. None of these tests is a RealSystem test: no processes,
/// UI Automation, registry or Sandboxie are involved.
/// </summary>
public sealed class DpapiSecretStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly DpapiSecretStore _store;

    public DpapiSecretStoreTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "CaptionStudio.Tests.DpapiSecretStore." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _store = new DpapiSecretStore(_directory);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Get_WhenNothingIsStored_ReturnsNull()
    {
        Assert.Null(_store.Get("api-key"));
    }

    [Fact]
    public void Get_WhenTheFolderDoesNotExist_DoesNotCreateIt()
    {
        var missing = Path.Combine(_directory, "not-created");
        var store = new DpapiSecretStore(missing);

        Assert.Null(store.Get("api-key"));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void SetThenGet_RoundTripsTheValue()
    {
        _store.Set("api-key", "sk-0123456789");

        Assert.Equal("sk-0123456789", _store.Get("api-key"));
    }

    [Fact]
    public void SetThenGet_RoundTripsUnicodeValues()
    {
        const string value = "ключ-🔑-éè-äöü";
        _store.Set("unicode-key", value);

        Assert.Equal(value, _store.Get("unicode-key"));
    }

    [Fact]
    public void Set_AfterASecondSet_ReplacesTheOldValue()
    {
        _store.Set("api-key", "first");
        _store.Set("api-key", "second");

        Assert.Equal("second", _store.Get("api-key"));

        // Exactly one file: the replaced file is gone, no temporary left over.
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Set_StoresTheValueEncrypted_NotAsPlainText()
    {
        const string secret = "sk-super-secret-value-9f3a";

        _store.Set("api-key", secret);

        var file = Assert.Single(Directory.GetFiles(_directory));
        var bytes = File.ReadAllBytes(file);

        Assert.NotEmpty(bytes);
        Assert.NotEqual(Encoding.UTF8.GetBytes(secret), bytes);

        // The secret text must not appear in the file under any encoding.
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(secret, Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public void Remove_DeletesTheStoredValue()
    {
        _store.Set("api-key", "value");

        _store.Remove("api-key");

        Assert.Null(_store.Get("api-key"));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Remove_WhenNothingIsStored_DoesNothing()
    {
        _store.Remove("never-stored");

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData("api-key")]
    [InlineData("api_key")]
    [InlineData("ApiKey99")]
    [InlineData("a-b_C-9")]
    public void ValidNames_AreAccepted(string name)
    {
        _store.Set(name, "value");

        Assert.Equal("value", _store.Get(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("has.dot")]
    [InlineData("has/slash")]
    [InlineData("has\\backslash")]
    [InlineData("../escape")]
    [InlineData("ключ")]
    [InlineData("tab\tname")]
    public void InvalidNames_ThrowArgumentException(string name)
    {
        Assert.Throws<ArgumentException>(() => _store.Set(name, "value"));
        Assert.Throws<ArgumentException>(() => _store.Get(name));
        Assert.Throws<ArgumentException>(() => _store.Remove(name));
    }

    [Fact]
    public void Get_WhenTheFileIsDamaged_ReturnsNull()
    {
        _store.Set("api-key", "value");
        var file = Assert.Single(Directory.GetFiles(_directory));
        File.WriteAllBytes(file, [0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01]);

        Assert.Null(_store.Get("api-key"));
    }

    [Fact]
    public void Get_WhenTheFileIsEmpty_ReturnsNull()
    {
        _store.Set("api-key", "value");
        var file = Assert.Single(Directory.GetFiles(_directory));
        File.WriteAllBytes(file, Array.Empty<byte>());

        Assert.Null(_store.Get("api-key"));
    }
}