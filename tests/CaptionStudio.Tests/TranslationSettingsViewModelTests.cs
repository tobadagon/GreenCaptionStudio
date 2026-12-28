using System.IO;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="TranslationSettingsViewModel"/>: the editable copies,
/// the validation problems and privacy warnings, the save and remove-key
/// commands, the test command and the rule that no API key ever reaches a
/// visible text. Every test uses private in-memory fakes; none touches the
/// disk, the network or the real system.
/// </summary>
public class TranslationSettingsViewModelTests
{
    private const string StoredKey = "stored-key-123";
    private const string TypedKey = "typed-key-456";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    private static AppConfig NewConfig() => AppConfig.CreateDefault(@"X:\data");

    private static WorkerConfiguration NewWorker(
        string id = "en-es",
        TranslationDirection direction = TranslationDirection.EnglishToSpanish) =>
        new()
        {
            Id = id,
            DisplayName = id == "en-es" ? "English → Spanish" : "Spanish → English",
            Direction = direction,
            WorkingDirectory = @"X:\workers\" + id,
            HistoryDatabasePath = @"X:\workers\" + id + @"\history.db",
            ConfigurationPath = @"X:\workers\" + id + @"\worker.json",
        };

    private static TranslationSettingsViewModel NewViewModel(
        AppConfig? config = null,
        WorkerConfiguration? worker = null,
        FakeConfigStore? configStore = null,
        FakeSecretStore? secrets = null,
        FakeTranslationProvider? provider = null,
        FakeGoogleProvider? googleProvider = null,
        FakeGoogleFreeProvider? googleFreeProvider = null)
    {
        config ??= NewConfig();
        worker ??= NewWorker();
        configStore ??= new FakeConfigStore();
        secrets ??= new FakeSecretStore();
        provider ??= new FakeTranslationProvider();
        googleProvider ??= new FakeGoogleProvider();
        googleFreeProvider ??= new FakeGoogleFreeProvider();
        return new TranslationSettingsViewModel(
            config, worker, configStore, secrets,
            options => { provider.LastOptions = options; return provider; },
            options => { googleProvider.LastOptions = options; return googleProvider; },
            timeout => { googleFreeProvider.LastTimeout = timeout; return googleFreeProvider; });
    }

    // ================================================================
    // ---- opening: nothing is saved, decrypted for display or sent ----
    // ================================================================

    [Fact]
    public void Constructor_SavesNothing_DecryptsNothingForDisplay_UsesNoNetwork()
    {
        var configStore = new FakeConfigStore();
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var provider = new FakeTranslationProvider();

        var vm = NewViewModel(configStore: configStore, secrets: secrets, provider: provider);

        Assert.Equal(0, configStore.SaveCount);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(string.Empty, vm.NewApiKey);      // the stored key is never shown
        Assert.Equal(string.Empty, vm.Message);
        Assert.Equal("English → Spanish", vm.Title);
        Assert.Contains("translation-en-es", secrets.GetNames);
    }

    [Theory]
    [InlineData(TranslationDirection.EnglishToSpanish, "English → Portuguese",
        "Good morning, how can I help you?", "English", "Portuguese")]
    [InlineData(TranslationDirection.SpanishToEnglish, "Portuguese → English",
        "Bom dia, em que posso ajudar?", "Portuguese", "English")]
    public async Task TestAsync_ConfiguredEnglishPortuguese_UsesConfiguredLanguages(
        TranslationDirection direction,
        string title,
        string text,
        string source,
        string target)
    {
        AppConfig config = NewConfig();
        config.FirstLanguage = "en-US";
        config.SecondLanguage = "pt-BR";
        var provider = new FakeTranslationProvider();
        WorkerConfiguration worker = config.TranslationWorkers.First(
            candidate => candidate.Direction == direction);
        var vm = NewViewModel(config: config, worker: worker, provider: provider);
        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        Assert.Equal(title, vm.Title);
        await vm.TestAsync();

        Assert.Equal(text, provider.LastRequest!.Text);
        Assert.Equal(source, provider.LastRequest.SourceLanguage);
        Assert.Equal(target, provider.LastRequest.TargetLanguage);
    }

    [Fact]
    public void RefreshLanguages_ConfigChanged_RaisesTitleAndUsesNewPair()
    {
        AppConfig config = NewConfig();
        config.FirstLanguage = "en-US";
        config.SecondLanguage = "es-MX";
        var vm = NewViewModel(config: config);
        int titleChanges = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TranslationSettingsViewModel.Title))
            {
                titleChanges++;
            }
        };

        config.SecondLanguage = "pt-BR";
        vm.RefreshLanguages();

        Assert.Equal("English → Portuguese", vm.Title);
        Assert.Equal(1, titleChanges);
    }

    [Theory]
    [InlineData(null, "pt-BR")]
    [InlineData("en-US", null)]
    [InlineData("unknown", "es-MX")]
    [InlineData("en-US", "en-GB")]
    public void PairFor_MissingOrSameLanguage_UsesEnglishAndSpanish(string? first, string? second)
    {
        var pair = CaptionLanguages.PairFor(first, second);

        Assert.Equal("en-US", pair.First.Code);
        Assert.Equal("es-MX", pair.Second.Code);
    }

    [Fact]
    public void TestSentence_AllLanguages_HasText()
    {
        foreach (CaptionLanguage language in CaptionLanguages.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(CaptionLanguages.TestSentence(language)), language.Code);
        }
    }

    [Fact]
    public void Constructor_StoredKeyPresent_HasStoredKeyTrue()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);

        var vm = NewViewModel(secrets: secrets);

        Assert.True(vm.HasStoredKey);
    }

    [Fact]
    public void Constructor_NoStoredKey_HasStoredKeyFalse()
    {
        var vm = NewViewModel();

        Assert.False(vm.HasStoredKey);
    }

    // ================================================================
    // ---- editing: copies only, problems and warnings update ----
    // ================================================================

    [Fact]
    public void Edit_ChangesCopyButNotWorkerSettings_UntilSave()
    {
        var worker = NewWorker();
        var vm = NewViewModel(worker: worker);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        Assert.Equal("https://example.com/v1", vm.BaseUrl);
        Assert.Equal(string.Empty, worker.Translation.BaseUrl);   // untouched
        Assert.Equal(string.Empty, worker.Translation.Model);
        Assert.True(vm.HasChanges);
    }

    [Fact]
    public void Edit_EqualToStoredValues_HasChangesFalse()
    {
        var worker = NewWorker();
        worker.Translation.BaseUrl = "https://example.com/v1";
        worker.Translation.Model = "gpt-test";
        var vm = NewViewModel(worker: worker);

        Assert.False(vm.HasChanges);

        vm.BaseUrl = "https://other.example.com/v1";
        Assert.True(vm.HasChanges);

        vm.BaseUrl = "https://example.com/v1";
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public void Edit_NewApiKeyOnly_HasChangesTrue()
    {
        var vm = NewViewModel();

        vm.NewApiKey = "   " + TypedKey + "   ";

        Assert.True(vm.HasChanges);
    }

    [Fact]
    public void Edit_InvalidValues_ProblemsUpdatedOnEveryEdit()
    {
        var worker = NewWorker();
        worker.Translation.BaseUrl = "https://example.com/v1";
        worker.Translation.Model = "gpt-test";
        var vm = NewViewModel(worker: worker);

        Assert.Empty(vm.Problems);

        vm.Temperature = 5;                       // out of range
        Assert.Contains("The temperature must be between 0 and 2.", vm.Problems);

        vm.Temperature = 0.5;
        Assert.Empty(vm.Problems);

        vm.Model = string.Empty;                  // model required
        Assert.Contains("Enter the name of the model.", vm.Problems);

        vm.Model = "gpt-test";
        vm.PromptTemplate = "no placeholders here";
        Assert.Contains("The instructions must contain {source}.", vm.Problems);
        Assert.Contains("The instructions must contain {target}.", vm.Problems);

        vm.PromptTemplate = ChatProviderOptions.DefaultPromptTemplate;
        Assert.Empty(vm.Problems);
    }

    [Fact]
    public void Warnings_ValidNonLoopbackAddress_WarnsAboutSendingText()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "https://api.example.com/v1";
        vm.Model = "gpt-test";

        Assert.Equal(["Caption text will be sent to api.example.com."], vm.Warnings);
    }

    [Fact]
    public void Warnings_LoopbackAddress_NoWarning()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "http://localhost:11434/v1";
        vm.Model = "llama";

        Assert.Empty(vm.Warnings);
    }

    [Fact]
    public void Warnings_HttpWithStoredKey_WarnsAboutUnencryptedKey()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var vm = NewViewModel(secrets: secrets);

        vm.BaseUrl = "http://lan.example.com:11434/v1";
        vm.Model = "llama";

        Assert.Equal(
            [
                "Caption text will be sent to lan.example.com.",
                "The API key would be sent without encryption. Use an https address.",
            ],
            vm.Warnings);
    }

    [Fact]
    public void Warnings_HttpWithTypedKey_WarnsAboutUnencryptedKey()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "http://lan.example.com:11434/v1";
        vm.Model = "llama";
        vm.NewApiKey = TypedKey;

        Assert.Equal(
            [
                "Caption text will be sent to lan.example.com.",
                "The API key would be sent without encryption. Use an https address.",
            ],
            vm.Warnings);
    }

    [Fact]
    public void Warnings_HttpsForKey_NoKeyWarning()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "https://api.example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        Assert.Equal(["Caption text will be sent to api.example.com."], vm.Warnings);
    }

    [Fact]
    public void Warnings_InvalidAddress_NoWarnings()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "not a url";

        Assert.NotEmpty(vm.Problems);
        Assert.Empty(vm.Warnings);
    }

    [Fact]
    public void Warnings_NoKeyOverHttp_OnlySendingWarning()
    {
        var vm = NewViewModel();

        vm.BaseUrl = "http://lan.example.com:11434/v1";
        vm.Model = "llama";

        Assert.Equal(["Caption text will be sent to lan.example.com."], vm.Warnings);
    }

    // ================================================================
    // ---- the Google service: separate keys, own validation ----
    // ================================================================

    [Fact]
    public void Constructor_GoogleService_ReadsTheGoogleKeyOnly()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.Google;
        var vm = NewViewModel(worker: worker, secrets: secrets);

        Assert.True(vm.HasStoredKey);
        Assert.Equal(TranslationServiceKind.Google, vm.Service);
        Assert.Contains("google-en-es", secrets.GetNames);
        Assert.DoesNotContain("translation-en-es", secrets.GetNames);
    }

    [Fact]
    public void Constructor_GoogleWithoutStoredKey_HasStoredKeyFalse()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);   // an AI key does not count

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.Google;
        var vm = NewViewModel(worker: worker, secrets: secrets);

        Assert.False(vm.HasStoredKey);
    }

    [Fact]
    public void Service_ChangedToGoogle_TypedKeyCleared_HasStoredKeyFollows()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);
        var vm = NewViewModel(secrets: secrets);
        Assert.False(vm.HasStoredKey);                 // no AI key stored

        vm.NewApiKey = TypedKey;
        vm.Service = TranslationServiceKind.Google;

        Assert.Equal(string.Empty, vm.NewApiKey);     // the typed key belonged to the AI model
        Assert.True(vm.HasStoredKey);                 // the Google key is stored

        vm.Service = TranslationServiceKind.AiModel;

        Assert.False(vm.HasStoredKey);                // and back again
    }

    [Fact]
    public void Service_ChangedToGoogleWithoutAnyKey_ProblemAndSaveTestDisabled()
    {
        var vm = NewViewModel();
        vm.BaseUrl = "https://example.com/v1";        // keep the AI values valid so
        vm.Model = "gpt-test";                        // only the Google key is missing

        vm.Service = TranslationServiceKind.Google;

        Assert.Equal(["Enter a Google API key."], vm.Problems);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.TestCommand.CanExecute(null));

        vm.NewApiKey = TypedKey;                      // a key fixes it

        Assert.Empty(vm.Problems);
        Assert.True(vm.TestCommand.CanExecute(null));
    }

    [Fact]
    public void Service_GoogleWithStoredKey_NoKeyProblem()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.Google;
        var vm = NewViewModel(worker: worker, secrets: secrets);

        Assert.Empty(vm.Problems);                    // the timeout default is valid
        Assert.True(vm.TestCommand.CanExecute(null));
    }

    [Fact]
    public void Service_Google_WarnsAboutGoogleOnly_NoHttpWarning()
    {
        // A stored Google key keeps the settings valid, so the warnings show;
        // the AI http address warnings must not appear for Google.
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.Google;
        worker.Translation.BaseUrl = "http://lan.example.com:11434/v1";   // would warn for an AI model
        worker.Translation.Model = "llama";
        var vm = NewViewModel(worker: worker, secrets: secrets);

        Assert.Equal(["Caption text will be sent to Google."], vm.Warnings);
        Assert.Empty(vm.Problems);
    }

    [Fact]
    public void Service_SwitchingKeepsAddressModelAndInstructions()
    {
        var vm = NewViewModel();
        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.PromptTemplate = "custom {source} {target}";

        vm.Service = TranslationServiceKind.Google;
        Assert.Equal("https://example.com/v1", vm.BaseUrl);
        Assert.Equal("gpt-test", vm.Model);
        Assert.Equal("custom {source} {target}", vm.PromptTemplate);

        vm.Service = TranslationServiceKind.AiModel;
        Assert.Equal("https://example.com/v1", vm.BaseUrl);
        Assert.Equal("gpt-test", vm.Model);
        Assert.Equal("custom {source} {target}", vm.PromptTemplate);
    }

    [Fact]
    public async Task SaveAsync_GoogleService_StoredKeyUnderTheGoogleName()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(config, worker, new FakeConfigStore(), secrets);

        vm.Service = TranslationServiceKind.Google;
        vm.NewApiKey = TypedKey;

        await vm.SaveAsync();

        Assert.Equal(TypedKey, secrets.Values["google-en-es"]);   // trimmed, right name
        Assert.Equal(TranslationServiceKind.Google, worker.Translation.Service);
        Assert.Equal("Saved.", vm.Message);
        Assert.Equal(string.Empty, vm.NewApiKey);
        Assert.False(secrets.Values.ContainsKey("translation-en-es"));
    }

    [Fact]
    public async Task SaveAsync_ServiceChangeStoreFails_RestoresService()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var configStore = new FakeConfigStore { FailSave = true };
        var vm = NewViewModel(config, worker, configStore);

        vm.Service = TranslationServiceKind.Google;
        vm.NewApiKey = TypedKey;

        await vm.SaveAsync();

        Assert.Equal(TranslationServiceKind.AiModel, worker.Translation.Service);  // restored
        Assert.Equal("The settings could not be saved.", vm.Message);
        Assert.Equal(TranslationServiceKind.Google, vm.Service);                   // the user's choice stays
    }

    [Fact]
    public async Task TestAsync_GoogleService_UsesGoogleProviderWithKeyAndTimeout()
    {
        var googleProvider = new FakeGoogleProvider();
        var vm = NewViewModel(googleProvider: googleProvider);

        vm.Service = TranslationServiceKind.Google;
        vm.NewApiKey = TypedKey;
        vm.TimeoutSeconds = 42;

        await vm.TestAsync();

        var options = googleProvider.LastOptions;
        Assert.NotNull(options);
        Assert.Equal(TypedKey, options!.ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(42), options.Timeout);

        var request = googleProvider.LastRequest!;
        Assert.Equal("Good morning, how can I help you?", request.Text);
        Assert.Equal("English", request.SourceLanguage);
        Assert.Equal("Spanish", request.TargetLanguage);
        Assert.Equal("Working. Test translation: ¡Buenos días!", vm.Message);
    }

    [Fact]
    public async Task TestAsync_GoogleServiceWithStoredKey_UsesStoredKey()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.Google;
        var googleProvider = new FakeGoogleProvider();
        var vm = NewViewModel(worker: worker, secrets: secrets, googleProvider: googleProvider);

        await vm.TestAsync();

        Assert.Equal(StoredKey, googleProvider.LastOptions!.ApiKey);
        Assert.Equal("Working. Test translation: ¡Buenos días!", vm.Message);
    }

    [Fact]
    public async Task TestAsync_GoogleService_DoesNotCallTheAiProvider()
    {
        var provider = new FakeTranslationProvider();
        var googleProvider = new FakeGoogleProvider();
        var vm = NewViewModel(provider: provider, googleProvider: googleProvider);

        vm.Service = TranslationServiceKind.Google;
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();

        Assert.Equal(0, provider.CallCount);           // the AI model is never used
        Assert.Equal(1, googleProvider.CallCount);
    }

    [Fact]
    public async Task TestAsync_GoogleServiceProviderFails_ShowsResultError()
    {
        var googleProvider = new FakeGoogleProvider
        {
            Result = TranslationResult.Fail("The Google API key was rejected."),
        };
        var vm = NewViewModel(googleProvider: googleProvider);

        vm.Service = TranslationServiceKind.Google;
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();

        Assert.Equal("The Google API key was rejected.", vm.Message);
    }

    // ================================================================
    // ---- the free Google service: no key at all ----
    // ================================================================

    [Fact]
    public async Task Service_ChangeClearsTheMessage()
    {
        // The message describes the service that produced it; after a switch
        // the page must not still show the other service's result.
        var provider = new FakeTranslationProvider
        {
            Result = TranslationResult.Ok("Hello!"),
        };
        var vm = NewViewModel(provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        // A message is written by a test with the AI model selected.
        await vm.TestAsync();
        Assert.Equal("Working. Test translation: Hello!", vm.Message);

        vm.Service = TranslationServiceKind.Google;
        Assert.Equal(string.Empty, vm.Message);           // cleared on the switch

        // A fresh message again (this one comes from the Google fake), then
        // another switch clears it too.
        vm.NewApiKey = TypedKey;
        await vm.TestAsync();
        Assert.Equal("Working. Test translation: ¡Buenos días!", vm.Message);

        vm.Service = TranslationServiceKind.AiModel;
        Assert.Equal(string.Empty, vm.Message);           // cleared on the switch back
    }

    [Fact]
    public void Constructor_GoogleFreeService_HasStoredKeyFalse_EvenWhenOtherKeysExist()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);
        secrets.Set("translation-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.GoogleFree;
        var vm = NewViewModel(worker: worker, secrets: secrets);

        Assert.False(vm.HasStoredKey);                    // the free service has no key
        Assert.Equal(TranslationServiceKind.GoogleFree, vm.Service);
        Assert.Empty(secrets.GetNames);                   // no key is ever looked up
    }

    [Fact]
    public void Service_GoogleFree_NoKeyProblem_SaveAndTestEnabled()
    {
        var vm = NewViewModel();

        vm.Service = TranslationServiceKind.GoogleFree;

        Assert.Empty(vm.Problems);                        // no key is needed
        Assert.True(vm.TestCommand.CanExecute(null));
        Assert.False(vm.RemoveKeyCommand.CanExecute(null));   // there is no key to remove
    }

    [Fact]
    public void Service_GoogleFree_WarnsAboutGoogleOnly_NoHttpWarning()
    {
        // The free service is online like the keyed one; the AI http address
        // warnings must not appear for it.
        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.GoogleFree;
        worker.Translation.BaseUrl = "http://lan.example.com:11434/v1";   // would warn for an AI model
        worker.Translation.Model = "llama";
        var vm = NewViewModel(worker: worker);

        Assert.Equal(["Caption text will be sent to Google."], vm.Warnings);
        Assert.Empty(vm.Problems);
    }

    [Fact]
    public async Task SaveAsync_GoogleFreeService_SavesNothingToTheSecretStore()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(config, worker, new FakeConfigStore(), secrets);

        vm.Service = TranslationServiceKind.GoogleFree;

        await vm.SaveAsync();

        Assert.Equal(TranslationServiceKind.GoogleFree, worker.Translation.Service);
        Assert.Equal("Saved.", vm.Message);
        Assert.Empty(secrets.SetNames);                   // a key was never written
        Assert.Empty(secrets.Values);
    }

    [Fact]
    public async Task TestAsync_GoogleFreeService_UsesTheFreeProviderWithTheTimeout()
    {
        var googleFreeProvider = new FakeGoogleFreeProvider();
        var vm = NewViewModel(googleFreeProvider: googleFreeProvider);

        vm.Service = TranslationServiceKind.GoogleFree;
        vm.TimeoutSeconds = 42;

        await vm.TestAsync();

        Assert.Equal(TimeSpan.FromSeconds(42), googleFreeProvider.LastTimeout);

        var request = googleFreeProvider.LastRequest!;
        Assert.Equal("Good morning, how can I help you?", request.Text);
        Assert.Equal("English", request.SourceLanguage);
        Assert.Equal("Spanish", request.TargetLanguage);
        Assert.Equal("Working. Test translation: ¡Buenos días!", vm.Message);
    }

    [Fact]
    public async Task TestAsync_GoogleFreeService_NeverLooksUpAKey()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("google-en-es", StoredKey);
        secrets.Set("translation-en-es", StoredKey);

        var worker = NewWorker();
        worker.Translation.Service = TranslationServiceKind.GoogleFree;
        var googleFreeProvider = new FakeGoogleFreeProvider();
        var googleProvider = new FakeGoogleProvider();
        var provider = new FakeTranslationProvider();
        var vm = NewViewModel(worker: worker, secrets: secrets, provider: provider,
            googleProvider: googleProvider, googleFreeProvider: googleFreeProvider);

        await vm.TestAsync();

        Assert.Equal(1, googleFreeProvider.CallCount);
        Assert.Equal(0, googleProvider.CallCount);        // the keyed Google is never used
        Assert.Equal(0, provider.CallCount);              // nor the AI model
        Assert.DoesNotContain(StoredKey, vm.Message);     // no key ever reaches the message
    }

    [Fact]
    public async Task TestAsync_GoogleFreeServiceProviderFails_ShowsResultError()
    {
        var googleFreeProvider = new FakeGoogleFreeProvider
        {
            Result = TranslationResult.Fail(
                "Google is limiting the free service right now. Try again later, or choose another service in Settings."),
        };
        var vm = NewViewModel(googleFreeProvider: googleFreeProvider);

        vm.Service = TranslationServiceKind.GoogleFree;

        await vm.TestAsync();

        Assert.Equal(googleFreeProvider.Result.Error, vm.Message);
    }

    [Fact]
    public void Service_SwitchingAmongAllThree_KeepsEachServicesValuesAndKeys()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", "ai-key");
        secrets.Set("google-en-es", "google-key");

        var worker = NewWorker();
        var vm = NewViewModel(worker: worker, secrets: secrets);

        // Start from the free service: no key is ever shown or stored for it.
        vm.Service = TranslationServiceKind.GoogleFree;
        Assert.False(vm.HasStoredKey);
        Assert.Empty(vm.NewApiKey);
        vm.BaseUrl = "https://free.example.com/v1";
        vm.Model = "free-model";

        // The AI model keeps its own values and key.
        vm.Service = TranslationServiceKind.AiModel;
        Assert.True(vm.HasStoredKey);
        Assert.Equal("https://free.example.com/v1", vm.BaseUrl);   // edits stay
        Assert.Equal("free-model", vm.Model);

        // The keyed Google service keeps its own key; the AI values stay.
        vm.Service = TranslationServiceKind.Google;
        Assert.True(vm.HasStoredKey);                    // the Google key is stored
        Assert.Equal("https://free.example.com/v1", vm.BaseUrl);
        Assert.Equal("free-model", vm.Model);

        // And back to the free service: no key belongs to it.
        vm.Service = TranslationServiceKind.GoogleFree;
        Assert.False(vm.HasStoredKey);
        Assert.Equal("https://free.example.com/v1", vm.BaseUrl);
        Assert.Equal("free-model", vm.Model);
    }

    [Fact]
    public async Task SaveAsync_GoogleFreeServiceWithTypedKey_StillWritesNoKey()
    {
        // The service switch clears a typed key, so this can only happen if a
        // key is typed while the free service is selected. It must never be
        // stored, under any name.
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(config, worker, new FakeConfigStore(), secrets);

        vm.Service = TranslationServiceKind.GoogleFree;
        vm.NewApiKey = TypedKey;

        await vm.SaveAsync();

        Assert.Equal("Saved.", vm.Message);
        Assert.Empty(secrets.SetNames);
        Assert.Empty(secrets.Values);
    }

    // ================================================================
    // ---- SaveCommand ----
    // ================================================================

    [Fact]
    public void SaveCommand_CanExecute_OnlyWithChangesNoProblemsAndNotBusy()
    {
        var vm = NewViewModel();
        Assert.False(vm.SaveCommand.CanExecute(null));           // no changes

        vm.BaseUrl = "https://example.com/v1";
        Assert.False(vm.SaveCommand.CanExecute(null));           // still has problems (no model)

        vm.Model = "gpt-test";
        Assert.True(vm.SaveCommand.CanExecute(null));

        vm.Temperature = 9;
        Assert.False(vm.SaveCommand.CanExecute(null));           // problems again

        vm.Temperature = 0.5;
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task SaveAsync_StoresTypedKeyFirst_CopiesValues_SavesConfig_ClearsKey()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var configStore = new FakeConfigStore();
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(config, worker, configStore, secrets);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = "  " + TypedKey + "  ";

        await vm.SaveAsync();

        Assert.Equal(1, configStore.SaveCount);
        Assert.Same(config, configStore.LastSaved);
        Assert.Equal(TypedKey, secrets.Values["translation-en-es"]);   // trimmed
        Assert.Equal("https://example.com/v1", worker.Translation.BaseUrl);
        Assert.Equal("gpt-test", worker.Translation.Model);
        Assert.Equal(string.Empty, vm.NewApiKey);
        Assert.Equal("Saved.", vm.Message);
        Assert.False(vm.HasChanges);
        Assert.True(vm.HasStoredKey);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task SaveAsync_NoTypedKey_DoesNotTouchSecretStore()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(config, worker, new FakeConfigStore(), secrets);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        await vm.SaveAsync();

        Assert.Empty(secrets.SetNames);
        Assert.Equal("Saved.", vm.Message);
        Assert.False(vm.HasStoredKey);                          // no key typed or stored
        Assert.False(vm.RemoveKeyCommand.CanExecute(null));
    }

    [Fact]
    public async Task SaveAsync_NoTypedKey_StoredKeyUntouched_HasStoredKeyStaysTrue()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var vm = NewViewModel(config, worker, new FakeConfigStore(), secrets);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        await vm.SaveAsync();

        Assert.Equal("Saved.", vm.Message);
        Assert.True(vm.HasStoredKey);                            // the stored key is untouched
        Assert.Equal(StoredKey, secrets.Values["translation-en-es"]);
    }

    [Fact]
    public async Task SaveAsync_StoreFails_RestoresOldValues_KeepsUserEdits()
    {
        var config = NewConfig();
        var worker = config.TranslationWorkers[0];
        worker.Translation.BaseUrl = "https://old.example.com/v1";
        worker.Translation.Model = "old-model";
        var configStore = new FakeConfigStore { FailSave = true };
        var vm = NewViewModel(config, worker, configStore);

        vm.BaseUrl = "https://new.example.com/v1";
        vm.Model = "new-model";
        vm.NewApiKey = TypedKey;

        await vm.SaveAsync();

        Assert.Equal("https://old.example.com/v1", worker.Translation.BaseUrl);   // restored
        Assert.Equal("old-model", worker.Translation.Model);
        Assert.Equal("https://new.example.com/v1", vm.BaseUrl);                   // edits kept
        Assert.Equal("new-model", vm.Model);
        Assert.Equal(TypedKey, vm.NewApiKey);
        Assert.True(vm.HasStoredKey);                            // the key was stored before the failure
        Assert.Equal("The settings could not be saved.", vm.Message);
        Assert.True(vm.HasChanges);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task SaveAsync_WithProblems_DoesNothing()
    {
        var configStore = new FakeConfigStore();
        var vm = NewViewModel(configStore: configStore);

        vm.BaseUrl = "https://example.com/v1";      // model still missing
        await vm.SaveAsync();

        Assert.Equal(0, configStore.SaveCount);
        Assert.Equal(string.Empty, vm.Message);
    }

    [Fact]
    public async Task SaveAsync_ShowsBusyWhileRunning()
    {
        var config = NewConfig();
        var configStore = new FakeConfigStore { Gate = true };
        var vm = NewViewModel(config, config.TranslationWorkers[0], configStore);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        var task = vm.SaveAsync();
        Assert.True(vm.IsBusy);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.TestCommand.CanExecute(null));

        configStore.Release();
        await task;

        Assert.False(vm.IsBusy);
        Assert.False(vm.SaveCommand.CanExecute(null));           // no changes left
    }

    // ================================================================
    // ---- RemoveKeyCommand and ResetPromptCommand ----
    // ================================================================

    [Fact]
    public void RemoveKeyCommand_EnabledOnlyWithStoredKeyAndNotBusy()
    {
        var vm = NewViewModel();
        Assert.False(vm.RemoveKeyCommand.CanExecute(null));      // no stored key

        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var vm2 = NewViewModel(secrets: secrets);
        Assert.True(vm2.RemoveKeyCommand.CanExecute(null));

        vm2.RemoveKeyCommand.Execute(null);

        Assert.False(vm2.HasStoredKey);
        Assert.False(vm2.RemoveKeyCommand.CanExecute(null));
        Assert.Contains("translation-en-es", secrets.RemovedNames);
    }

    [Fact]
    public void RemoveKeyCommand_KeepsTypedKey()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var vm = NewViewModel(secrets: secrets);

        vm.NewApiKey = TypedKey;
        vm.RemoveKeyCommand.Execute(null);

        Assert.Equal(TypedKey, vm.NewApiKey);                    // the user's unsaved text stays
        Assert.False(vm.HasStoredKey);
        Assert.Equal("The API key was removed.", vm.Message);
    }

    [Fact]
    public void RemoveKeyCommand_StoreFails_KeepsStoredKeyAndShowsError()
    {
        var secrets = new FakeSecretStore { FailRemove = true };
        secrets.Set("translation-en-es", StoredKey);
        var vm = NewViewModel(secrets: secrets);

        vm.RemoveKeyCommand.Execute(null);

        Assert.Equal("The API key could not be removed.", vm.Message);
        Assert.True(vm.HasStoredKey);
        Assert.True(vm.RemoveKeyCommand.CanExecute(null));
        Assert.Equal(StoredKey, secrets.Values["translation-en-es"]);
    }

    [Fact]
    public void ResetPromptCommand_RestoresDefaultTemplate()
    {
        var vm = NewViewModel();
        vm.PromptTemplate = "custom {source} {target}";

        vm.ResetPromptCommand.Execute(null);

        Assert.Equal(ChatProviderOptions.DefaultPromptTemplate, vm.PromptTemplate);
    }

    // ================================================================
    // ---- TestCommand ----
    // ================================================================

    [Fact]
    public void TestCommand_CanExecute_OnlyWithoutProblemsAndNotBusy()
    {
        var vm = NewViewModel();
        Assert.False(vm.TestCommand.CanExecute(null));           // problems (no address/model)

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        Assert.True(vm.TestCommand.CanExecute(null));
    }

    [Fact]
    public async Task TestAsync_UsesEditedValuesAndTypedKey_SendsFixedSentence()
    {
        var provider = new FakeTranslationProvider();
        var vm = NewViewModel(provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();

        var options = provider.LastOptions;
        Assert.NotNull(options);
        Assert.Equal(new Uri("https://example.com/v1"), options!.BaseUrl);
        Assert.Equal("gpt-test", options.Model);
        Assert.Equal(TypedKey, options.ApiKey);                  // unsaved values are used
        Assert.Equal(TimeSpan.FromSeconds(15), options.Timeout);

        var request = provider.LastRequest!;
        Assert.Equal("Good morning, how can I help you?", request.Text);
        Assert.Equal("English", request.SourceLanguage);
        Assert.Equal("Spanish", request.TargetLanguage);
        Assert.Empty(request.Context);
        Assert.Equal("Working. Test translation: ¡Buenos días!", vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task TestAsync_SpanishWorker_SendsSpanishSentence()
    {
        var provider = new FakeTranslationProvider();
        var vm = NewViewModel(
            worker: NewWorker("es-en", TranslationDirection.SpanishToEnglish),
            provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        await vm.TestAsync();

        var request = provider.LastRequest!;
        Assert.Equal("Buenos días, ¿en qué le puedo ayudar?", request.Text);
        Assert.Equal("Spanish", request.SourceLanguage);
        Assert.Equal("English", request.TargetLanguage);
    }

    [Fact]
    public async Task TestAsync_NoTypedKey_UsesStoredKey()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var provider = new FakeTranslationProvider();
        var vm = NewViewModel(secrets: secrets, provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        await vm.TestAsync();

        Assert.Equal(StoredKey, provider.LastOptions!.ApiKey);
    }

    [Fact]
    public async Task TestAsync_ProviderFails_ShowsResultError()
    {
        var provider = new FakeTranslationProvider
        {
            Result = TranslationResult.Fail("The API key was rejected."),
        };
        var vm = NewViewModel(provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";

        await vm.TestAsync();

        Assert.Equal("The API key was rejected.", vm.Message);
    }

    [Fact]
    public async Task TestAsync_ProviderThrows_ShowsGenericFailure_NoKeyLeaks()
    {
        var provider = new FakeTranslationProvider
        {
            Exception = new InvalidOperationException("boom with " + TypedKey),
        };
        var vm = NewViewModel(provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();       // must not throw

        Assert.Equal("The test failed.", vm.Message);
        Assert.DoesNotContain(TypedKey, vm.Message);
        Assert.DoesNotContain(TypedKey, string.Join("|", vm.Problems));
        Assert.DoesNotContain(TypedKey, string.Join("|", vm.Warnings));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task TestAsync_PreloadableProvider_AwaitsPreloadAndKeepsBusy()
    {
        var provider = new FakePreloadableTranslationProvider();
        var vm = NewViewModel(provider: provider);
        vm.BaseUrl = "http://localhost:11434/v1";
        vm.Model = "gpt-test";

        Task test = vm.TestAsync();
        try
        {
            await provider.PreloadStarted.WaitAsync(WaitTimeout);
            Assert.True(vm.IsBusy);
            Assert.Equal(0, provider.CallCount);
        }
        finally
        {
            provider.ReleasePreload();
        }

        await test.WaitAsync(WaitTimeout);
        Assert.Equal(1, provider.PreloadCount);
        Assert.Equal(1, provider.CallCount);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task TestAsync_SavesNothing()
    {
        var configStore = new FakeConfigStore();
        var secrets = new FakeSecretStore();
        var vm = NewViewModel(configStore: configStore, secrets: secrets);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();

        Assert.Equal(0, configStore.SaveCount);
        Assert.Empty(secrets.SetNames);
        Assert.Equal(TypedKey, vm.NewApiKey);   // still unsaved; the edit stays
    }

    // ================================================================
    // ---- the two directions never influence each other ----
    // ================================================================

    [Fact]
    public async Task TwoDirections_EditAndSaveIndependently()
    {
        var config = NewConfig();
        var (enEs, esEn) = (config.TranslationWorkers[0], config.TranslationWorkers[1]);
        var configStore = new FakeConfigStore();
        var secrets = new FakeSecretStore();

        var vmEnEs = NewViewModel(config, enEs, configStore, secrets);
        var vmEsEn = NewViewModel(config, esEn, configStore, secrets);

        vmEnEs.BaseUrl = "https://one.example.com/v1";
        vmEnEs.Model = "model-one";
        vmEsEn.BaseUrl = "https://two.example.com/v1";
        vmEsEn.Model = "model-two";

        await vmEnEs.SaveAsync();

        Assert.Equal("https://one.example.com/v1", enEs.Translation.BaseUrl);
        Assert.Equal(string.Empty, esEn.Translation.BaseUrl);            // untouched
        Assert.Equal("https://two.example.com/v1", vmEsEn.BaseUrl);      // own edits kept
        Assert.Equal("model-two", vmEsEn.Model);

        // Each direction uses its own secret name.
        vmEnEs.NewApiKey = "key-one";
        await vmEnEs.SaveAsync();
        vmEsEn.NewApiKey = "key-two";
        await vmEsEn.SaveAsync();

        Assert.Equal("key-one", secrets.Values["translation-en-es"]);
        Assert.Equal("key-two", secrets.Values["translation-es-en"]);
    }

    // ================================================================
    // ---- command notifications ----
    // ================================================================

    [Fact]
    public void Commands_RaiseCanExecuteChanged_WhenConditionsChange()
    {
        var vm = NewViewModel();
        int saveChanges = 0, testChanges = 0, removeChanges = 0, resetChanges = 0;
        vm.SaveCommand.CanExecuteChanged += (_, _) => saveChanges++;
        vm.TestCommand.CanExecuteChanged += (_, _) => testChanges++;
        vm.RemoveKeyCommand.CanExecuteChanged += (_, _) => removeChanges++;
        vm.ResetPromptCommand.CanExecuteChanged += (_, _) => resetChanges++;

        vm.BaseUrl = "https://example.com/v1";      // HasChanges flips true
        Assert.True(saveChanges > 0);
        Assert.True(testChanges > 0);               // Problems changed too

        vm.Model = "gpt-test";                      // now fully valid
        Assert.True(saveChanges > 1);

        vm.BaseUrl = "http://example.com/v1";       // warnings change, problems do not
        var before = saveChanges;
        vm.PromptTemplate = ChatProviderOptions.DefaultPromptTemplate + " extra";
        Assert.True(saveChanges > before);
    }

    [Fact]
    public void RemoveKeyCommand_RaisesCanExecuteChanged_WhenKeyStoredStateChanges()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var vm = NewViewModel(secrets: secrets);

        int changes = 0;
        vm.RemoveKeyCommand.CanExecuteChanged += (_, _) => changes++;

        vm.RemoveKeyCommand.Execute(null);

        Assert.True(changes > 0);
    }

    // ================================================================
    // ---- the key never reaches a visible text ----
    // ================================================================

    [Fact]
    public async Task Key_NeverAppearsInAnyVisibleText()
    {
        var secrets = new FakeSecretStore();
        secrets.Set("translation-en-es", StoredKey);
        var provider = new FakeTranslationProvider
        {
            Exception = new InvalidOperationException("request failed for key " + StoredKey),
        };
        var vm = NewViewModel(secrets: secrets, provider: provider);

        vm.BaseUrl = "https://example.com/v1";
        vm.Model = "gpt-test";
        vm.NewApiKey = TypedKey;

        await vm.TestAsync();

        var visible = string.Join("|",
            vm.Message,
            string.Join("|", vm.Problems),
            string.Join("|", vm.Warnings),
            vm.NewApiKey);

        Assert.DoesNotContain(StoredKey, visible);
        // The typed key stays in NewApiKey (the user's own edit) but must not
        // leak into problems, warnings or messages.
        Assert.DoesNotContain(TypedKey, vm.Message);
        Assert.DoesNotContain(TypedKey, string.Join("|", vm.Problems));
        Assert.DoesNotContain(TypedKey, string.Join("|", vm.Warnings));
        Assert.DoesNotContain(StoredKey, vm.NewApiKey);
    }

    // ================================================================
    // ---- fakes ----
    // ================================================================

    private sealed class FakeConfigStore : IConfigStore
    {
        public int SaveCount { get; private set; }
        public AppConfig? LastSaved { get; private set; }
        public bool FailSave { get; init; }
        public bool Gate { get; init; }

        private TaskCompletionSource<bool>? _gate;

        public AppConfig Load() => AppConfig.CreateDefault(@"X:\data");

        public async Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            LastSaved = config;
            if (Gate)
            {
                _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await _gate.Task;
            }

            if (FailSave)
            {
                throw new IOException("disk full");
            }
        }

        public void Release() => _gate?.SetResult(true);
    }

    private sealed class FakeSecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new();

        public bool FailRemove { get; init; }
        public List<string> GetNames { get; } = [];
        public List<string> SetNames { get; } = [];
        public List<string> RemovedNames { get; } = [];
        public IReadOnlyDictionary<string, string> Values => _values;

        public string? Get(string name)
        {
            GetNames.Add(name);
            return _values.GetValueOrDefault(name);
        }

        public void Set(string name, string value)
        {
            SetNames.Add(name);
            _values[name] = value;
        }

        public void Remove(string name)
        {
            if (FailRemove)
            {
                throw new IOException("secret store unavailable");
            }

            RemovedNames.Add(name);
            _values.Remove(name);
        }
    }

    private class FakeTranslationProvider : ITranslationProvider
    {
        public int CallCount { get; private set; }
        public TranslationResult Result { get; init; } = TranslationResult.Ok("¡Buenos días!");
        public Exception? Exception { get; init; }
        public TranslationRequest? LastRequest { get; private set; }
        public ChatProviderOptions? LastOptions { get; set; }

        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakePreloadableTranslationProvider : FakeTranslationProvider, IPreloadableProvider
    {
        private readonly TaskCompletionSource _preloadStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _preloadRelease = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public int PreloadCount { get; private set; }

        public Task PreloadStarted => _preloadStarted.Task;

        public async Task PreloadAsync(CancellationToken cancellationToken)
        {
            PreloadCount++;
            _preloadStarted.TrySetResult();
            await _preloadRelease.Task.WaitAsync(cancellationToken);
        }

        public void ReleasePreload() => _preloadRelease.TrySetResult();
    }

    private sealed class FakeGoogleProvider : ITranslationProvider
    {
        public int CallCount { get; private set; }
        public TranslationResult Result { get; init; } = TranslationResult.Ok("¡Buenos días!");
        public Exception? Exception { get; init; }
        public TranslationRequest? LastRequest { get; private set; }
        public GoogleProviderOptions? LastOptions { get; set; }

        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakeGoogleFreeProvider : ITranslationProvider
    {
        public int CallCount { get; private set; }
        public TranslationResult Result { get; init; } = TranslationResult.Ok("¡Buenos días!");
        public Exception? Exception { get; init; }
        public TranslationRequest? LastRequest { get; private set; }
        public TimeSpan? LastTimeout { get; set; }

        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastRequest = request;
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(Result);
        }
    }
}