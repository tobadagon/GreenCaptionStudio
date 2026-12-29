using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for the two-language conversation view model.</summary>
public class LanguagePairViewModelTests
{
    private static readonly DateTime CompletedAtUtc = new(2026, 12, 23, 14, 30, 45, DateTimeKind.Utc);

    [Fact]
    public void Constructor_UsesTheConfiguredPair()
    {
        var f = Create("fr-FR", "de-DE", () => "fr-FR");

        Assert.Same(CaptionLanguages.All, f.Vm.Choices);
        Assert.Equal("fr-FR", f.Vm.First.Code);
        Assert.Equal("de-DE", f.Vm.Second.Code);
        Assert.Equal(string.Empty, f.Vm.HostNote);
        Assert.True(f.Vm.CanChoose);
        Assert.False(f.Vm.IsBusy);
    }

    [Fact]
    public void Constructor_SetsConversationLanguageNames()
    {
        var f = Create("fr-FR", "de-DE");

        Assert.Equal("French", f.Conversation.FirstLanguageName);
        Assert.Equal("German", f.Conversation.SecondLanguageName);
    }

    [Fact]
    public void Constructor_FallbackWritesConfigWithoutSaving()
    {
        var f = Create("unknown", "es-MX");

        Assert.Equal("en-US", f.Config.FirstLanguage);
        Assert.Equal("es-MX", f.Config.SecondLanguage);
        Assert.Equal(0, f.Store.SaveCount);
    }

    [Theory]
    [InlineData("unknown", "es-MX")]
    [InlineData("en-US", "unknown")]
    [InlineData("en-GB", "en-US")]
    [InlineData("en-US", "en-CA")]
    public void Constructor_FallsBackWhenAPairIsInvalid(string first, string second)
    {
        var f = Create(first, second);

        Assert.Equal("en-US", f.Vm.First.Code);
        Assert.Equal("es-MX", f.Vm.Second.Code);
    }

    [Fact]
    public async Task ChoosingPortugueseAsSecond_PersistsThePair()
    {
        var f = Create();

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal("en-US", f.Vm.First.Code);
        Assert.Equal("pt-BR", f.Vm.Second.Code);
        Assert.Equal("en-US", f.Config.FirstLanguage);
        Assert.Equal("pt-BR", f.Config.SecondLanguage);
        Assert.Equal("Portuguese", f.Conversation.SecondLanguageName);
        Assert.Equal(1, f.Store.SaveCount);
        Assert.Equal(string.Empty, f.Vm.Message);
    }

    [Fact]
    public async Task ChoosingTheSamePrimaryLanguageOnFirst_SwapsSides()
    {
        var f = Create();

        await f.Vm.SetFirstAsync(Language("es-ES"));

        Assert.Equal("es-ES", f.Vm.First.Code);
        Assert.Equal("en-US", f.Vm.Second.Code);
    }

    [Fact]
    public async Task ChoosingTheSamePrimaryLanguageOnSecond_SwapsSides()
    {
        var f = Create();

        await f.Vm.SetSecondAsync(Language("en-GB"));

        Assert.Equal("es-MX", f.Vm.First.Code);
        Assert.Equal("en-GB", f.Vm.Second.Code);
    }

    [Fact]
    public async Task HostLanguageMatchingSecond_MovesItToFirst()
    {
        var f = Create(host: () => "es-MX");

        await f.Vm.SetFirstAsync(Language("fr-FR"));

        Assert.Equal("es-MX", f.Vm.First.Code);
        Assert.Equal("fr-FR", f.Vm.Second.Code);
        Assert.Equal("es-MX", f.Config.FirstLanguage);
        Assert.Equal("fr-FR", f.Config.SecondLanguage);
        Assert.Equal(string.Empty, f.Vm.HostNote);
    }

    [Theory]
    [InlineData("fr-FR", "French")]
    [InlineData("de-DE", "German")]
    public async Task HostNote_UsesTheFirstLanguageShortName(string code, string shortName)
    {
        var f = Create(host: () => "en-US");

        await f.Vm.SetFirstAsync(Language(code));

        Assert.Equal(
            $"Set Windows Live Captions to {shortName} before you press Start.",
            f.Vm.HostNote);
    }

    [Fact]
    public void RefreshHostNote_RecomputesAndTreatsReadFailuresAsUnknown()
    {
        string? host = "en-US";
        var f = Create(host: () => host);
        Assert.Equal(string.Empty, f.Vm.HostNote);

        host = "fr-FR";
        f.Vm.RefreshHostNote();
        Assert.Equal(
            "Set Windows Live Captions to English before you press Start.",
            f.Vm.HostNote);

        var failing = Create(host: () => throw new InvalidOperationException("fake"));
        Assert.Equal(
            "Set Windows Live Captions to English before you press Start.",
            failing.Vm.HostNote);
    }

    [Theory]
    [InlineData("es-MX", "English (United States)")]
    [InlineData("en-US", "Spanish (Mexico)")]
    public void SpeechNote_ReportsTheFirstMissingLanguage(string installed, string missingName)
    {
        var f = Create(readSpeechLanguages: () => new[] { installed });

        Assert.Equal(
            $"{missingName} is not installed in Windows yet. Open Settings to see what to do.",
            f.Vm.SpeechNote);
    }

    [Fact]
    public void SpeechNote_IsEmptyWhenBothLanguagesAreInstalledIgnoringCase()
    {
        var f = Create(readSpeechLanguages: () => ["EN-us", "ES-mx"]);

        Assert.Equal(string.Empty, f.Vm.SpeechNote);
    }

    [Fact]
    public void SpeechNote_TreatsReadFailuresAsUnknown()
    {
        var f = Create(readSpeechLanguages: () => throw new InvalidOperationException("fake"));

        Assert.Equal(string.Empty, f.Vm.SpeechNote);
    }

    [Fact]
    public async Task RunningSession_WithMissingLanguage_StopsWithoutRestarting()
    {
        var events = new List<string>();
        string[] speechLanguages = ["en-US", "es-MX"];
        var f = Create(events: events, readSpeechLanguages: () => speechLanguages);
        await f.Session.StartAsync();
        events.Clear();
        speechLanguages = ["en-US"];

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal(new[] { "stop", "save" }, events);
        Assert.Equal(ServiceState.Disconnected, f.Session.State);
        Assert.Equal(1, f.Caption.StartCount);
        Assert.Equal(1, f.Caption.StopCount);
    }

    [Fact]
    public async Task Japanese_MakesAutomaticUnavailableAndSelectsEnglishMode()
    {
        var f = Create();

        await f.Vm.SetSecondAsync(Language("ja-JP"));

        Assert.False(f.Vm.IsAutomaticAvailable);
        Assert.Equal(LanguageMode.English, f.Session.Mode);
    }

    [Fact]
    public async Task AvailablePair_RestoresAutomaticModeAfterFallback()
    {
        var f = Create();
        await f.Vm.SetSecondAsync(Language("ja-JP"));
        Assert.Equal(LanguageMode.English, f.Session.Mode);

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal(LanguageMode.Automatic, f.Session.Mode);
    }

    [Fact]
    public async Task UserModeChoice_PreventsAutomaticModeRestoration()
    {
        var f = Create();
        await f.Vm.SetSecondAsync(Language("ja-JP"));
        f.Session.Mode = LanguageMode.Spanish;

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal(LanguageMode.Spanish, f.Session.Mode);
    }

    [Fact]
    public async Task RunningSession_StopsBeforeSaveAndStartsAfterSave()
    {
        var events = new List<string>();
        var f = Create(events: events);
        await f.Session.StartAsync();
        events.Clear();

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal(new[] { "stop", "save", "start" }, events);
        Assert.Equal(ServiceState.Running, f.Session.State);
        Assert.Equal(2, f.Caption.StartCount);
        Assert.Equal(1, f.Caption.StopCount);
    }

    [Fact]
    public async Task StoppedSession_IsNotRestarted()
    {
        var f = Create();

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal(0, f.Caption.StartCount);
        Assert.Equal(1, f.Store.SaveCount);
        Assert.Equal(ServiceState.Disconnected, f.Session.State);
    }

    [Fact]
    public async Task FailingSave_SetsTheMessageWithoutThrowing()
    {
        var f = Create();
        f.Store.SaveError = new InvalidOperationException("fake save failure");

        await f.Vm.SetSecondAsync(Language("pt-BR"));

        Assert.Equal("The languages could not be saved.", f.Vm.Message);
        Assert.Equal(1, f.Store.SaveCount);
    }

    [Fact]
    public async Task Names_ApplyToNewEntriesWithoutRelabelingOldEntries()
    {
        var f = Create();
        ConversationEntryViewModel oldEnglish = f.Conversation.Add(
            SpokenLanguage.English, "old English", CompletedAtUtc);
        ConversationEntryViewModel oldSpanish = f.Conversation.Add(
            SpokenLanguage.Spanish, "old Spanish", CompletedAtUtc);

        await f.Vm.SetFirstAsync(Language("fr-FR"));
        await f.Vm.SetSecondAsync(Language("de-DE"));

        ConversationEntryViewModel newEnglish = f.Conversation.Add(
            SpokenLanguage.English, "new English", CompletedAtUtc);
        ConversationEntryViewModel newSpanish = f.Conversation.Add(
            SpokenLanguage.Spanish, "new Spanish", CompletedAtUtc);

        Assert.Equal("French", newEnglish.LanguageLabel);
        Assert.Equal("German", newSpanish.LanguageLabel);
        Assert.Equal("English", oldEnglish.LanguageLabel);
        Assert.Equal("Spanish", oldSpanish.LanguageLabel);
    }

    [Fact]
    public async Task LiveEntries_UseTheCurrentLanguageNames()
    {
        var f = Create();
        await f.Vm.SetFirstAsync(Language("fr-FR"));
        await f.Vm.SetSecondAsync(Language("de-DE"));

        f.Conversation.SetPending(SpokenLanguage.English, "hello");
        ConversationEntryViewModel entry = Assert.Single(f.Conversation.Entries);

        Assert.Equal("French", entry.LanguageLabel);
    }

    private static CaptionLanguage Language(string code) => CaptionLanguages.Find(code)!;

    private static (LanguagePairViewModel Vm, AppConfig Config, FakeConfigStore Store,
        ConversationViewModel Conversation, SessionViewModel Session, FakeCaptionSession Caption) Create(
            string first = "en-US",
            string second = "es-MX",
            Func<string?>? host = null,
            List<string>? events = null,
            Func<IReadOnlyList<string>>? readSpeechLanguages = null)
    {
        var config = new AppConfig { FirstLanguage = first, SecondLanguage = second };
        var conversation = new ConversationViewModel(new FakeClipboard());
        var caption = new FakeCaptionSession(events);
        var session = new SessionViewModel(
            conversation, () => caption, string.Empty, action => action());
        var store = new FakeConfigStore(events);
        Func<string?> readHost = host ?? (() => null);
        var vm = new LanguagePairViewModel(
            config, store, readHost, session, conversation, readSpeechLanguages);
        return (vm, config, store, conversation, session, caption);
    }

    private sealed class FakeConfigStore : IConfigStore
    {
        private readonly List<string>? _events;

        public FakeConfigStore(List<string>? events) => _events = events;

        public Exception? SaveError { get; set; }

        public int SaveCount { get; private set; }

        public AppConfig Load() => new();

        public Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            _events?.Add("save");
            return SaveError is null ? Task.CompletedTask : Task.FromException(SaveError);
        }
    }

    private sealed class FakeCaptionSession : ICaptionSession
    {
        private readonly List<string>? _events;

        public FakeCaptionSession(List<string>? events) => _events = events;

        public LanguageMode Mode { get; set; }

        public bool TranslationEnabled { get; set; } = true;

        public event EventHandler<AcceptedSentence>? SentenceAccepted;
        public event EventHandler<TranslatedSegment>? SentenceTranslated;
        public event EventHandler<PendingCaption>? PendingChanged;
        public event EventHandler<PendingTranslation>? PendingTranslated;
        public event EventHandler<Exception>? Failed;

        public bool HasSubscribers =>
            SentenceAccepted is not null
            || SentenceTranslated is not null
            || PendingChanged is not null
            || PendingTranslated is not null
            || Failed is not null;

        public int StartCount { get; private set; }
        public int StopCount { get; private set; }

        public Task StartAsync()
        {
            StartCount++;
            _events?.Add("start");
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            StopCount++;
            _events?.Add("stop");
            return Task.CompletedTask;
        }

        public Task SetEngineHiddenAsync(bool hidden) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
