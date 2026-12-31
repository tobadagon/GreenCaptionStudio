using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.Services.Discovery;
using CaptionStudio.App.Services.Processes;
using CaptionStudio.App.Services.Secrets;
using CaptionStudio.App.Services.Setup;
using CaptionStudio.App.Services.Translation;
using CaptionStudio.App.Services.Workers;
using CaptionStudio.App.ViewModels;
using CaptionStudio.App.Views;

namespace CaptionStudio.App;

/// <summary>
/// Application entry point and composition root.
///
/// Services and view models are wired here manually; the foundation
/// intentionally uses no external dependency-injection or MVVM toolkit
/// packages. Application logic never lives in XAML code-behind.
///
/// Starting the app saves nothing and uses no network: the configuration
/// file is only read, the secrets folder is only created on the first key
/// write, and the HTTP client is used only by an explicit Test.
/// </summary>
public partial class App : Application
{
    private HttpClient? _httpClient;
    private HttpClient? _updateHttpClient;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (WorkerArguments.IsWorker(e.Args))
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                int exitCode;
                try
                {
                    exitCode = WorkerProgram.RunAsync(e.Args).GetAwaiter().GetResult();
                }
                catch
                {
                    exitCode = 1;
                }

                Dispatcher.BeginInvoke(() => Shutdown(exitCode));
            });
            return;
        }

        var configStore = new AppConfigStore();
        var config = configStore.Load();
        var captionLanguageStore = new RegistryCaptionLanguageStore(new SandboxieCheck());

        // The real environment discovery for this PC: read-only file and
        // registry readers over the actual system and Windows directories.
        var discovery = new EnvironmentDiscovery(
            new FileSystemReader(),
            new RegistryReader(),
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows));

        Func<(CaptionLanguage First, CaptionLanguage Second)> readLanguages = () =>
            CaptionLanguages.PairFor(config.FirstLanguage, config.SecondLanguage);
        Func<IReadOnlyList<string>> readSpeechLanguages = () => discovery.Discover().SpeechLanguages;

        // ONE HttpClient for the app's lifetime, shared by every translation
        // provider. Redirects are refused so caption text is never forwarded
        // to another address, and the client timeout is infinite because the
        // provider applies its own per-request timeout.
        var httpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _httpClient = httpClient;

        // A second client is only for updates: caption text and keys never go
        // through it. Redirects are allowed because GitHub sends downloads to
        // another address.
        var updateHttpClient = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _updateHttpClient = updateHttpClient;
        Version currentVersion = typeof(App).Assembly.GetName().Version!;

        // The encrypted key store under the app's data directory. Reading
        // never creates anything; the folder appears on the first key write.
        var secrets = new DpapiSecretStore(Path.Combine(configStore.DataDirectory, "secrets"));

        Func<ChatProviderOptions, ITranslationProvider> createProvider =
            options => new ChatTranslationProvider(httpClient, options);
        Func<GoogleProviderOptions, ITranslationProvider> createGoogleProvider =
            options => new GoogleTranslationProvider(httpClient, options);
        Func<TimeSpan, ITranslationProvider> createGoogleFreeProvider =
            timeout => new GoogleFreeTranslationProvider(httpClient, timeout);

        MainViewModel? mainViewModel = null;
        SettingsViewModel? settingsViewModel = null;
        var programRunner = new SystemProgramRunner();
        var sandboxSetup = new SandboxieSetup(discovery, programRunner, new FileSystemReader());
        Func<bool> isSessionRunning = () => mainViewModel?.Session.State is ServiceState.Starting
            or ServiceState.Running
            or ServiceState.Stopping;
        var requirementsViewModel = new RequirementsViewModel(
            discovery,
            new WingetInstaller(
                programRunner,
                new FileSystemReader(),
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft\\WindowsApps\\winget.exe")),
            programRunner,
            isSessionRunning,
            readLanguages,
            sandboxSetup,
            () => settingsViewModel?.Sandbox?.SavedName,
            name => settingsViewModel?.Sandbox is { } sandbox
                ? sandbox.UseAsync(name)
                : Task.FromResult(false));

        MainWindow mainWindow = null!;
        var appUpdateViewModel = new AppUpdateViewModel(
            new AppUpdater(
                updateHttpClient,
                currentVersion,
                Path.Combine(configStore.DataDirectory, "updates")),
            currentVersion,
            isSessionRunning,
            path =>
            {
                using Process? process = Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true,
                });
            },
            () => mainWindow.Close());

        settingsViewModel = new SettingsViewModel(
            config,
            configStore,
            secrets,
            createProvider,
            createGoogleProvider,
            createGoogleFreeProvider,
            discovery,
            requirementsViewModel,
            appUpdateViewModel);

        Func<ICaptionSession>? createSession = null;
        string? appPath = Environment.ProcessPath;
        if (appPath is not null)
        {
            var sessionFactory = new CaptionSessionFactory(
                config,
                secrets,
                discovery,
                new SystemProcessStarter(),
                appPath,
                createProvider,
                createGoogleProvider,
                createGoogleFreeProvider,
                TimeProvider.System);
            createSession = sessionFactory.Create;
        }

        // The clipboard writer for the copy buttons on the Live Session page.
        // The app only writes to it; it never reads the clipboard back.
        var clipboard = new WindowsClipboardService();

        void SaveConfig()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    configStore.SaveAsync(config).GetAwaiter().GetResult();
                }
                catch
                {
                    // The in-memory view choice still applies when saving fails.
                }
            });
        }

        var viewModel = new MainViewModel(
            config,
            discovery,
            settingsViewModel,
            clipboard,
            createSession: createSession,
            unavailableReason: "Captions cannot be started from here.",
            post: action => Dispatcher.BeginInvoke(action),
            createLanguages: (session, conversation) => new LanguagePairViewModel(
                config,
                configStore,
                captionLanguageStore.Read,
                session,
                conversation,
                readSpeechLanguages),
            createWelcome: (languages, conversation, openSettings, openLiveSession) => new WelcomeViewModel(
                config,
                configStore,
                languages,
                conversation,
                requirementsViewModel,
                settingsViewModel!.Translations,
                openSettings,
                openLiveSession),
            openAddress: programRunner.Open,
            saveConfig: SaveConfig);
        void UpdateStartBlocked()
        {
            viewModel.Session.IsStartBlocked = requirementsViewModel.IsInstalling
                || !string.IsNullOrEmpty(viewModel.LiveSession.Languages!.SpeechNote);
        }

        mainViewModel = viewModel;
        UpdateStartBlocked();
        viewModel.LiveSession.Languages!.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LanguagePairViewModel.First)
                || args.PropertyName == nameof(LanguagePairViewModel.Second))
            {
                settingsViewModel.RefreshLanguages();
                _ = requirementsViewModel.RefreshAsync();
            }

            if (args.PropertyName == nameof(LanguagePairViewModel.SpeechNote))
            {
                UpdateStartBlocked();
            }
        };
        requirementsViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RequirementsViewModel.IsBusy)
                && !requirementsViewModel.IsBusy)
            {
                viewModel.LiveSession.Languages!.RefreshHostNote();
            }

            if (args.PropertyName == nameof(RequirementsViewModel.IsInstalling))
            {
                UpdateStartBlocked();
            }
        };

        mainWindow = new MainWindow(
            new WindowPlacementStore(Path.Combine(configStore.DataDirectory, "window.json")))
        {
            DataContext = viewModel,
        };

        MainWindow = mainWindow;
        mainWindow.Show();

        // Start the environment check now that the window is visible, without
        // blocking startup. RefreshAsync never throws: every failure is
        // reported in the Diagnostics rows.
        _ = viewModel.Diagnostics.RefreshAsync();
        _ = settingsViewModel.Sandbox?.RefreshAsync();
        _ = requirementsViewModel.RefreshAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _httpClient?.Dispose();
        _httpClient = null;
        _updateHttpClient?.Dispose();
        _updateHttpClient = null;

        base.OnExit(e);
    }
}