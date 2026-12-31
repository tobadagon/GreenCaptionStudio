using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fakes-only tests for the new-user welcome view model.</summary>
public class WelcomeViewModelTests
{
    private const string TranslationReadyText = "Translation is set up. You can change it in Settings.";
    private const string TranslationNotReadyText = "Choose how the captions are translated.";
    private const string OriginalOnlyText = "Captions only, without translation. You can change this on the captions page.";
    private const string SaveFailedText = "The settings could not be saved.";

    [Fact]
    public void Constructor_ExposesChildrenAndInitialState()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var settingsOpened = 0;
        var vm = NewViewModel(
            config, store, requirements, translations,
            openSettings: () => settingsOpened++);

        Assert.Null(vm.Languages);
        Assert.Same(requirements, vm.Requirements);
        Assert.Same(translations, vm.Translations);
        Assert.True(vm.AreRequirementsReady);
        Assert.False(vm.IsTranslationReady);
        Assert.False(vm.IsTranslationChosen);
        Assert.Equal(TranslationNotReadyText, vm.TranslationText);
        Assert.False(vm.IsBusy);
        Assert.Equal(string.Empty, vm.Message);
        Assert.False(vm.FinishCommand.CanExecute(null));
        Assert.True(vm.UseFreeGoogleCommand.CanExecute(null));
        Assert.True(vm.UseOriginalOnlyCommand.CanExecute(null));
        Assert.True(vm.OpenSettingsCommand.CanExecute(null));
        Assert.True(vm.SkipCommand.CanExecute(null));

        vm.OpenSettingsCommand.Execute(null);

        Assert.Equal(1, settingsOpened);
    }

    [Fact]
    public void RequirementRows_RefreshReadinessAndFinishCommand()
    {
        var config = NewConfig(configured: true);
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var vm = NewViewModel(config, store, requirements, translations);
        var changedProperties = new List<string?>();
        var finishNotifications = 0;
        vm.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        vm.FinishCommand.CanExecuteChanged += (_, _) => finishNotifications++;

        Assert.False(vm.AreRequirementsReady);
        Assert.False(vm.FinishCommand.CanExecute(null));

        requirements.Items[0].IsReady = true;

        Assert.False(vm.AreRequirementsReady);
        Assert.Contains(nameof(WelcomeViewModel.AreRequirementsReady), changedProperties);
        Assert.True(finishNotifications > 0);

        SetReady(requirements, true);

        Assert.True(vm.AreRequirementsReady);
        Assert.True(vm.FinishCommand.CanExecute(null));

        requirements.Items[1].IsReady = false;

        Assert.False(vm.AreRequirementsReady);
        Assert.False(vm.FinishCommand.CanExecute(null));
    }

    [Fact]
    public async Task TranslationChanges_RefreshReadinessTextAndFinishCommand()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var vm = NewViewModel(config, store, requirements, translations);
        var changedProperties = new List<string?>();
        var finishNotifications = 0;
        vm.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        vm.FinishCommand.CanExecuteChanged += (_, _) => finishNotifications++;

        Assert.False(vm.IsTranslationReady);
        Assert.Equal(TranslationNotReadyText, vm.TranslationText);
        Assert.False(vm.FinishCommand.CanExecute(null));

        translations[0].Service = TranslationServiceKind.GoogleFree;
        await translations[0].SaveAsync();

        Assert.False(vm.IsTranslationReady);
        Assert.Contains(nameof(WelcomeViewModel.IsTranslationReady), changedProperties);
        Assert.Contains(nameof(WelcomeViewModel.IsTranslationChosen), changedProperties);
        Assert.Contains(nameof(WelcomeViewModel.TranslationText), changedProperties);
        Assert.True(finishNotifications > 0);

        translations[1].Service = TranslationServiceKind.GoogleFree;
        await translations[1].SaveAsync();

        Assert.True(vm.IsTranslationReady);
        Assert.Equal(TranslationReadyText, vm.TranslationText);
        Assert.True(vm.FinishCommand.CanExecute(null));
    }

    [Fact]
    public async Task UseOriginalOnlyCommand_SetsViewAndClearsMessageWithoutSaving()
    {
        var config = NewConfig();
        var store = new FakeConfigStore { FailSave = true };
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);

        await ExecuteAsync(vm, vm.UseFreeGoogleCommand);

        Assert.Equal(SaveFailedText, vm.Message);
        Assert.Equal(CaptionView.Both, conversation.View);
        Assert.Equal(2, store.SaveCount);

        vm.UseOriginalOnlyCommand.Execute(null);

        Assert.Equal(CaptionView.OriginalOnly, conversation.View);
        Assert.Equal(string.Empty, vm.Message);
        Assert.True(vm.IsTranslationChosen);
        Assert.Equal(2, store.SaveCount);
    }

    [Fact]
    public void FinishCommand_WithOriginalOnlyAndNoTranslation_SetsWelcomeDoneSavesAndOpensLiveSession()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = CaptionView.OriginalOnly };
        var liveSessionOpened = 0;
        var vm = NewViewModel(
            config, store, requirements, translations,
            openLiveSession: () => liveSessionOpened++,
            conversation: conversation);

        Assert.False(vm.IsTranslationReady);
        Assert.True(vm.IsTranslationChosen);
        Assert.Equal(OriginalOnlyText, vm.TranslationText);
        Assert.True(vm.FinishCommand.CanExecute(null));
        vm.FinishCommand.Execute(null);

        Assert.True(config.General.WelcomeDone);
        Assert.Equal(1, store.SaveCount);
        Assert.Same(config, store.LastSaved);
        Assert.Equal(1, liveSessionOpened);
        Assert.Equal(CaptionView.OriginalOnly, conversation.View);
    }

    [Fact]
    public void FinishCommand_WithOriginalOnlyAndMissingRequirement_RemainsDisabled()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = CaptionView.OriginalOnly };
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);

        Assert.False(vm.AreRequirementsReady);
        Assert.True(vm.IsTranslationChosen);
        Assert.False(vm.FinishCommand.CanExecute(null));
        vm.FinishCommand.Execute(null);

        Assert.False(config.General.WelcomeDone);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void TranslationText_OriginalOnlyTakesPrecedenceOverReadiness()
    {
        var config = NewConfig(configured: true);
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = CaptionView.OriginalOnly };
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);

        Assert.True(vm.IsTranslationReady);
        Assert.Equal(OriginalOnlyText, vm.TranslationText);

        conversation.View = CaptionView.Both;

        Assert.Equal(TranslationReadyText, vm.TranslationText);
    }

    [Fact]
    public void ViewChange_ToBothWithoutTranslation_DisablesFinishAndNotifies()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = CaptionView.OriginalOnly };
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);
        var changedProperties = new List<string?>();
        var finishNotifications = 0;
        vm.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);
        vm.FinishCommand.CanExecuteChanged += (_, _) => finishNotifications++;

        Assert.True(vm.FinishCommand.CanExecute(null));
        conversation.View = CaptionView.Both;

        Assert.False(vm.IsTranslationChosen);
        Assert.False(vm.FinishCommand.CanExecute(null));
        Assert.Equal(TranslationNotReadyText, vm.TranslationText);
        Assert.Contains(nameof(WelcomeViewModel.IsTranslationChosen), changedProperties);
        Assert.Contains(nameof(WelcomeViewModel.TranslationText), changedProperties);
        Assert.True(finishNotifications > 0);
    }

    [Theory]
    [InlineData(CaptionView.OriginalOnly, false, CaptionView.Both)]
    [InlineData(CaptionView.OriginalOnly, true, CaptionView.OriginalOnly)]
    [InlineData(CaptionView.TranslationOnly, false, CaptionView.TranslationOnly)]
    public async Task UseFreeGoogleCommand_SwitchesOriginalOnlyAfterSaveAndLeavesTranslationOnly(
        CaptionView initialView,
        bool failSave,
        CaptionView expectedView)
    {
        var config = NewConfig();
        var store = new FakeConfigStore { FailSave = failSave };
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = initialView };
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);

        await ExecuteAsync(vm, vm.UseFreeGoogleCommand);

        Assert.Equal(!failSave, vm.IsTranslationReady);
        Assert.Equal(expectedView, conversation.View);
        Assert.Equal(failSave ? SaveFailedText : string.Empty, vm.Message);
    }

    [Fact]
    public async Task UseFreeGoogleCommand_WhenPreviouslyConfiguredSaveFails_KeepsOriginalOnly()
    {
        var config = NewConfig();
        foreach (WorkerConfiguration worker in config.TranslationWorkers)
        {
            worker.Translation.Service = TranslationServiceKind.Google;
        }

        var store = new FakeConfigStore { FailSave = true };
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard()) { View = CaptionView.OriginalOnly };
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);

        await ExecuteAsync(vm, vm.UseFreeGoogleCommand);

        Assert.True(vm.IsTranslationReady);
        Assert.Equal(CaptionView.OriginalOnly, conversation.View);
    }

    [Fact]
    public async Task UseFreeGoogleCommand_SavesEveryTranslationAndClearsMessage()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var vm = NewViewModel(config, store, requirements, translations);

        await ExecuteAsync(vm, vm.UseFreeGoogleCommand);

        Assert.Equal(2, store.SaveCount);
        Assert.All(translations, translation =>
            Assert.Equal(TranslationServiceKind.GoogleFree, translation.Service));
        Assert.All(config.TranslationWorkers, worker =>
            Assert.Equal(TranslationServiceKind.GoogleFree, worker.Translation.Service));
        Assert.True(vm.IsTranslationReady);
        Assert.Equal(string.Empty, vm.Message);
        Assert.False(vm.IsBusy);
        Assert.True(vm.UseFreeGoogleCommand.CanExecute(null));
    }

    [Fact]
    public async Task UseFreeGoogleCommand_DisablesItselfWhileSaving()
    {
        var config = NewConfig();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new FakeConfigStore { Gate = gate };
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = NewViewModel(config, store, requirements, translations, conversation: conversation);
        var completed = NewSignal();
        var originalOnlyNotifications = 0;
        vm.UseOriginalOnlyCommand.CanExecuteChanged += (_, _) => originalOnlyNotifications++;
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(WelcomeViewModel.IsBusy) && !vm.IsBusy)
            {
                completed.TrySetResult(true);
            }
        };
        vm.PropertyChanged += handler;
        try
        {
            vm.UseFreeGoogleCommand.Execute(null);
            vm.UseOriginalOnlyCommand.Execute(null);

            Assert.True(vm.IsBusy);
            Assert.False(vm.UseFreeGoogleCommand.CanExecute(null));
            Assert.False(vm.UseOriginalOnlyCommand.CanExecute(null));
            Assert.Equal(CaptionView.Both, conversation.View);
            Assert.Equal(1, store.SaveCount);

            gate.SetResult(true);
            await completed.Task;

            Assert.False(vm.IsBusy);
            Assert.True(vm.UseFreeGoogleCommand.CanExecute(null));
            Assert.True(vm.UseOriginalOnlyCommand.CanExecute(null));
            Assert.True(originalOnlyNotifications > 0);
        }
        finally
        {
            vm.PropertyChanged -= handler;
        }
    }

    [Fact]
    public async Task UseFreeGoogleCommand_WhenSavingFails_ReportsTheExactError()
    {
        var config = NewConfig();
        var store = new FakeConfigStore { FailSave = true };
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var vm = NewViewModel(config, store, requirements, translations);

        await ExecuteAsync(vm, vm.UseFreeGoogleCommand);

        Assert.Equal(2, store.SaveCount);
        Assert.All(translations, translation =>
            Assert.Equal(TranslationServiceKind.GoogleFree, translation.Service));
        Assert.All(config.TranslationWorkers, worker => Assert.False(worker.Translation.IsConfigured));
        Assert.False(vm.IsTranslationReady);
        Assert.Equal(SaveFailedText, vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void FinishCommand_WhenReady_SetsWelcomeDoneSavesAndOpensLiveSession()
    {
        var config = NewConfig(configured: true);
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var liveSessionOpened = 0;
        var vm = NewViewModel(
            config, store, requirements, translations,
            openLiveSession: () => liveSessionOpened++);

        Assert.True(vm.FinishCommand.CanExecute(null));
        vm.FinishCommand.Execute(null);

        Assert.True(config.General.WelcomeDone);
        Assert.Equal(1, store.SaveCount);
        Assert.Same(config, store.LastSaved);
        Assert.Equal(1, liveSessionOpened);
    }

    [Fact]
    public void FinishCommand_WhenSavingFails_StillSetsWelcomeDoneAndOpensLiveSession()
    {
        var config = NewConfig(configured: true);
        var store = new FakeConfigStore { FailSave = true };
        var requirements = NewRequirements();
        SetReady(requirements, true);
        var translations = NewTranslations(config, store);
        var liveSessionOpened = 0;
        var vm = NewViewModel(
            config, store, requirements, translations,
            openLiveSession: () => liveSessionOpened++);

        vm.FinishCommand.Execute(null);

        Assert.True(config.General.WelcomeDone);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(1, liveSessionOpened);
    }

    [Fact]
    public void SkipCommand_AlwaysOpensLiveSessionWithoutChangingAnything()
    {
        var config = NewConfig();
        var store = new FakeConfigStore();
        var requirements = NewRequirements();
        var translations = NewTranslations(config, store);
        var liveSessionOpened = 0;
        var vm = NewViewModel(
            config, store, requirements, translations,
            openLiveSession: () => liveSessionOpened++);

        Assert.True(vm.SkipCommand.CanExecute(null));
        vm.SkipCommand.Execute(null);

        Assert.Equal(1, liveSessionOpened);
        Assert.False(config.General.WelcomeDone);
        Assert.Equal(0, store.SaveCount);
        Assert.All(config.TranslationWorkers, worker =>
            Assert.Equal(TranslationServiceKind.AiModel, worker.Translation.Service));
        Assert.Equal(string.Empty, vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void ShouldShow_RequiresUnfinishedWelcomeAndAnUnconfiguredWorker()
    {
        var config = NewConfig();
        Assert.False(config.General.WelcomeDone);
        Assert.True(WelcomeViewModel.ShouldShow(config));

        SetConfigured(config);
        Assert.False(WelcomeViewModel.ShouldShow(config));

        config = NewConfig();
        config.General.WelcomeDone = true;
        Assert.False(WelcomeViewModel.ShouldShow(config));
    }

    private static AppConfig NewConfig(bool configured = false)
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        if (configured)
        {
            SetConfigured(config);
        }

        return config;
    }

    private static void SetConfigured(AppConfig config)
    {
        foreach (WorkerConfiguration worker in config.TranslationWorkers)
        {
            worker.Translation.Service = TranslationServiceKind.GoogleFree;
        }
    }

    private static RequirementsViewModel NewRequirements() =>
        new(new FakeDiscovery(), new FakeInstaller(), new FakeRunner(), () => false);

    private static void SetReady(RequirementsViewModel requirements, bool ready)
    {
        foreach (RequirementViewModel row in requirements.Items)
        {
            row.IsReady = ready;
        }
    }

    private static IReadOnlyList<TranslationSettingsViewModel> NewTranslations(
        AppConfig config, FakeConfigStore store)
    {
        var secrets = new FakeSecretStore();
        return config.TranslationWorkers.Select(worker => new TranslationSettingsViewModel(
            config,
            worker,
            store,
            secrets,
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."))).ToArray();
    }

    private static WelcomeViewModel NewViewModel(
        AppConfig config,
        FakeConfigStore store,
        RequirementsViewModel requirements,
        IReadOnlyList<TranslationSettingsViewModel> translations,
        Action? openSettings = null,
        Action? openLiveSession = null,
        ConversationViewModel? conversation = null)
    {
        conversation ??= new ConversationViewModel(new FakeClipboard());
        return new(
            config,
            store,
            null,
            conversation,
            requirements,
            translations,
            openSettings ?? (() => { }),
            openLiveSession ?? (() => { }));
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task ExecuteAsync(WelcomeViewModel vm, ICommand command)
    {
        var completed = NewSignal();
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(WelcomeViewModel.IsBusy) && !vm.IsBusy)
            {
                completed.TrySetResult(true);
            }
        };
        vm.PropertyChanged += handler;
        try
        {
            command.Execute(null);
            if (!vm.IsBusy)
            {
                return;
            }

            await completed.Task;
        }
        finally
        {
            vm.PropertyChanged -= handler;
        }
    }

    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        public EnvironmentReport Discover() =>
            throw new InvalidOperationException("Discovery must not run in these tests.");
    }

    private sealed class FakeInstaller : IProgramInstaller
    {
        public Task<InstallResult> InstallAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.Done);

        public Task<InstallResult> UpdateAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.Done);

        public Task<InstallResult> CheckForUpdateAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.AlreadyCurrent);
    }

    private sealed class FakeRunner : IProgramRunner
    {
        public Task<int> RunAsync(
            string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No real program may be started by these tests.");

        public void Open(string address)
        {
        }
    }

    private sealed class FakeConfigStore : IConfigStore
    {
        public int SaveCount { get; private set; }
        public AppConfig? LastSaved { get; private set; }
        public bool FailSave { get; init; }
        public TaskCompletionSource<bool>? Gate { get; init; }

        public AppConfig Load() => AppConfig.CreateDefault(@"X:\data");

        public Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            LastSaved = config;
            if (Gate is not null)
            {
                return SaveAfterGateAsync();
            }

            if (FailSave)
            {
                throw new IOException("disk full");
            }

            return Task.CompletedTask;
        }

        private async Task SaveAfterGateAsync()
        {
            await Gate!.Task;
            if (FailSave)
            {
                throw new IOException("disk full");
            }
        }
    }

    private sealed class FakeSecretStore : ISecretStore
    {
        public string? Get(string name) => null;

        public void Set(string name, string value)
        {
        }

        public void Remove(string name)
        {
        }
    }
}
