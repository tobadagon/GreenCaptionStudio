using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for the translation settings of one worker: which service to
/// use and, for an AI model, the endpoint, the model, the prompt template and
/// the sampling knobs, plus the encrypted API key. One instance edits exactly
/// one direction; the two directions never share state.
///
/// The editable properties are notifying copies: editing them changes nothing
/// until <see cref="SaveAsync"/> runs. The stored API key is never placed in
/// a property — <see cref="HasStoredKey"/> only says that one exists — and no
/// key ever reaches <see cref="Message"/>, <see cref="Problems"/>,
/// <see cref="Warnings"/> or an escaping exception. Creating the view model
/// saves nothing, decrypts nothing for display and touches no network; the
/// network is used only by <see cref="TestAsync"/>.
///
/// The encrypted key is stored under a per-service name: an AI model's key
/// under <c>translation-&lt;worker id&gt;</c>, a Google key under
/// <c>google-&lt;worker id&gt;</c>. The free Google service has no key at
/// all. Changing the service clears the typed key and the message, and
/// <see cref="HasStoredKey"/> follows the newly selected service.
/// </summary>
public sealed class TranslationSettingsViewModel : ViewModelBase
{
    private const string SavedMessage = "Saved.";
    private const string SaveFailedMessage = "The settings could not be saved.";
    private const string RemoveKeyMessage = "The API key was removed.";
    private const string RemoveKeyFailedMessage = "The API key could not be removed.";
    private const string TestFailedMessage = "The test failed.";
    private const string SentOffThisComputerWarning = "Caption text will be sent to {0}.";
    private const string KeyOverHttpWarning = "The API key would be sent without encryption. Use an https address.";
    private const string GoogleWarning = "Caption text will be sent to Google.";
    private const string MissingGoogleKeyProblem = "Enter a Google API key.";

    private const string AiModelKeyPrefix = "translation-";
    private const string GoogleKeyPrefix = "google-";

    private readonly AppConfig _config;
    private readonly WorkerConfiguration _worker;
    private readonly IConfigStore _configStore;
    private readonly ISecretStore _secrets;
    private readonly Func<ChatProviderOptions, ITranslationProvider> _createProvider;
    private readonly Func<GoogleProviderOptions, ITranslationProvider> _createGoogleProvider;
    private readonly Func<TimeSpan, ITranslationProvider> _createGoogleFreeProvider;
    private readonly RelayCommand _saveCommand;
    private readonly RelayCommand _removeKeyCommand;
    private readonly RelayCommand _resetPromptCommand;
    private readonly RelayCommand _testCommand;

    private TranslationServiceKind _service;
    private string _baseUrl;
    private string _model;
    private string _promptTemplate;
    private double _temperature;
    private int _contextSize;
    private int _timeoutSeconds;
    private string _newApiKey = string.Empty;
    private bool _hasStoredKey;
    private IReadOnlyList<string> _problems = [];
    private IReadOnlyList<string> _warnings = [];
    private bool _hasChanges;
    private bool _isBusy;
    private string _message = string.Empty;

    public TranslationSettingsViewModel(
        AppConfig config,
        WorkerConfiguration worker,
        IConfigStore configStore,
        ISecretStore secrets,
        Func<ChatProviderOptions, ITranslationProvider> createProvider,
        Func<GoogleProviderOptions, ITranslationProvider> createGoogleProvider,
        Func<TimeSpan, ITranslationProvider> createGoogleFreeProvider)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(createProvider);
        ArgumentNullException.ThrowIfNull(createGoogleProvider);
        ArgumentNullException.ThrowIfNull(createGoogleFreeProvider);

        _config = config;
        _worker = worker;
        _configStore = configStore;
        _secrets = secrets;
        _createProvider = createProvider;
        _createGoogleProvider = createGoogleProvider;
        _createGoogleFreeProvider = createGoogleFreeProvider;
        _service = worker.Translation.Service;

        _baseUrl = worker.Translation.BaseUrl;
        _model = worker.Translation.Model;
        _promptTemplate = worker.Translation.PromptTemplate;
        _temperature = worker.Translation.Temperature;
        _contextSize = worker.Translation.ContextSize;
        _timeoutSeconds = worker.Translation.TimeoutSeconds;

        // The stored key is only checked for existence. Its value is never
        // read into any property, so it cannot leak into the UI or a message.
        // The free Google service has no key at all, so nothing is looked up.
        _hasStoredKey = _service != TranslationServiceKind.GoogleFree
            && !string.IsNullOrWhiteSpace(secrets.Get(SecretName));

        // The commands are created before the first validation so the
        // CanExecute notifications below have somewhere to go.
        _saveCommand = new RelayCommand(() => _ = SaveAsync(), () => !IsBusy && HasChanges && Problems.Count == 0);
        _removeKeyCommand = new RelayCommand(RemoveKey, () => !IsBusy && HasStoredKey);
        _resetPromptCommand = new RelayCommand(ResetPrompt, () => !IsBusy);
        _testCommand = new RelayCommand(() => _ = TestAsync(), () => !IsBusy && Problems.Count == 0);

        RefreshValidation();
    }

    /// <summary>The configured source and target languages, shown as the settings title.</summary>
    public string Title
    {
        get
        {
            var (source, target) = LanguagePair();
            return $"{source.ShortName} → {target.ShortName}";
        }
    }

    /// <summary>Refreshes the language-dependent title.</summary>
    public void RefreshLanguages() => OnPropertyChanged(nameof(Title));

    private (CaptionLanguage Source, CaptionLanguage Target) LanguagePair()
    {
        var (first, second) = CaptionLanguages.PairFor(_config.FirstLanguage, _config.SecondLanguage);
        return _worker.Direction switch
        {
            TranslationDirection.EnglishToSpanish => (first, second),
            TranslationDirection.SpanishToEnglish => (second, first),
            _ => throw new InvalidOperationException("Unknown translation direction."),
        };
    }

    /// <summary>
    /// The encrypted store name of the selected service's key: an AI model's
    /// key lives under <c>translation-&lt;worker id&gt;</c>, a Google key
    /// under <c>google-&lt;worker id&gt;</c>. The two never mix. The free
    /// Google service has no key, so this name is never used for it.
    /// </summary>
    private string SecretName => (_service == TranslationServiceKind.Google
        ? GoogleKeyPrefix
        : AiModelKeyPrefix) + _worker.Id;

    /// <summary>
    /// Which translation service the edited settings use. Changing the
    /// service clears the typed key (it belonged to the previous service) and
    /// the message (it described the previous service's result), and
    /// <see cref="HasStoredKey"/> follows the newly selected service's stored
    /// key. The address, model and instructions are kept either way.
    /// </summary>
    public TranslationServiceKind Service
    {
        get => _service;
        set
        {
            if (SetProperty(ref _service, value))
            {
                // A key typed for one service must never be stored under the
                // other service's name, so the typed key is dropped.
                if (_newApiKey.Length > 0)
                {
                    _newApiKey = string.Empty;
                    OnPropertyChanged(nameof(NewApiKey));
                }

                // A message from a test or save belongs to the service that
                // was selected when it was written; after a switch the page
                // must not still show the other service's result.
                Message = string.Empty;

                // The stored key exists per service; the flag must follow the
                // newly selected service. The free Google service has no key.
                HasStoredKey = _service != TranslationServiceKind.GoogleFree
                    && !string.IsNullOrWhiteSpace(_secrets.Get(SecretName));

                RefreshValidation();
            }
        }
    }

    /// <summary>The endpoint address, edited before Save.</summary>
    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            if (SetProperty(ref _baseUrl, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>The model name, edited before Save.</summary>
    public string Model
    {
        get => _model;
        set
        {
            if (SetProperty(ref _model, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>The prompt template, edited before Save.</summary>
    public string PromptTemplate
    {
        get => _promptTemplate;
        set
        {
            if (SetProperty(ref _promptTemplate, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>The sampling temperature (0 to 2), edited before Save.</summary>
    public double Temperature
    {
        get => _temperature;
        set
        {
            if (SetProperty(ref _temperature, value))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>The context size in sentences (0 to 20), edited before Save.</summary>
    public int ContextSize
    {
        get => _contextSize;
        set
        {
            if (SetProperty(ref _contextSize, value))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>The request timeout in seconds (1 to 120), edited before Save.</summary>
    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set
        {
            if (SetProperty(ref _timeoutSeconds, value))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>
    /// The key the user typed. It is only stored encrypted on Save; the
    /// previously stored key is never placed here.
    /// </summary>
    public string NewApiKey
    {
        get => _newApiKey;
        set
        {
            if (SetProperty(ref _newApiKey, value ?? string.Empty))
            {
                RefreshValidation();
            }
        }
    }

    /// <summary>Whether an encrypted key is stored. The key itself is never exposed.</summary>
    public bool HasStoredKey
    {
        get => _hasStoredKey;
        private set
        {
            if (SetProperty(ref _hasStoredKey, value))
            {
                _removeKeyCommand.RaiseCanExecuteChanged();
                RefreshChanges();
            }
        }
    }

    /// <summary>The problems with the edited values; empty when they are valid.</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (SetProperty(ref _problems, value))
            {
                _saveCommand.RaiseCanExecuteChanged();
                _testCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Privacy warnings about the edited address; empty when there are none.</summary>
    public IReadOnlyList<string> Warnings
    {
        get => _warnings;
        private set => SetProperty(ref _warnings, value);
    }

    /// <summary>Whether the edited values differ from the stored ones, or a new key was typed.</summary>
    public bool HasChanges
    {
        get => _hasChanges;
        private set
        {
            if (SetProperty(ref _hasChanges, value))
            {
                _saveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Whether a save or a test is running.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                _saveCommand.RaiseCanExecuteChanged();
                _removeKeyCommand.RaiseCanExecuteChanged();
                _resetPromptCommand.RaiseCanExecuteChanged();
                _testCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Status or error text. It never contains an API key.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value ?? string.Empty);
    }

    /// <summary>Stores the edited values and the typed key, encrypted.</summary>
    public ICommand SaveCommand => _saveCommand;

    /// <summary>Removes the stored key. The typed key is the user's unsaved text and stays.</summary>
    public ICommand RemoveKeyCommand => _removeKeyCommand;

    /// <summary>Restores the default prompt template.</summary>
    public ICommand ResetPromptCommand => _resetPromptCommand;

    /// <summary>Translates one fixed sentence to prove the settings work. Saves nothing.</summary>
    public ICommand TestCommand => _testCommand;

    /// <summary>
    /// Writes the typed key (trimmed) to the encrypted store, copies the
    /// edited values into the worker's settings and saves the configuration.
    /// On failure the worker's old values are restored while the user's edits
    /// stay visible; a key that was stored stays stored. Returns the task so
    /// tests can await it.
    /// </summary>
    public async Task SaveAsync()
    {
        if (IsBusy || !HasChanges || Problems.Count != 0)
        {
            return;
        }

        IsBusy = true;
        Message = string.Empty;

        // The old values are copied first so they can be restored if the
        // save fails. TranslationSettings has only settable properties,
        // so the same object is updated in place.
        var saved = new TranslationSettings
        {
            Service = _worker.Translation.Service,
            BaseUrl = _worker.Translation.BaseUrl,
            Model = _worker.Translation.Model,
            PromptTemplate = _worker.Translation.PromptTemplate,
            Temperature = _worker.Translation.Temperature,
            ContextSize = _worker.Translation.ContextSize,
            TimeoutSeconds = _worker.Translation.TimeoutSeconds,
        };

        try
        {
            var typedKey = _newApiKey.Trim();

            // The free Google service has no key: nothing is ever written to
            // the secret store for it, even if a key was typed before the
            // service was switched (the switch clears the typed key anyway).
            if (typedKey.Length > 0 && _service != TranslationServiceKind.GoogleFree)
            {
                // The key is stored under the selected service's name.
                _secrets.Set(SecretName, typedKey);

                // The key is stored now, even if the configuration save below
                // then fails; HasStoredKey must reflect that.
                HasStoredKey = true;
            }

            _worker.Translation.Service = _service;
            _worker.Translation.BaseUrl = _baseUrl;
            _worker.Translation.Model = _model;
            _worker.Translation.PromptTemplate = _promptTemplate;
            _worker.Translation.Temperature = _temperature;
            _worker.Translation.ContextSize = _contextSize;
            _worker.Translation.TimeoutSeconds = _timeoutSeconds;

            await _configStore.SaveAsync(_config);

            _newApiKey = string.Empty;
            OnPropertyChanged(nameof(NewApiKey));
            Message = SavedMessage;
            RefreshChanges();
        }
        catch
        {
            // Restore the stored worker settings; keep the user's edits visible
            // so nothing they typed is lost.
            _worker.Translation.Service = saved.Service;
            _worker.Translation.BaseUrl = saved.BaseUrl;
            _worker.Translation.Model = saved.Model;
            _worker.Translation.PromptTemplate = saved.PromptTemplate;
            _worker.Translation.Temperature = saved.Temperature;
            _worker.Translation.ContextSize = saved.ContextSize;
            _worker.Translation.TimeoutSeconds = saved.TimeoutSeconds;
            Message = SaveFailedMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Translates one fixed sentence with the EDITED values and the typed key
    /// (or the stored key). Nothing is saved and the key never appears in any
    /// message. Returns the task so tests can await it.
    /// </summary>
    public async Task TestAsync()
    {
        if (IsBusy || Problems.Count != 0)
        {
            return;
        }

        IsBusy = true;
        Message = string.Empty;
        try
        {
            var typedKey = _newApiKey.Trim();

            // The fixed sentence is in the worker's source language.
            var (source, target) = LanguagePair();
            var request = new TranslationRequest(
                CaptionLanguages.TestSentence(source),
                source.TranslationName,
                target.TranslationName,
                Context: Array.Empty<TranslationContextItem>());

            TranslationResult result;
            if (_service == TranslationServiceKind.Google)
            {
                // Google has no address or model; only the key and the
                // timeout are sent. The stored key is used only when no new
                // one was typed, and its value never reaches a message.
                var apiKey = typedKey.Length > 0 ? typedKey : (_hasStoredKey ? _secrets.Get(SecretName) : null);
                var googleOptions = new GoogleProviderOptions
                {
                    ApiKey = apiKey ?? string.Empty,
                    Timeout = TimeSpan.FromSeconds(_timeoutSeconds),
                };

                result = await _createGoogleProvider(googleOptions).TranslateAsync(request);
            }
            else if (_service == TranslationServiceKind.GoogleFree)
            {
                // The free service has no key and no address; only the
                // timeout bounds the exchange.
                result = await _createGoogleFreeProvider(TimeSpan.FromSeconds(_timeoutSeconds)).TranslateAsync(request);
            }
            else
            {
                var options = new ChatProviderOptions
                {
                    BaseUrl = new Uri(_baseUrl),
                    Model = _model,
                    PromptTemplate = _promptTemplate,
                    Temperature = _temperature,
                    Timeout = TimeSpan.FromSeconds(_timeoutSeconds),
                    ApiKey = typedKey.Length > 0 ? typedKey : null,
                };

                // The stored key is used only when no new one was typed. Its
                // value never reaches a message or an escaping exception.
                if (options.ApiKey is null && _hasStoredKey)
                {
                    options.ApiKey = _secrets.Get(SecretName);
                }

                ITranslationProvider provider = _createProvider(options);
                if (provider is IPreloadableProvider preloadable)
                {
                    await preloadable.PreloadAsync(CancellationToken.None);
                }

                result = await provider.TranslateAsync(request);
            }

            if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.Text))
            {
                Message = "Working. Test translation: " + result.Text;
            }
            else
            {
                Message = result.Error ?? TestFailedMessage;
            }
        }
        catch
        {
            // A failing provider must never leak its exception text (which
            // could contain request details) into the message.
            Message = TestFailedMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RemoveKey()
    {
        if (IsBusy || !_hasStoredKey)
        {
            return;
        }

        try
        {
            _secrets.Remove(SecretName);
        }
        catch
        {
            // A failing secret store must not crash the app; the stored key
            // stays and the message says so.
            Message = RemoveKeyFailedMessage;
            return;
        }

        HasStoredKey = false;
        RefreshValidation();
        Message = RemoveKeyMessage;
    }

    private void ResetPrompt()
    {
        if (IsBusy)
        {
            return;
        }

        PromptTemplate = ChatProviderOptions.DefaultPromptTemplate;
    }

    private void RefreshValidation()
    {
        var settings = new TranslationSettings
        {
            Service = _service,
            BaseUrl = _baseUrl,
            Model = _model,
            PromptTemplate = _promptTemplate,
            Temperature = _temperature,
            ContextSize = _contextSize,
            TimeoutSeconds = _timeoutSeconds,
        };

        var problems = new List<string>(settings.Validate());

        if (_service == TranslationServiceKind.Google
            && _newApiKey.Trim().Length == 0
            && !_hasStoredKey)
        {
            // Google works with the user's own key only; without one the
            // settings are incomplete, so Save and Test stay disabled.
            // The free Google service needs no key, so it is never listed.
            problems.Add(MissingGoogleKeyProblem);
        }

        Problems = problems;
        Warnings = ComputeWarnings(settings);
        RefreshChanges();
    }

    private IReadOnlyList<string> ComputeWarnings(TranslationSettings settings)
    {
        var warnings = new List<string>();
        if (Problems.Count != 0)
        {
            return warnings;
        }

        if (settings.Service == TranslationServiceKind.Google
            || settings.Service == TranslationServiceKind.GoogleFree)
        {
            // Both Google services are always online; the address warnings
            // about this computer's endpoint do not apply.
            warnings.Add(GoogleWarning);
            return warnings;
        }

        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return warnings;
        }

        // Loopback addresses never leave this computer; no warning needed.
        if (uri.IsLoopback)
        {
            return warnings;
        }

        warnings.Add(string.Format(SentOffThisComputerWarning, uri.Host));

        var typedKey = _newApiKey.Trim();
        if (uri.Scheme == Uri.UriSchemeHttp && (typedKey.Length > 0 || _hasStoredKey))
        {
            warnings.Add(KeyOverHttpWarning);
        }

        return warnings;
    }

    private void RefreshChanges()
    {
        var changed = _service != _worker.Translation.Service
            || !string.Equals(_baseUrl, _worker.Translation.BaseUrl, StringComparison.Ordinal)
            || !string.Equals(_model, _worker.Translation.Model, StringComparison.Ordinal)
            || !string.Equals(_promptTemplate, _worker.Translation.PromptTemplate, StringComparison.Ordinal)
            || _temperature != _worker.Translation.Temperature
            || _contextSize != _worker.Translation.ContextSize
            || _timeoutSeconds != _worker.Translation.TimeoutSeconds
            || _newApiKey.Trim().Length > 0;

        HasChanges = changed;
    }
}