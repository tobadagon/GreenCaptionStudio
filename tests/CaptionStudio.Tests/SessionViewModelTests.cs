using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Lifecycle and event-coordination tests for <see cref="SessionViewModel"/>.</summary>
public class SessionViewModelTests
{
    private static readonly DateTime CompletedAtUtc = new(2026, 12, 23, 14, 30, 45, DateTimeKind.Utc);

    [Fact]
    public async Task UnavailableSession_DisablesStartAndKeepsReason()
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(
            conversation, null, "Live Captions are unavailable", action => action());

        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal("Stopped", vm.StatusText);
        Assert.Equal("Live Captions are unavailable", vm.Message);

        await vm.StartAsync();

        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal("Live Captions are unavailable", vm.Message);
    }

    [Fact]
    public async Task IsStartBlocked_DisablesStartAndPreventsSessionCreation()
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var session = new FakeSession();
        int factoryCalls = 0;
        var vm = new SessionViewModel(
            conversation,
            () =>
            {
                factoryCalls++;
                return session;
            },
            string.Empty,
            action => action());
        int commandChanges = 0;
        vm.StartCommand.CanExecuteChanged += (_, _) => commandChanges++;

        vm.IsStartBlocked = true;

        Assert.False(vm.StartCommand.CanExecute(null));
        await vm.StartAsync();
        Assert.Equal(0, factoryCalls);
        Assert.Equal(ServiceState.Disconnected, vm.State);

        vm.IsStartBlocked = false;

        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.Equal(2, commandChanges);
    }

    [Fact]
    public async Task QueuedPost_StartAndStop_AreOrderedAndCommandsFollowState()
    {
        var (vm, _, session, post) = CreateQueued();
        vm.Mode = LanguageMode.Spanish;

        Assert.True(vm.StartCommand.CanExecute(null));
        vm.StartCommand.Execute(null);

        Assert.Equal(ServiceState.Starting, vm.State);
        Assert.Equal("Starting…", vm.StatusText);
        Assert.Equal(string.Empty, vm.Message);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.False(vm.StopCommand.CanExecute(null));

        post.Drain();

        Assert.Equal(ServiceState.Running, vm.State);
        Assert.Equal("Running", vm.StatusText);
        Assert.Equal(1, session.StartCount);
        Assert.Equal(LanguageMode.Spanish, session.Mode);
        Assert.True(vm.StopCommand.CanExecute(null));

        vm.Mode = LanguageMode.English;
        Assert.Equal(LanguageMode.English, session.Mode);

        vm.StopCommand.Execute(null);
        Assert.Equal(ServiceState.Stopping, vm.State);
        Assert.Equal("Stopping…", vm.StatusText);
        Assert.False(vm.StopCommand.CanExecute(null));

        post.Drain();

        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal("Stopped", vm.StatusText);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Start_Failure_UnsubscribesDisposesAndReportsError()
    {
        var (vm, _, session, post) = CreateQueued();
        session.StartHandler = () => Task.FromException(new InvalidOperationException("start failed"));

        await vm.StartAsync();
        Assert.Equal(ServiceState.Starting, vm.State);
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Error", vm.StatusText);
        Assert.Equal("Could not start: start failed", vm.Message);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailedWhileStarting_BeforeStartReturns_StopsOnceWithoutRunning()
    {
        var (vm, _, session, post) = CreateQueued();
        session.StartHandler = () =>
        {
            session.Fail(new InvalidOperationException("worker broke"));
            return Task.CompletedTask;
        };

        await vm.StartAsync();
        post.DrainOne();

        Assert.Equal(ServiceState.Stopping, vm.State);
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
    }

    [Fact]
    public async Task FailedAfterStartReturns_BeforeQueuedRunning_DoesNotShowRunning()
    {
        var (vm, _, session, post) = CreateQueued();
        await vm.StartAsync();

        session.Fail(new InvalidOperationException("worker broke"));
        post.DrainOne();

        Assert.Equal(ServiceState.Starting, vm.State);
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task FailedWhileStarting_WhenStartAlsoThrows_CleansUpOnce()
    {
        var (vm, _, session, post) = CreateQueued();
        session.StartHandler = () =>
        {
            session.Fail(new InvalidOperationException("worker broke"));
            return Task.FromException(new InvalidOperationException("start failed"));
        };

        await vm.StartAsync();
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
    }

    [Fact]
    public async Task Start_Failure_FinishesWaitingEntriesAndClearsPending()
    {
        var (vm, conversation, session, post) = CreateQueued();
        session.StartHandler = () =>
        {
            session.Accept(Segment("waiting"));
            session.Pending(SpokenLanguage.English, "pending words");
            return Task.FromException(new InvalidOperationException("start failed"));
        };

        await vm.StartAsync();
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Could not start: start failed", vm.Message);
        var entry = Assert.Single(conversation.Entries);
        Assert.Equal("Stopped before the translation arrived.", entry.Error);
        Assert.False(entry.IsWaiting);
        Assert.Equal(string.Empty, conversation.PendingText);
        Assert.Null(conversation.PendingLanguage);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task FailedWhileRunning_StopFailure_KeepsCaptionFailureMessage()
    {
        var (vm, _, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        session.StopHandler = () => Task.FromException(new InvalidOperationException("stop failed"));

        session.Fail(new InvalidOperationException("worker broke"));
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task QueuedPost_RepeatedStartAndStopCalls_AreIdempotent()
    {
        var (vm, _, session, post) = CreateQueued();

        await vm.StartAsync();
        await vm.StartAsync();
        post.Drain();

        Assert.Equal(ServiceState.Running, vm.State);
        Assert.Equal(1, session.StartCount);

        await vm.StopAsync();
        await vm.StopAsync();
        post.Drain();

        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task Start_FactoryFailure_IsNonThrowingError()
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(
            conversation,
            () => throw new InvalidOperationException("factory failed"),
            string.Empty,
            action => action());

        await vm.StartAsync();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Could not start: factory failed", vm.Message);
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public async Task Translation_UsesSegmentReferenceIdentityAndIgnoresUnknownInstances()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        var first = Segment("Yes.");
        var second = Segment("Yes.");
        Assert.Equal(first, second); // Records are equal, but the instances differ.

        session.Accept(first);
        session.Accept(second, SpokenLanguage.Spanish);
        post.Drain();

        Assert.Equal(2, conversation.Entries.Count);
        session.Translate(second, "second translation", null);
        session.Translate(Segment("Yes."), "unknown", null);
        post.Drain();

        Assert.Null(conversation.Entries[0].Translation);
        Assert.Equal("second translation", conversation.Entries[1].Translation);

        session.Translate(first, null, "translation failed");
        session.Translate(second, "changed", null); // Already forgotten: ignored.
        post.Drain();

        Assert.Equal("translation failed", conversation.Entries[0].Error);
        Assert.Equal("second translation", conversation.Entries[1].Translation);
    }

    [Fact]
    public async Task Stop_PostedEventsAppearBeforeWaitingErrorsAndPendingClear()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        var translated = Segment("first");
        var waiting = Segment("second");

        session.Accept(translated);
        session.Accept(waiting, SpokenLanguage.Spanish);
        session.Translate(translated, "translated text", null);
        session.Pending(SpokenLanguage.English, "pending words");
        await vm.StopAsync();

        Assert.Equal(ServiceState.Stopping, vm.State);
        post.Drain();

        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal(2, conversation.Entries.Count);
        Assert.Equal("translated text", conversation.Entries[0].Translation);
        Assert.Null(conversation.Entries[0].Error);
        Assert.Equal("Stopped before the translation arrived.", conversation.Entries[1].Error);
        Assert.False(conversation.Entries[1].IsWaiting);
        Assert.Equal(string.Empty, conversation.PendingText);
        Assert.Null(conversation.PendingLanguage);
    }

    [Theory]
    [InlineData(true, "stop failed")]
    [InlineData(false, "dispose failed")]
    public async Task Stop_CleanupFailure_StillCleansUpAndReportsError(bool stopFails, string error)
    {
        var (vm, _, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        if (stopFails)
        {
            session.StopHandler = () => Task.FromException(new InvalidOperationException(error));
        }
        else
        {
            session.DisposeHandler = () => new ValueTask(Task.FromException(new InvalidOperationException(error)));
        }

        await vm.StopAsync();
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Could not stop cleanly: " + error, vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
    }

    [Fact]
    public async Task FailedWhileRunning_StopsDisposesAndEndsInError()
    {
        var (vm, _, session, post) = CreateQueued();
        await StartAndDrain(vm, post);

        session.Fail(new InvalidOperationException("worker broke"));
        Assert.Equal(ServiceState.Running, vm.State);
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
    }

    [Fact]
    public async Task FailedDuringStop_DoesNotStartAnotherStop()
    {
        var (vm, _, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        session.StopHandler = () =>
        {
            session.Fail(new InvalidOperationException("during stop"));
            return Task.CompletedTask;
        };

        await vm.StopAsync();
        post.Drain();

        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal(string.Empty, vm.Message);
    }

    [Fact]
    public async Task FailedBeforeQueuedStop_EndsInErrorWithoutASecondStop()
    {
        var (vm, _, session, post) = CreateQueued();
        await StartAndDrain(vm, post);

        session.Fail(new InvalidOperationException("worker broke"));
        await vm.StopAsync();
        post.Drain();

        Assert.Equal(ServiceState.Error, vm.State);
        Assert.Equal("Captions stopped because of an error: worker broke", vm.Message);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.False(session.HasSubscribers);
    }

    [Fact]
    public async Task OldSessionEvents_DoNotAffectANewSession()
    {
        var first = new FakeSession();
        var second = new FakeSession();
        var sessions = new Queue<ICaptionSession>(new ICaptionSession[] { first, second });
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(conversation, () => sessions.Dequeue(), string.Empty, action => action());
        vm.Mode = LanguageMode.Spanish;

        await vm.StartAsync();
        Assert.Equal(LanguageMode.Spanish, first.Mode);
        first.Accept(Segment("old"));
        await vm.StopAsync();

        vm.Mode = LanguageMode.English;
        await vm.StartAsync();
        Assert.Equal(LanguageMode.English, second.Mode);
        int entryCount = conversation.Entries.Count;

        first.Accept(Segment("old event"));
        first.Translate(Segment("old"), "old translation", null);
        first.Pending(SpokenLanguage.English, "old pending");
        first.Fail(new InvalidOperationException("old failure"));
        vm.Mode = LanguageMode.Automatic;

        Assert.Equal(entryCount, conversation.Entries.Count);
        Assert.Equal(string.Empty, conversation.PendingText);
        Assert.Equal(ServiceState.Running, vm.State);
        Assert.Equal(string.Empty, vm.Message);
        Assert.Equal(LanguageMode.Automatic, second.Mode);
        Assert.False(first.HasSubscribers);
    }

    [Fact]
    public async Task ImmediatePost_AppliesEventsAndFinalStateAtOnce()
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var session = new FakeSession();
        var vm = new SessionViewModel(conversation, () => session, string.Empty, action => action());
        await vm.StartAsync();
        var segment = Segment("hello");

        session.Accept(segment);
        session.Translate(segment, "hola", null);
        session.Pending(SpokenLanguage.English, "next");

        Assert.Equal("hola", conversation.Entries[0].Translation);
        Assert.Equal("next", conversation.PendingText);

        await vm.StopAsync();

        Assert.Equal(ServiceState.Disconnected, vm.State);
        Assert.Equal(string.Empty, conversation.PendingText);
        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
    }

    [Fact]
    public async Task PendingTranslation_IsForwardedThroughTheQueuedPost()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);

        session.Pending(SpokenLanguage.English, "pending");
        session.PendingTranslation(SpokenLanguage.English, "hola");

        Assert.Equal(string.Empty, conversation.PendingTranslation);
        post.Drain();
        Assert.Equal("hola", conversation.PendingTranslation);
    }

    [Fact]
    public async Task PendingTranslation_FromOldSession_IsIgnored()
    {
        var first = new FakeSession();
        var second = new FakeSession();
        var sessions = new Queue<ICaptionSession>(new ICaptionSession[] { first, second });
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(conversation, () => sessions.Dequeue(), string.Empty, action => action());

        await vm.StartAsync();
        first.Pending(SpokenLanguage.English, "old");
        first.PendingTranslation(SpokenLanguage.English, "old translation");
        await vm.StopAsync();
        await vm.StartAsync();
        second.Pending(SpokenLanguage.English, "new");

        first.PendingTranslation(SpokenLanguage.English, "stale");

        Assert.Equal("new", conversation.PendingText);
        Assert.Equal(string.Empty, conversation.PendingTranslation);
    }

    [Fact]
    public async Task EngineWindowsChoice_TogglesTextAndNotifiesCurrentSession()
    {
        var (vm, _, session, post) = CreateQueued();
        var notifications = new List<string?>();
        vm.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        Assert.True(vm.AreEngineWindowsHidden);
        Assert.Equal("Show Live Captions", vm.EngineWindowsText);
        Assert.True(vm.ToggleEngineWindowsCommand.CanExecute(null));

        await StartAndDrain(vm, post);
        Assert.Equal(new[] { true }, session.HiddenRequests);

        vm.ToggleEngineWindowsCommand.Execute(null);
        Assert.False(vm.AreEngineWindowsHidden);
        Assert.Equal("Hide Live Captions", vm.EngineWindowsText);
        Assert.Equal(new[] { true, false }, session.HiddenRequests);

        vm.ToggleEngineWindowsCommand.Execute(null);
        Assert.True(vm.AreEngineWindowsHidden);
        Assert.Equal("Show Live Captions", vm.EngineWindowsText);
        Assert.Equal(new[] { true, false, true }, session.HiddenRequests);
        Assert.Contains(nameof(SessionViewModel.EngineWindowsText), notifications);

        await vm.StopAsync();
        post.Drain();
    }

    [Fact]
    public async Task EngineWindowsChoice_IsAppliedBeforeStartAndReused()
    {
        var first = new FakeSession();
        var second = new FakeSession();
        var sessions = new Queue<ICaptionSession>(new ICaptionSession[] { first, second });
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(conversation, () => sessions.Dequeue(), string.Empty, action => action());

        // With no current session the command still changes the preference.
        vm.ToggleEngineWindowsCommand.Execute(null);
        Assert.False(vm.AreEngineWindowsHidden);
        Assert.Empty(first.HiddenRequests);

        List<bool>? firstHiddenAtStart = null;
        first.StartHandler = () =>
        {
            firstHiddenAtStart = new List<bool>(first.HiddenRequests);
            return Task.CompletedTask;
        };
        await vm.StartAsync();
        Assert.NotNull(firstHiddenAtStart);
        Assert.Equal(new[] { false }, firstHiddenAtStart);
        Assert.Equal(ServiceState.Running, vm.State);

        // The current session gets the new choice; the next one inherits it.
        vm.ToggleEngineWindowsCommand.Execute(null);
        Assert.True(vm.AreEngineWindowsHidden);
        await vm.StopAsync();

        List<bool>? secondHiddenAtStart = null;
        second.StartHandler = () =>
        {
            secondHiddenAtStart = new List<bool>(second.HiddenRequests);
            return Task.CompletedTask;
        };
        await vm.StartAsync();
        Assert.NotNull(secondHiddenAtStart);
        Assert.Equal(new[] { true }, secondHiddenAtStart);
        Assert.Equal(ServiceState.Running, vm.State);
        await vm.StopAsync();
    }

    [Fact]
    public void EngineWindowsCommand_IsDisabledWhenSessionIsUnavailable()
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(conversation, null, "unavailable", action => action());

        Assert.False(vm.ToggleEngineWindowsCommand.CanExecute(null));
    }

    [Fact]
    public void LanguageChoiceBools_FollowModeAndIgnoreFalse()
    {
        var (vm, _, _, _) = CreateQueued();
        var notifications = new List<string?>();
        vm.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);

        Assert.True(vm.IsAutomatic);
        Assert.False(vm.IsEnglishOnly);
        Assert.False(vm.IsSpanishOnly);

        vm.IsEnglishOnly = true;

        Assert.Equal(LanguageMode.English, vm.Mode);
        Assert.False(vm.IsAutomatic);
        Assert.True(vm.IsEnglishOnly);
        Assert.False(vm.IsSpanishOnly);
        Assert.Contains(nameof(SessionViewModel.IsAutomatic), notifications);
        Assert.Contains(nameof(SessionViewModel.IsEnglishOnly), notifications);
        Assert.Contains(nameof(SessionViewModel.IsSpanishOnly), notifications);

        vm.IsAutomatic = false;
        vm.IsEnglishOnly = false;
        vm.IsSpanishOnly = false;
        Assert.Equal(LanguageMode.English, vm.Mode);

        vm.IsSpanishOnly = true;
        Assert.Equal(LanguageMode.Spanish, vm.Mode);
        Assert.False(vm.IsAutomatic);
        Assert.False(vm.IsEnglishOnly);
        Assert.True(vm.IsSpanishOnly);

        vm.Mode = LanguageMode.Automatic;
        Assert.True(vm.IsAutomatic);
        Assert.False(vm.IsEnglishOnly);
        Assert.False(vm.IsSpanishOnly);
    }

    [Fact]
    public async Task ViewChoice_IsAppliedBeforeSessionStart()
    {
        var (vm, conversation, session, post) = CreateQueued();
        conversation.View = CaptionView.OriginalOnly;
        bool? translationEnabledAtStart = null;
        session.StartHandler = () =>
        {
            translationEnabledAtStart = session.TranslationEnabled;
            return Task.CompletedTask;
        };

        await StartAndDrain(vm, post);

        Assert.NotNull(translationEnabledAtStart);
        Assert.False(translationEnabledAtStart.Value);
    }

    [Fact]
    public async Task ViewChoice_UpdatesTheCurrentSessionImmediately()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        Assert.True(session.TranslationEnabled);

        conversation.View = CaptionView.TranslationOnly;
        Assert.True(session.TranslationEnabled);
        conversation.View = CaptionView.Both;
        Assert.True(session.TranslationEnabled);

        conversation.View = CaptionView.OriginalOnly;
        Assert.False(session.TranslationEnabled);
        conversation.View = CaptionView.TranslationOnly;
        Assert.True(session.TranslationEnabled);
    }

    [Fact]
    public async Task Stop_UntranslatedSentenceGetsNoErrorButWaitingSentenceDoes()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        var untranslated = Segment("original");
        var waiting = Segment("waiting");

        session.Accept(untranslated, SpokenLanguage.English, willTranslate: false);
        session.Accept(waiting, SpokenLanguage.Spanish);
        post.Drain();

        Assert.Equal(2, conversation.Entries.Count);
        await vm.StopAsync();
        post.Drain();

        Assert.Null(conversation.Entries[0].Translation);
        Assert.Null(conversation.Entries[0].Error);
        Assert.False(conversation.Entries[0].IsWaiting);
        Assert.True(conversation.Entries[0].KeepOriginal);
        Assert.Equal("Stopped before the translation arrived.", conversation.Entries[1].Error);
        Assert.False(conversation.Entries[1].IsWaiting);
    }

    [Fact]
    public async Task Translations_ArriveOutOfOrderWithinAJoinedBlock()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        var first = Segment("one");
        var second = Segment("two");
        session.Accept(first);
        session.Accept(second);
        post.Drain();
        var entry = Assert.Single(conversation.Entries);

        session.Translate(second, "dos", null);
        session.Translate(first, "uno", null);
        post.Drain();

        Assert.Equal("one two", entry.Original);
        Assert.Equal("uno dos", entry.Translation);
    }

    [Fact]
    public async Task PendingSentence_AcceptanceKeepsEntryAndPreview()
    {
        var (vm, conversation, session, post) = CreateQueued();
        await StartAndDrain(vm, post);
        session.Pending(SpokenLanguage.English, "hello");
        session.PendingTranslation(SpokenLanguage.English, "hola");
        post.Drain();
        var live = Assert.Single(conversation.Entries);
        var segment = Segment("hello");

        session.Accept(segment);
        post.Drain();

        Assert.Same(live, Assert.Single(conversation.Entries));
        Assert.Equal("hello", live.Original);
        Assert.Equal("hola", live.Translation);
        Assert.Equal(string.Empty, live.LiveText);
        Assert.Equal(string.Empty, conversation.PendingText);

        session.Translate(segment, "final translation", null);
        post.Drain();

        Assert.Equal("final translation", live.Translation);
    }

    [Fact]
    public async Task NewSession_FirstSentenceAlwaysStartsANewBlock()
    {
        var firstSession = new FakeSession();
        var secondSession = new FakeSession();
        var sessions = new Queue<ICaptionSession>(new ICaptionSession[] { firstSession, secondSession });
        var conversation = new ConversationViewModel(new FakeClipboard());
        var vm = new SessionViewModel(conversation, () => sessions.Dequeue(), string.Empty, action => action());

        await vm.StartAsync();
        firstSession.Accept(Segment("old"));
        await vm.StopAsync();
        await vm.StartAsync();
        secondSession.Accept(Segment("new"));

        Assert.Equal(2, conversation.Entries.Count);
        Assert.Equal("old", conversation.Entries[0].Original);
        Assert.Equal("new", conversation.Entries[1].Original);
    }

    private static (SessionViewModel ViewModel, ConversationViewModel Conversation, FakeSession Session, QueuedPost Post)
        CreateQueued()
    {
        var post = new QueuedPost();
        var conversation = new ConversationViewModel(new FakeClipboard());
        var session = new FakeSession();
        var vm = new SessionViewModel(conversation, () => session, string.Empty, post.Post);
        return (vm, conversation, session, post);
    }

    private static async Task StartAndDrain(SessionViewModel vm, QueuedPost post)
    {
        await vm.StartAsync();
        post.Drain();
        Assert.Equal(ServiceState.Running, vm.State);
    }

    private static CaptionSegment Segment(string text) => new("english", text, CompletedAtUtc);

    private sealed class QueuedPost
    {
        private readonly Queue<Action> _actions = new();

        public void Post(Action action) => _actions.Enqueue(action);

        public void DrainOne()
        {
            if (_actions.Count > 0)
            {
                _actions.Dequeue()();
            }
        }

        public void Drain()
        {
            while (_actions.Count > 0)
            {
                _actions.Dequeue()();
            }
        }
    }

    private sealed class FakeSession : ICaptionSession
    {
        public LanguageMode Mode { get; set; }

        public bool TranslationEnabled { get; set; } = true;

        public event EventHandler<AcceptedSentence>? SentenceAccepted;
        public event EventHandler<TranslatedSegment>? SentenceTranslated;
        public event EventHandler<PendingCaption>? PendingChanged;
        public event EventHandler<PendingTranslation>? PendingTranslated;
        public event EventHandler<Exception>? Failed;

        public Func<Task>? StartHandler { get; set; }
        public Func<Task>? StopHandler { get; set; }
        public Func<ValueTask>? DisposeHandler { get; set; }

        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public List<bool> HiddenRequests { get; } = [];

        public bool HasSubscribers =>
            SentenceAccepted is not null
            || SentenceTranslated is not null
            || PendingChanged is not null
            || PendingTranslated is not null
            || Failed is not null;

        public Task StartAsync()
        {
            StartCount++;
            return StartHandler?.Invoke() ?? Task.CompletedTask;
        }

        public Task StopAsync()
        {
            StopCount++;
            return StopHandler?.Invoke() ?? Task.CompletedTask;
        }

        public Task SetEngineHiddenAsync(bool hidden)
        {
            HiddenRequests.Add(hidden);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return DisposeHandler?.Invoke() ?? ValueTask.CompletedTask;
        }

        public void Accept(
            CaptionSegment segment,
            SpokenLanguage language = SpokenLanguage.English,
            bool willTranslate = true) =>
            SentenceAccepted?.Invoke(this, new AcceptedSentence(segment, language, willTranslate));

        public void Translate(CaptionSegment source, string? translation, string? error) =>
            SentenceTranslated?.Invoke(this, new TranslatedSegment(source, translation, error));

        public void Pending(SpokenLanguage? language, string text) =>
            PendingChanged?.Invoke(this, new PendingCaption(language, text));

        public void PendingTranslation(SpokenLanguage language, string translation) =>
            PendingTranslated?.Invoke(this, new PendingTranslation(language, translation));

        public void Fail(Exception error) => Failed?.Invoke(this, error);
    }
}
