using System.Reflection;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.Services.Translation;
using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Fake-only tests for building a session from settings. No test starts a real
/// process, discovers a real machine, or makes a translation request.
/// </summary>
public class CaptionSessionFactoryTests
{
    private const string AppPath = @"X:\Fake\GreenCaptionStudio.exe";
    private const string SandboxiePath = @"X:\Fake\Sandboxie-Plus\Start.exe";
    private const string SandboxName = "Work";

    [Fact]
    public void Create_MissingLiveCaptions_ReturnsItsDetailFirst()
    {
        var fixture = new FactoryFixture(
            InvalidConfig(),
            new EnvironmentReport(
                new ComponentInfo(false, null, null, "Install Live Captions."),
                new ComponentInfo(false, null, null, "Install Sandboxie-Plus."),
                new SandboxList(false, [], "Sandboxes are unreadable.")));

        AssertProblem(fixture, "Install Live Captions.");
        Assert.Equal(1, fixture.Discovery.CallCount);
    }

    [Fact]
    public void Create_MissingSandboxiePlus_ReturnsItsDetail()
    {
        var fixture = new FactoryFixture(
            InvalidConfig(),
            new EnvironmentReport(
                FoundComponent(@"X:\Fake\LiveCaptions.exe"),
                new ComponentInfo(false, null, null, "Install Sandboxie-Plus."),
                new SandboxList(false, [], "Sandboxes are unreadable.")));

        AssertProblem(fixture, "Install Sandboxie-Plus.");
    }

    [Fact]
    public void Create_MissingSandboxName_PrecedesSandboxReadAndTranslation()
    {
        AppConfig config = InvalidConfig();
        config.TranslationWorkers[1].SandboxName = null;
        var fixture = new FactoryFixture(
            config,
            new EnvironmentReport(
                FoundComponent(@"X:\Fake\LiveCaptions.exe"),
                FoundComponent(SandboxiePath),
                new SandboxList(false, [], "Sandboxes are unreadable.")));

        AssertProblem(fixture, "Choose a sandbox in Settings first.");
    }

    [Fact]
    public void Create_UnreadableSandboxes_ReturnsDetailBeforeTranslation()
    {
        var fixture = new FactoryFixture(
            InvalidConfig(),
            new EnvironmentReport(
                FoundComponent(@"X:\Fake\LiveCaptions.exe"),
                FoundComponent(SandboxiePath),
                new SandboxList(false, [], "Sandboxes are unreadable.")));

        AssertProblem(
            fixture,
            "Sandboxie-Plus is not set up yet. Open it once from the Start menu, then choose a sandbox in Settings.");
    }

    [Fact]
    public void Create_UnknownSandbox_ReturnsExactMessageBeforeTranslation()
    {
        var fixture = new FactoryFixture(
            InvalidConfig(),
            new EnvironmentReport(
                FoundComponent(@"X:\Fake\LiveCaptions.exe"),
                FoundComponent(SandboxiePath),
                new SandboxList(true, ["Other"], "One sandbox was found.")));

        AssertProblem(
            fixture,
            "The sandbox Work was not found. Choose another one in Settings.");
    }

    [Theory]
    [InlineData("xx-XX", "es-MX")]
    [InlineData("en-US", "unknown")]
    [InlineData("en-US", "en-GB")]
    [InlineData("es-MX", "es-ES")]
    public void Create_UnknownOrSamePrimaryLanguage_Throws(string first, string second)
    {
        AppConfig config = ValidConfig();
        config.FirstLanguage = first;
        config.SecondLanguage = second;
        var fixture = new FactoryFixture(config);

        AssertProblem(fixture, "Choose two different languages first.");
    }

    [Fact]
    public void Create_InvalidEnglishSettings_PrecedesSpanishSettings()
    {
        AppConfig config = ValidConfig();
        config.TranslationWorkers[0].Translation.BaseUrl = string.Empty;
        config.TranslationWorkers[1].Translation.BaseUrl = string.Empty;
        var fixture = new FactoryFixture(config);

        AssertProblem(
            fixture,
            "Set up the translation for English → Spanish in Settings first.");
        Assert.Empty(fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_InvalidSettingsForConfiguredPair_UsesConfiguredLanguageNames()
    {
        AppConfig config = ValidConfig();
        config.FirstLanguage = "en-US";
        config.SecondLanguage = "pt-BR";
        config.TranslationWorkers[0].Translation.Model = string.Empty;
        var fixture = new FactoryFixture(config);

        AssertProblem(
            fixture,
            "Set up the translation for English → Portuguese in Settings first.");
    }

    [Fact]
    public void Create_InvalidEnglishValidation_PrecedesLaterGoogleKeyLookup()
    {
        AppConfig config = ValidConfig(
            TranslationServiceKind.AiModel,
            TranslationServiceKind.Google);
        config.TranslationWorkers[0].Translation.PromptTemplate = "No placeholders";
        var fixture = new FactoryFixture(config);

        AssertProblem(
            fixture,
            "Set up the translation for English → Spanish in Settings first.");
        Assert.Empty(fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_InvalidSpanishSettings_ReturnsSpanishDisplayName()
    {
        AppConfig config = ValidConfig();
        config.TranslationWorkers[1].Translation.Model = string.Empty;
        var fixture = new FactoryFixture(config);

        AssertProblem(
            fixture,
            "Set up the translation for Spanish → English in Settings first.");
    }

    [Fact]
    public void Create_MissingGoogleKeys_ChecksEnglishThenSpanish()
    {
        var fixture = new FactoryFixture(ValidConfig(
            TranslationServiceKind.Google,
            TranslationServiceKind.Google));

        AssertProblem(
            fixture,
            "Set up the translation for English → Spanish in Settings first.");

        fixture.Secrets.Values["google-en-es"] = "english-key";
        AssertProblem(
            fixture,
            "Set up the translation for Spanish → English in Settings first.");
        Assert.Equal(
            ["google-en-es", "google-en-es", "google-es-en"],
            fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_ValidSession_BuildsGraphWithoutStartingAnything()
    {
        var fixture = new FactoryFixture(ValidConfig());
        fixture.Secrets.Values["translation-en-es"] = "english-key";
        fixture.Secrets.Values["translation-es-en"] = "spanish-key";

        ICaptionSession created = fixture.Factory.Create();
        CaptionSession session = Assert.IsType<CaptionSession>(created);

        Assert.Empty(fixture.Starter.Calls);
        Assert.Equal(TimeSpan.FromMilliseconds(250), session.TickInterval);
        Assert.Equal(2, fixture.Providers.Created.Count);

        WorkerCaptionSource english = Field<WorkerCaptionSource>(session, "_english");
        WorkerCaptionSource spanish = Field<WorkerCaptionSource>(session, "_spanish");
        Assert.Equal(ConversationTracker.EnglishWorkerId, english.WorkerId);
        Assert.Equal(ConversationTracker.SpanishWorkerId, spanish.WorkerId);
        Assert.Equal(TimeSpan.FromSeconds(30), Field<TimeSpan>(english, "_startTimeout"));
        Assert.Equal(TimeSpan.FromSeconds(10), Field<TimeSpan>(english, "_stopTimeout"));
        Assert.Equal(TimeSpan.FromSeconds(30), Field<TimeSpan>(spanish, "_startTimeout"));
        Assert.Equal(TimeSpan.FromSeconds(10), Field<TimeSpan>(spanish, "_stopTimeout"));

        WorkerLauncher englishLauncher = Launcher(english);
        Assert.Equal(AppPath, Field<string>(englishLauncher, "_appPath"));
        Assert.Equal(ConversationTracker.EnglishWorkerId, Field<string>(englishLauncher, "_workerId"));
        Assert.Equal("en-US", Field<string>(englishLauncher, "_language"));
        Assert.Null(FieldValue(englishLauncher, "_sandboxieStartPath"));
        Assert.Null(FieldValue(englishLauncher, "_sandboxName"));

        WorkerLauncher spanishLauncher = Launcher(spanish);
        Assert.Equal(AppPath, Field<string>(spanishLauncher, "_appPath"));
        Assert.Equal(ConversationTracker.SpanishWorkerId, Field<string>(spanishLauncher, "_workerId"));
        Assert.Equal("es-MX", Field<string>(spanishLauncher, "_language"));
        Assert.Equal(SandboxiePath, Field<string>(spanishLauncher, "_sandboxieStartPath"));
        Assert.Equal(SandboxName, Field<string>(spanishLauncher, "_sandboxName"));

        TranslationPipeline englishPipeline = Field<TranslationPipeline>(session, "_englishToSpanish");
        TranslationPipeline spanishPipeline = Field<TranslationPipeline>(session, "_spanishToEnglish");
        Assert.Equal(
            new TranslationPipelineOptions("English", "Spanish", 3),
            Field<TranslationPipelineOptions>(englishPipeline, "_options"));
        Assert.Equal(
            new TranslationPipelineOptions("Spanish", "English", 5),
            Field<TranslationPipelineOptions>(spanishPipeline, "_options"));
        Assert.Same(
            fixture.Providers.Created[0],
            Field<ITranslationProvider>(englishPipeline, "_provider"));
        Assert.Same(
            fixture.Providers.Created[1],
            Field<ITranslationProvider>(spanishPipeline, "_provider"));
    }

    [Fact]
    public void Create_UsesConfiguredLanguagesThroughout()
    {
        AppConfig config = ValidConfig();
        config.FirstLanguage = "en-GB";
        config.SecondLanguage = "fr-FR";
        var fixture = new FactoryFixture(config);

        CaptionSession session = Assert.IsType<CaptionSession>(fixture.Factory.Create());

        WorkerCaptionSource english = Field<WorkerCaptionSource>(session, "_english");
        WorkerCaptionSource spanish = Field<WorkerCaptionSource>(session, "_spanish");
        Assert.Equal("en-GB", Field<string>(Launcher(english), "_language"));
        Assert.Equal("fr-FR", Field<string>(Launcher(spanish), "_language"));

        TranslationPipeline englishPipeline = Field<TranslationPipeline>(session, "_englishToSpanish");
        TranslationPipeline spanishPipeline = Field<TranslationPipeline>(session, "_spanishToEnglish");
        Assert.Equal(
            new TranslationPipelineOptions("English", "French", 3),
            Field<TranslationPipelineOptions>(englishPipeline, "_options"));
        Assert.Equal(
            new TranslationPipelineOptions("French", "English", 5),
            Field<TranslationPipelineOptions>(spanishPipeline, "_options"));

        PreviewTranslator englishPreview = Field<PreviewTranslator>(session, "_englishPreview");
        PreviewTranslator spanishPreview = Field<PreviewTranslator>(session, "_spanishPreview");
        Assert.Equal("English", Field<string>(englishPreview, "_sourceLanguage"));
        Assert.Equal("French", Field<string>(englishPreview, "_targetLanguage"));
        Assert.Equal("French", Field<string>(spanishPreview, "_sourceLanguage"));
        Assert.Equal("English", Field<string>(spanishPreview, "_targetLanguage"));
    }

    [Fact]
    public void Create_ReadsCurrentSettingsOnEveryCall()
    {
        var fixture = new FactoryFixture(ValidConfig());
        _ = fixture.Factory.Create();

        TranslationSettings settings = fixture.Config.TranslationWorkers[0].Translation;
        settings.BaseUrl = "https://changed.example.test/v2";
        settings.Model = "changed-model";
        settings.ContextSize = 9;
        settings.TimeoutSeconds = 21;
        _ = fixture.Factory.Create();

        Assert.Equal(2, fixture.Discovery.CallCount);
        Assert.Equal(4, fixture.Providers.Chat.Count);
        ChatProviderOptions changed = fixture.Providers.Chat[2];
        Assert.Equal(new Uri("https://changed.example.test/v2"), changed.BaseUrl);
        Assert.Equal("changed-model", changed.Model);
        Assert.Equal(TimeSpan.FromSeconds(21), changed.Timeout);
        Assert.Empty(fixture.Starter.Calls);
    }

    [Fact]
    public async Task Start_FakeStarterSeesEnglishHostLaunchAndFailureEndsStart()
    {
        var fixture = new FactoryFixture(ValidConfig());
        fixture.Starter.Exception = new InvalidOperationException("private launch details");
        ICaptionSession session = fixture.Factory.Create();

        WorkerLaunchException error = await Assert.ThrowsAsync<WorkerLaunchException>(
            () => session.StartAsync());

        Assert.Equal("The caption helper could not be started.", error.Message);
        Assert.DoesNotContain("private launch details", error.Message);
        StartCall call = Assert.Single(fixture.Starter.Calls);
        Assert.Equal(AppPath, call.Path);
        Assert.True(WorkerArguments.TryParse(call.Arguments, out WorkerArguments? parsed));
        WorkerArguments arguments = Assert.IsType<WorkerArguments>(parsed);
        Assert.Equal(ConversationTracker.EnglishWorkerId, arguments.WorkerId);
        Assert.Equal("en-US", arguments.Language);
        Assert.False(arguments.Sandboxed);
        Assert.DoesNotContain("--sandboxed", call.Arguments);

        await session.DisposeAsync();
    }

    [Fact]
    public void Create_AiModel_UsesTranslationKeysAndChatOptions()
    {
        var fixture = new FactoryFixture(ValidConfig());
        fixture.Secrets.Values["translation-en-es"] = "english-key";
        fixture.Secrets.Values["translation-es-en"] = "spanish-key";

        _ = fixture.Factory.Create();

        Assert.Equal(2, fixture.Providers.Chat.Count);
        Assert.Empty(fixture.Providers.Google);
        Assert.Empty(fixture.Providers.GoogleFree);
        ChatProviderOptions english = fixture.Providers.Chat[0];
        Assert.Equal(new Uri("https://en.example.test/v1"), english.BaseUrl);
        Assert.Equal("model-en", english.Model);
        Assert.Equal("english-key", english.ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(11), english.Timeout);
        Assert.Equal(0.1, english.Temperature);
        ChatProviderOptions spanish = fixture.Providers.Chat[1];
        Assert.Equal(new Uri("https://es.example.test/v1"), spanish.BaseUrl);
        Assert.Equal("model-es", spanish.Model);
        Assert.Equal("spanish-key", spanish.ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(13), spanish.Timeout);
        Assert.Equal(0.3, spanish.Temperature);
        Assert.Equal(
            ["translation-en-es", "translation-es-en"],
            fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_Google_UsesGoogleKeysAndOptions()
    {
        var fixture = new FactoryFixture(ValidConfig(
            TranslationServiceKind.Google,
            TranslationServiceKind.Google));
        fixture.Secrets.Values["google-en-es"] = "english-google-key";
        fixture.Secrets.Values["google-es-en"] = "spanish-google-key";

        _ = fixture.Factory.Create();

        Assert.Empty(fixture.Providers.Chat);
        Assert.Equal(2, fixture.Providers.Google.Count);
        Assert.Empty(fixture.Providers.GoogleFree);
        Assert.Equal("english-google-key", fixture.Providers.Google[0].ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(11), fixture.Providers.Google[0].Timeout);
        Assert.Equal("spanish-google-key", fixture.Providers.Google[1].ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(13), fixture.Providers.Google[1].Timeout);
        Assert.Equal(
            ["google-en-es", "google-es-en"],
            fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_GoogleFree_UsesTimeoutsWithoutReadingKeys()
    {
        var fixture = new FactoryFixture(ValidConfig(
            TranslationServiceKind.GoogleFree,
            TranslationServiceKind.GoogleFree));

        _ = fixture.Factory.Create();

        Assert.Empty(fixture.Providers.Chat);
        Assert.Empty(fixture.Providers.Google);
        Assert.Equal(
            [TimeSpan.FromSeconds(11), TimeSpan.FromSeconds(13)],
            fixture.Providers.GoogleFree);
        Assert.Empty(fixture.Secrets.GetNames);
    }

    [Fact]
    public void Create_OriginalOnlyWithoutTranslationSetup_UsesUnavailableProviders()
    {
        AppConfig config = InvalidConfig();
        config.CaptionView = CaptionView.OriginalOnly;
        var fixture = new FactoryFixture(config);

        CaptionSession session = Assert.IsType<CaptionSession>(fixture.Factory.Create());

        Assert.Empty(fixture.Providers.Created);
        TranslationPipeline english = Field<TranslationPipeline>(session, "_englishToSpanish");
        TranslationPipeline spanish = Field<TranslationPipeline>(session, "_spanishToEnglish");
        Assert.IsType<UnavailableTranslationProvider>(Field<ITranslationProvider>(english, "_provider"));
        Assert.IsType<UnavailableTranslationProvider>(Field<ITranslationProvider>(spanish, "_provider"));
    }

    [Fact]
    public void Create_OriginalOnlyWithOneConfiguredWorker_UsesItsRealProvider()
    {
        AppConfig config = ValidConfig();
        config.CaptionView = CaptionView.OriginalOnly;
        config.TranslationWorkers[1].Translation.Model = string.Empty;
        var fixture = new FactoryFixture(config);
        fixture.Secrets.Values["translation-en-es"] = "english-key";

        CaptionSession session = Assert.IsType<CaptionSession>(fixture.Factory.Create());

        Assert.Single(fixture.Providers.Created);
        TranslationPipeline english = Field<TranslationPipeline>(session, "_englishToSpanish");
        TranslationPipeline spanish = Field<TranslationPipeline>(session, "_spanishToEnglish");
        Assert.Same(
            fixture.Providers.Created[0],
            Field<ITranslationProvider>(english, "_provider"));
        Assert.IsType<UnavailableTranslationProvider>(Field<ITranslationProvider>(spanish, "_provider"));
    }

    [Fact]
    public void Create_OriginalOnlyWithMissingGoogleKey_UsesUnavailableProviders()
    {
        AppConfig config = ValidConfig(
            TranslationServiceKind.Google,
            TranslationServiceKind.Google);
        config.CaptionView = CaptionView.OriginalOnly;
        var fixture = new FactoryFixture(config);

        CaptionSession session = Assert.IsType<CaptionSession>(fixture.Factory.Create());

        Assert.Empty(fixture.Providers.Created);
        TranslationPipeline english = Field<TranslationPipeline>(session, "_englishToSpanish");
        TranslationPipeline spanish = Field<TranslationPipeline>(session, "_spanishToEnglish");
        Assert.IsType<UnavailableTranslationProvider>(Field<ITranslationProvider>(english, "_provider"));
        Assert.IsType<UnavailableTranslationProvider>(Field<ITranslationProvider>(spanish, "_provider"));
        Assert.Equal(["google-en-es", "google-es-en"], fixture.Secrets.GetNames);
    }

    [Theory]
    [InlineData(CaptionView.Both)]
    [InlineData(CaptionView.TranslationOnly)]
    public void Create_ViewsRequiringTranslation_StillThrow(CaptionView view)
    {
        AppConfig config = InvalidConfig();
        config.CaptionView = view;
        var fixture = new FactoryFixture(config);

        AssertProblem(
            fixture,
            "Set up the translation for English → Spanish in Settings first.");
    }

    [Fact]
    public void Create_OriginalOnlyWithMissingSandbox_StillThrows()
    {
        AppConfig config = InvalidConfig();
        config.CaptionView = CaptionView.OriginalOnly;
        config.TranslationWorkers[1].SandboxName = null;
        var fixture = new FactoryFixture(config);

        AssertProblem(fixture, "Choose a sandbox in Settings first.");
    }

    [Fact]
    public void Create_OriginalOnlyWithEqualLanguages_StillThrows()
    {
        AppConfig config = ValidConfig();
        config.CaptionView = CaptionView.OriginalOnly;
        config.SecondLanguage = config.FirstLanguage;
        var fixture = new FactoryFixture(config);

        AssertProblem(fixture, "Choose two different languages first.");
    }

    [Fact]
    public async Task UnavailableTranslationProvider_ReturnsMessageAndHonoursCancellation()
    {
        const string message = "Set up the translation in Settings, then press Stop and Start.";
        var provider = new UnavailableTranslationProvider(message);
        var request = new TranslationRequest("Hello", "English", "Spanish", []);

        TranslationResult result = await provider.TranslateAsync(request);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Text);
        Assert.Equal(message, result.Error);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => provider.TranslateAsync(request, cts.Token));
        Assert.False(typeof(IPreloadableProvider).IsAssignableFrom(provider.GetType()));
    }

    private static void AssertProblem(FactoryFixture fixture, string expected)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => fixture.Factory.Create());
        Assert.Equal(expected, error.Message);
        Assert.Empty(fixture.Starter.Calls);
        Assert.Empty(fixture.Providers.Created);
    }

    private static ComponentInfo FoundComponent(string path) =>
        new(true, path, "1.0", "found.");

    private static EnvironmentReport ValidReport() => new(
        FoundComponent(@"X:\Fake\LiveCaptions.exe"),
        FoundComponent(SandboxiePath),
        new SandboxList(true, [SandboxName], "One sandbox was found."));

    private static AppConfig InvalidConfig()
    {
        AppConfig config = AppConfig.CreateDefault(@"X:\data");
        config.TranslationWorkers[1].SandboxName = SandboxName;
        return config;
    }

    private static AppConfig ValidConfig(
        TranslationServiceKind englishService = TranslationServiceKind.AiModel,
        TranslationServiceKind spanishService = TranslationServiceKind.AiModel)
    {
        AppConfig config = AppConfig.CreateDefault(@"X:\data");
        config.TranslationWorkers[1].SandboxName = SandboxName;
        Configure(config.TranslationWorkers[0], englishService, "en", 3, 11, 0.1);
        Configure(config.TranslationWorkers[1], spanishService, "es", 5, 13, 0.3);
        return config;
    }

    private static void Configure(
        WorkerConfiguration worker,
        TranslationServiceKind service,
        string suffix,
        int contextSize,
        int timeoutSeconds,
        double temperature)
    {
        TranslationSettings settings = worker.Translation;
        settings.Service = service;
        settings.ContextSize = contextSize;
        settings.TimeoutSeconds = timeoutSeconds;
        settings.Temperature = temperature;
        if (service == TranslationServiceKind.AiModel)
        {
            settings.BaseUrl = $"https://{suffix}.example.test/v1";
            settings.Model = $"model-{suffix}";
        }
    }

    private static WorkerLauncher Launcher(WorkerCaptionSource source)
    {
        var launch = Field<Func<WorkerLaunch, CancellationToken, Task>>(source, "_launch");
        return Assert.IsType<WorkerLauncher>(launch.Target);
    }

    private static T Field<T>(object target, string name) =>
        (T)FieldValue(target, name)!;

    private static object? FieldValue(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Missing field {name}.");
        return field.GetValue(target);
    }

    private sealed class FactoryFixture
    {
        public FactoryFixture(AppConfig? config = null, EnvironmentReport? report = null)
        {
            Config = config ?? ValidConfig();
            Discovery = new FakeDiscovery(report ?? ValidReport());
            Factory = new CaptionSessionFactory(
                Config,
                Secrets,
                Discovery,
                Starter,
                AppPath,
                Providers.CreateChat,
                Providers.CreateGoogle,
                Providers.CreateGoogleFree,
                TimeProvider.System);
        }

        public AppConfig Config { get; }

        public FakeSecretStore Secrets { get; } = new();

        public FakeDiscovery Discovery { get; }

        public FakeStarter Starter { get; } = new();

        public ProviderRecorder Providers { get; } = new();

        public CaptionSessionFactory Factory { get; }
    }

    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        public FakeDiscovery(EnvironmentReport report) => Report = report;

        public EnvironmentReport Report { get; set; }

        public int CallCount { get; private set; }

        public EnvironmentReport Discover()
        {
            CallCount++;
            return Report;
        }
    }

    private sealed class FakeSecretStore : ISecretStore
    {
        public Dictionary<string, string> Values { get; } = new();

        public List<string> GetNames { get; } = [];

        public string? Get(string name)
        {
            GetNames.Add(name);
            return Values.GetValueOrDefault(name);
        }

        public void Set(string name, string value) => Values[name] = value;

        public void Remove(string name) => Values.Remove(name);
    }

    private sealed record StartCall(string Path, string[] Arguments);

    private sealed class FakeStarter : IProcessStarter
    {
        public List<StartCall> Calls { get; } = [];

        public Exception? Exception { get; set; }

        public int Start(string path, IReadOnlyList<string> arguments)
        {
            Calls.Add(new StartCall(path, arguments.ToArray()));
            if (Exception is not null)
            {
                throw Exception;
            }

            return 1234;
        }
    }

    private sealed class ProviderRecorder
    {
        public List<ChatProviderOptions> Chat { get; } = [];

        public List<GoogleProviderOptions> Google { get; } = [];

        public List<TimeSpan> GoogleFree { get; } = [];

        public List<FakeProvider> Created { get; } = [];

        public ITranslationProvider CreateChat(ChatProviderOptions options)
        {
            Chat.Add(options);
            return Add();
        }

        public ITranslationProvider CreateGoogle(GoogleProviderOptions options)
        {
            Google.Add(options);
            return Add();
        }

        public ITranslationProvider CreateGoogleFree(TimeSpan timeout)
        {
            GoogleFree.Add(timeout);
            return Add();
        }

        private FakeProvider Add()
        {
            var provider = new FakeProvider();
            Created.Add(provider);
            return provider;
        }
    }

    private sealed class FakeProvider : ITranslationProvider
    {
        public Task<TranslationResult> TranslateAsync(
            TranslationRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(TranslationResult.Fail("No translation request was expected."));
    }
}
