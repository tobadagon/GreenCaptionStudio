using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;
using CaptionStudio.App.Services.Workers;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// Builds a caption session from the current saved settings. Creating a session
/// only validates and wires its services; <see cref="ICaptionSession.StartAsync"/>
/// is the operation that launches the workers.
/// </summary>
public sealed class CaptionSessionFactory
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private const string UnavailableTranslationMessage =
        "Set up the translation in Settings, then press Stop and Start.";

    private readonly AppConfig _config;
    private readonly ISecretStore _secrets;
    private readonly IEnvironmentDiscovery _discovery;
    private readonly IProcessStarter _starter;
    private readonly string _appPath;
    private readonly Func<ChatProviderOptions, ITranslationProvider> _createProvider;
    private readonly Func<GoogleProviderOptions, ITranslationProvider> _createGoogleProvider;
    private readonly Func<TimeSpan, ITranslationProvider> _createGoogleFreeProvider;
    private readonly TimeProvider _time;

    public CaptionSessionFactory(
        AppConfig config,
        ISecretStore secrets,
        IEnvironmentDiscovery discovery,
        IProcessStarter starter,
        string appPath,
        Func<ChatProviderOptions, ITranslationProvider> createProvider,
        Func<GoogleProviderOptions, ITranslationProvider> createGoogleProvider,
        Func<TimeSpan, ITranslationProvider> createGoogleFreeProvider,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentNullException.ThrowIfNull(appPath);
        ArgumentNullException.ThrowIfNull(createProvider);
        ArgumentNullException.ThrowIfNull(createGoogleProvider);
        ArgumentNullException.ThrowIfNull(createGoogleFreeProvider);
        ArgumentNullException.ThrowIfNull(time);

        _config = config;
        _secrets = secrets;
        _discovery = discovery;
        _starter = starter;
        _appPath = appPath;
        _createProvider = createProvider;
        _createGoogleProvider = createGoogleProvider;
        _createGoogleFreeProvider = createGoogleFreeProvider;
        _time = time;
    }

    /// <summary>Creates a new session without starting either worker.</summary>
    public ICaptionSession Create()
    {
        CaptionLanguage? first = CaptionLanguages.Find(_config.FirstLanguage);
        CaptionLanguage? second = CaptionLanguages.Find(_config.SecondLanguage);
        if (first is null || second is null ||
            string.Equals(first.Language, second.Language, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose two different languages first.");
        }

        WorkerConfiguration englishWorker = Worker(TranslationDirection.EnglishToSpanish);
        WorkerConfiguration spanishWorker = Worker(TranslationDirection.SpanishToEnglish);
        EnvironmentReport environment = _discovery.Discover();

        if (!environment.LiveCaptions.IsFound)
        {
            throw new InvalidOperationException(environment.LiveCaptions.Detail);
        }

        if (!environment.SandboxiePlus.IsFound)
        {
            throw new InvalidOperationException(environment.SandboxiePlus.Detail);
        }

        string? sandboxName = spanishWorker.SandboxName;
        if (string.IsNullOrWhiteSpace(sandboxName))
        {
            throw new InvalidOperationException("Choose a sandbox in Settings first.");
        }

        if (!environment.Sandboxes.IsReadable)
        {
            throw new InvalidOperationException(
                "Sandboxie-Plus is not set up yet. Open it once from the Start menu, then choose a sandbox in Settings.");
        }

        if (!environment.Sandboxes.Names.Contains(sandboxName))
        {
            throw new InvalidOperationException(
                $"The sandbox {sandboxName} was not found. Choose another one in Settings.");
        }

        // Validate in display order. Besides producing the first useful error,
        // this avoids reading a later worker's key after an earlier failure.
        bool originalOnly = _config.CaptionView == CaptionView.OriginalOnly;
        WorkerValidation englishValidation = ValidateWorker(englishWorker, originalOnly);
        WorkerValidation spanishValidation = ValidateWorker(spanishWorker, originalOnly);

        ITranslationProvider englishProvider = CreateProvider(englishWorker, englishValidation);
        ITranslationProvider spanishProvider = CreateProvider(spanishWorker, spanishValidation);

        var englishLauncher = new WorkerLauncher(
            _starter,
            _appPath,
            ConversationTracker.EnglishWorkerId,
            first.Code,
            sandboxieStartPath: null,
            sandboxName: null);
        var spanishLauncher = new WorkerLauncher(
            _starter,
            _appPath,
            ConversationTracker.SpanishWorkerId,
            second.Code,
            environment.SandboxiePlus.Path,
            sandboxName);

        var englishSource = new WorkerCaptionSource(
            ConversationTracker.EnglishWorkerId,
            englishLauncher.LaunchAsync,
            StartTimeout,
            StopTimeout);
        var spanishSource = new WorkerCaptionSource(
            ConversationTracker.SpanishWorkerId,
            spanishLauncher.LaunchAsync,
            StartTimeout,
            StopTimeout);

        var englishToSpanish = new TranslationPipeline(
            englishProvider,
            new TranslationPipelineOptions(
                first.TranslationName,
                second.TranslationName,
                englishWorker.Translation.ContextSize),
            _time);
        var spanishToEnglish = new TranslationPipeline(
            spanishProvider,
            new TranslationPipelineOptions(
                second.TranslationName,
                first.TranslationName,
                spanishWorker.Translation.ContextSize),
            _time);

        var englishPreview = new PreviewTranslator(
            englishProvider,
            first.TranslationName,
            second.TranslationName,
            _time,
            TimeSpan.FromMilliseconds(700),
            TimeSpan.FromSeconds(5),
            4,
            TimeSpan.FromSeconds(2));
        var spanishPreview = new PreviewTranslator(
            spanishProvider,
            second.TranslationName,
            first.TranslationName,
            _time,
            TimeSpan.FromMilliseconds(700),
            TimeSpan.FromSeconds(5),
            4,
            TimeSpan.FromSeconds(2));

        return new CaptionSession(
            englishSource,
            spanishSource,
            englishToSpanish,
            spanishToEnglish,
            first.Language == "en" && second.Language == "es"
                ? new ConversationTracker()
                : new ConversationTracker(LanguageScorer.TryCreate(first.Language, second.Language)),
            _time,
            TickInterval,
            englishPreview,
            spanishPreview);
    }

    private WorkerConfiguration Worker(TranslationDirection direction) =>
        _config.TranslationWorkers.First(worker => worker.Direction == direction);

    private WorkerValidation ValidateWorker(WorkerConfiguration worker, bool allowUnavailable)
    {
        TranslationSettings settings = worker.Translation;
        if (!settings.IsConfigured || settings.Validate().Count > 0)
        {
            if (allowUnavailable)
            {
                return new(false, null);
            }

            throw TranslationProblem(worker);
        }

        if (settings.Service != TranslationServiceKind.Google)
        {
            return new(true, null);
        }

        string? key = _secrets.Get("google-" + worker.Id);
        if (string.IsNullOrWhiteSpace(key))
        {
            if (allowUnavailable)
            {
                return new(false, null);
            }

            throw TranslationProblem(worker);
        }

        return new(true, key);
    }

    private ITranslationProvider CreateProvider(WorkerConfiguration worker, WorkerValidation validation)
    {
        if (!validation.IsAvailable)
        {
            return new UnavailableTranslationProvider(UnavailableTranslationMessage);
        }

        TranslationSettings settings = worker.Translation;
        TimeSpan timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);

        return settings.Service switch
        {
            TranslationServiceKind.Google => _createGoogleProvider(new GoogleProviderOptions
            {
                ApiKey = validation.GoogleKey!,
                Timeout = timeout,
            }),
            TranslationServiceKind.GoogleFree => _createGoogleFreeProvider(timeout),
            _ => _createProvider(new ChatProviderOptions
            {
                BaseUrl = new Uri(settings.BaseUrl),
                Model = settings.Model,
                PromptTemplate = settings.PromptTemplate,
                Temperature = settings.Temperature,
                Timeout = timeout,
                ApiKey = _secrets.Get("translation-" + worker.Id),
            }),
        };
    }

    private InvalidOperationException TranslationProblem(WorkerConfiguration worker)
    {
        var (first, second) = CaptionLanguages.PairFor(_config.FirstLanguage, _config.SecondLanguage);
        var (source, target) = worker.Direction switch
        {
            TranslationDirection.EnglishToSpanish => (first, second),
            TranslationDirection.SpanishToEnglish => (second, first),
            _ => throw new InvalidOperationException("Unknown translation direction."),
        };
        return new($"Set up the translation for {source.ShortName} → {target.ShortName} in Settings first.");
    }

    private sealed record WorkerValidation(bool IsAvailable, string? GoogleKey);
}
