using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="ConversationEntryViewModel"/> and
/// <see cref="ConversationViewModel"/>: the finished-sentence entries, the
/// pending sentence, the text size commands, copying, following and clearing.
/// Pure view-model tests; a fake clipboard stands in for the real one, so no
/// window, no process, no registry and nothing that touches the real system.
/// </summary>
public class ConversationViewModelTests
{
    private static readonly DateTime CompletedAtUtc = new(2026, 12, 23, 14, 30, 45, DateTimeKind.Utc);

    // ---- ConversationEntryViewModel: the constructor ----

    [Fact]
    public void Entry_Constructor_StoresLanguageOriginalAndTime()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.Spanish, "hola", CompletedAtUtc);

        Assert.Equal(SpokenLanguage.Spanish, entry.Language);
        Assert.Equal("hola", entry.Original);
        Assert.Equal(CompletedAtUtc, entry.CompletedAtUtc);
    }

    [Fact]
    public void Entry_Constructor_NullOriginal_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => new ConversationEntryViewModel(SpokenLanguage.English, null!, CompletedAtUtc));
    }

    [Fact]
    public void Entry_LiveConstructor_HasNoSentencesAndUsesStartTime()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, CompletedAtUtc);

        Assert.Equal(string.Empty, entry.Original);
        Assert.Null(entry.Translation);
        Assert.Equal(CompletedAtUtc, entry.CompletedAtUtc);
        Assert.False(entry.HasSentences);
        Assert.Equal(string.Empty, entry.LiveText);
        Assert.Equal(string.Empty, entry.LiveTranslation);
        Assert.Equal(string.Empty, entry.LiveTextPart);
        Assert.Equal(string.Empty, entry.LiveTranslationPart);
        Assert.True(entry.IsWaiting);
    }

    [Fact]
    public void Entry_SetLive_UpdatesPartsWaitingAndNotifications()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, CompletedAtUtc);
        var changed = new List<string?>();
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        entry.SetLive("hello", "hola");

        Assert.Equal("hello", entry.LiveText);
        Assert.Equal("hola", entry.LiveTranslation);
        Assert.Equal("hello", entry.LiveTextPart);
        Assert.Equal("hola", entry.LiveTranslationPart);
        Assert.False(entry.IsWaiting);
        Assert.Contains(nameof(ConversationEntryViewModel.LiveText), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.LiveTextPart), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.LiveTranslation), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.LiveTranslationPart), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.IsWaiting), changed);

        entry.SetLive(string.Empty, string.Empty);

        Assert.True(entry.IsWaiting);
        Assert.Equal(string.Empty, entry.LiveTextPart);
        Assert.Equal(string.Empty, entry.LiveTranslationPart);
    }

    [Fact]
    public void Entry_LiveParts_AddSeparatorsAfterFinishedTextAndTranslation()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.SetTranslation("uno");

        entry.SetLive("two", "dos");

        Assert.Equal(" two", entry.LiveTextPart);
        Assert.Equal(" dos", entry.LiveTranslationPart);
    }

    // ---- ConversationEntryViewModel: labels and time ----

    [Theory]
    [InlineData(SpokenLanguage.English, "English")]
    [InlineData(SpokenLanguage.Spanish, "Spanish")]
    public void Entry_LanguageLabel_ShowsTheLanguageName(SpokenLanguage language, string expected)
    {
        var entry = new ConversationEntryViewModel(language, "x", CompletedAtUtc);

        Assert.Equal(expected, entry.LanguageLabel);
    }

    [Fact]
    public void Entry_TimeText_IsLocalTimeAsHHmmssInvariant()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);

        string expected = CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        Assert.Equal(expected, entry.TimeText);
        Assert.Matches(new Regex(@"^\d{2}:\d{2}:\d{2}$"), entry.TimeText);
    }

    // ---- ConversationEntryViewModel: translation, error and waiting ----

    [Fact]
    public void Entry_New_HasNoTranslationNoErrorAndIsWaiting()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);

        Assert.Null(entry.Translation);
        Assert.Null(entry.Error);
        Assert.True(entry.IsWaiting);
    }

    [Fact]
    public void Entry_SetTranslation_SetsItClearsTheErrorAndLeavesWaiting()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);
        entry.SetError("translation failed");

        entry.SetTranslation("hola");

        Assert.Equal("hola", entry.Translation);
        Assert.Null(entry.Error);
        Assert.False(entry.IsWaiting);
    }

    [Fact]
    public void Entry_SetError_SetsItClearsTheTranslationAndLeavesWaiting()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);
        entry.SetTranslation("hola");

        entry.SetError("translation failed");

        Assert.Equal("translation failed", entry.Error);
        Assert.Null(entry.Translation);
        Assert.False(entry.IsWaiting);
    }

    [Fact]
    public void Entry_SetTranslation_NotifiesTranslationAndIsWaiting()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);
        var changed = new List<string?>();
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        entry.SetTranslation("hola");

        Assert.Contains(nameof(ConversationEntryViewModel.Translation), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.IsWaiting), changed);
    }

    [Fact]
    public void Entry_SetError_NotifiesErrorAndTheClearedTranslation()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "hi", CompletedAtUtc);
        entry.SetTranslation("hola");
        var changed = new List<string?>();
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        entry.SetError("boom");

        Assert.Contains(nameof(ConversationEntryViewModel.Error), changed);
        Assert.Contains(nameof(ConversationEntryViewModel.Translation), changed);
        Assert.Null(entry.Translation);
        Assert.False(entry.IsWaiting);
    }

    [Fact]
    public void Entry_SetUntranslated_ClearsTranslationErrorAndPreviewAndStopsWaiting()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.AppendSentence("two");
        entry.AppendSentence("three", "preview");
        entry.SetTranslation("uno", 0);
        entry.SetError("boom", 1);

        entry.SetUntranslated(0);
        entry.SetUntranslated(1);
        entry.SetUntranslated(2);

        Assert.Equal("one two three", entry.Original);
        Assert.Null(entry.Translation);
        Assert.Null(entry.Error);
        Assert.False(entry.IsWaiting);
        Assert.True(entry.KeepOriginal);
    }

    [Fact]
    public void Entry_MixedBlock_KeepsUntranslatedOriginalAtItsPlace()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.AppendSentence("two");
        entry.AppendSentence("three");
        entry.SetTranslation("uno", 0);
        entry.SetTranslation("tres", 2);

        entry.SetUntranslated(1);

        Assert.Equal("uno two tres", entry.Translation);
        Assert.Null(entry.Error);
        Assert.False(entry.IsWaiting);
        Assert.False(entry.KeepOriginal);
    }

    [Fact]
    public void Entry_UntranslatedBlockWithLiveTranslation_KeepsOriginal()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.SetUntranslated();

        entry.SetLive("next", "live translation");

        Assert.Null(entry.Translation);
        Assert.False(entry.IsWaiting);
        Assert.True(entry.KeepOriginal);
        Assert.Equal("live translation", entry.LiveTranslation);
    }

    [Fact]
    public void Entry_KeepOriginal_TracksWaitingAndNotifies()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        var changed = new List<string?>();
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(entry.KeepOriginal);
        entry.SetTranslation("uno");

        Assert.False(entry.KeepOriginal);
        Assert.Contains(nameof(ConversationEntryViewModel.KeepOriginal), changed);

        entry.SetUntranslated();

        Assert.True(entry.KeepOriginal);
        Assert.Contains(nameof(ConversationEntryViewModel.KeepOriginal), changed);
    }

    // ---- ConversationViewModel: the initial state ----

    [Fact]
    public void ViewModel_New_IsEmptyAndAtTheDefaultTextSize()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        Assert.Empty(vm.Entries);
        Assert.Equal(string.Empty, vm.PendingText);
        Assert.Null(vm.PendingLanguage);
        Assert.Equal(string.Empty, vm.PendingTranslation);
        Assert.False(vm.HasContent);
        Assert.Equal(14, vm.TextSize);
        Assert.Equal(18, vm.TranslationTextSize);
        Assert.True(vm.IsFollowing);
        Assert.Equal(string.Empty, vm.CopyMessage);
        Assert.False(vm.ClearCommand.CanExecute(null));
        Assert.False(vm.JumpToNewestCommand.CanExecute(null));
        Assert.True(vm.LargerTextCommand.CanExecute(null));
        Assert.False(vm.SmallerTextCommand.CanExecute(null));
        Assert.False(vm.CopyAllCommand.CanExecute(null));
        Assert.False(vm.CopyOriginalCommand.CanExecute(null));
        Assert.False(vm.CopyTranslationCommand.CanExecute(null));
    }

    // ---- ConversationViewModel: Add ----

    [Fact]
    public void Add_AppendsNewestLastAndReturnsTheEntry()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        var first = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        var second = vm.Add(SpokenLanguage.Spanish, "two", CompletedAtUtc.AddSeconds(1));

        Assert.Same(first, vm.Entries[0]);
        Assert.Same(second, vm.Entries[1]);
        Assert.Equal("two", vm.Entries[vm.Entries.Count - 1].Original);
        Assert.Equal(SpokenLanguage.Spanish, vm.Entries[1].Language);
        Assert.True(vm.HasContent);
        Assert.True(vm.ClearCommand.CanExecute(null));
    }

    [Fact]
    public void Add_FirstEntry_NotifiesHasContent()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Add(SpokenLanguage.English, "hi", CompletedAtUtc);

        Assert.True(vm.HasContent);
        Assert.Contains(nameof(ConversationViewModel.HasContent), changed);
    }

    [Fact]
    public void Add_TwoThousandEntries_NoneDroppedAndInOrder()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        for (int i = 0; i < 2000; i++)
        {
            vm.Add(SpokenLanguage.English, $"sentence {i}", CompletedAtUtc.AddSeconds(i));
        }

        Assert.Equal(2000, vm.Entries.Count);
        for (int i = 0; i < 2000; i++)
        {
            Assert.Equal($"sentence {i}", vm.Entries[i].Original);
            Assert.Equal(CompletedAtUtc.AddSeconds(i), vm.Entries[i].CompletedAtUtc);
        }
    }

    // ---- ConversationViewModel: the pending sentence ----

    [Fact]
    public void SetPending_NullText_BecomesTheEmptyString()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        vm.SetPending(SpokenLanguage.Spanish, null);

        Assert.Equal(string.Empty, vm.PendingText);
        Assert.Equal(SpokenLanguage.Spanish, vm.PendingLanguage);
        Assert.False(vm.HasContent);
        Assert.False(vm.ClearCommand.CanExecute(null));
    }

    [Fact]
    public void SetPending_Text_NotifiesThePendingPropertiesAndGivesContent()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SetPending(SpokenLanguage.English, "um…");

        Assert.Equal("um…", vm.PendingText);
        Assert.Equal(SpokenLanguage.English, vm.PendingLanguage);
        Assert.True(vm.HasContent);
        Assert.Contains(nameof(ConversationViewModel.PendingText), changed);
        Assert.Contains(nameof(ConversationViewModel.PendingLanguage), changed);
        Assert.Contains(nameof(ConversationViewModel.HasContent), changed);
        Assert.True(vm.ClearCommand.CanExecute(null));
    }

    [Fact]
    public void SetPending_ReplacesThePreviousTextAndLanguage()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPending(SpokenLanguage.Spanish, "hola");

        Assert.Equal("hola", vm.PendingText);
        Assert.Equal(SpokenLanguage.Spanish, vm.PendingLanguage);
    }

    [Fact]
    public void SetPendingTranslation_WithoutPendingText_IsIgnored()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        vm.SetPendingTranslation("hola");

        Assert.Equal(string.Empty, vm.PendingTranslation);
    }

    [Fact]
    public void SetPendingTranslation_NullBecomesEmptyAndNotifiesDependents()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPendingTranslation("hola");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.SetPendingTranslation(null);

        Assert.Equal(string.Empty, vm.PendingTranslation);
        Assert.Contains(nameof(ConversationViewModel.PendingTranslation), changed);
    }

    [Fact]
    public void SetPending_SameLanguageAndNonemptyText_KeepsTranslation()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPendingTranslation("hola");

        vm.SetPending(SpokenLanguage.English, "hello again");

        Assert.Equal("hola", vm.PendingTranslation);
    }

    [Fact]
    public void SetPending_LanguageChangeOrEmptyText_ClearsTranslation()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPendingTranslation("hola");

        vm.SetPending(SpokenLanguage.Spanish, "hola");
        Assert.Equal(string.Empty, vm.PendingTranslation);

        vm.SetPendingTranslation("hola");
        vm.SetPending(SpokenLanguage.Spanish, string.Empty);
        Assert.Equal(string.Empty, vm.PendingTranslation);

        vm.SetPending(SpokenLanguage.Spanish, "hola");
        vm.SetPendingTranslation("hola");
        vm.SetPending(SpokenLanguage.Spanish, null);
        Assert.Equal(string.Empty, vm.PendingTranslation);
    }

    [Fact]
    public void SetPending_LiveSentenceKeepsItsEntryWhenItFinishes()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        first.Entry.SetTranslation("uno");
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.English, "two");
        vm.SetPendingTranslation("dos");
        var live = Assert.Single(vm.Entries);

        Assert.Same(first.Entry, live);
        Assert.Equal("two", live.LiveText);
        Assert.Equal("dos", live.LiveTranslation);

        var accepted = vm.AddSentence(
            SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.1));

        Assert.Same(live, accepted.Entry);
        Assert.Single(vm.Entries);
        Assert.Equal("one two", live.Original);
        Assert.Equal("uno dos", live.Translation);
        Assert.Equal(string.Empty, live.LiveText);
        Assert.Equal(string.Empty, live.LiveTranslation);
        Assert.Equal(string.Empty, vm.PendingText);

        live.SetTranslation("final dos", accepted.Sentence);
        Assert.Equal("uno final dos", live.Translation);
    }

    [Fact]
    public void AddSentence_LiveTranslationToFinalTranslation_KeepsIsWaitingFalseWithoutNotification()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        vm.SetPending(SpokenLanguage.English, "two");
        var live = Assert.Single(vm.Entries);
        vm.SetPendingTranslation("dos");
        Assert.False(live.IsWaiting);
        var changed = new List<string?>();
        live.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var accepted = vm.AddSentence(
            SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.1));

        Assert.Same(live, accepted.Entry);
        Assert.Equal("dos", live.Translation);
        Assert.False(live.IsWaiting);

        live.SetTranslation("final dos", accepted.Sentence);

        Assert.Equal("final dos", live.Translation);
        Assert.False(live.IsWaiting);
        Assert.DoesNotContain(nameof(ConversationEntryViewModel.IsWaiting), changed);
    }

    [Fact]
    public void SetPending_LanguageChangeAndEmptyText_RemoveLiveOnlyBlocks()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        var english = Assert.Single(vm.Entries);
        vm.SetPendingTranslation("hola");

        vm.SetPending(SpokenLanguage.Spanish, "hola");

        var spanish = Assert.Single(vm.Entries);
        Assert.NotSame(english, spanish);
        Assert.Equal(string.Empty, english.LiveText);
        Assert.Equal("hola", spanish.LiveText);
        Assert.Equal(string.Empty, spanish.LiveTranslation);
        Assert.Equal(string.Empty, vm.PendingTranslation);

        vm.SetPending(SpokenLanguage.Spanish, string.Empty);
        Assert.Empty(vm.Entries);
        Assert.Equal(string.Empty, spanish.LiveText);

        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPending(null, "ignored");
        Assert.Empty(vm.Entries);
    }

    [Fact]
    public void SetPending_SameLiveLanguage_DoesNotChooseTheBlockAgain()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.English, "two");
        time.Advance(TimeSpan.FromSeconds(10));

        vm.SetPending(SpokenLanguage.English, "updated");

        Assert.Same(first.Entry, Assert.Single(vm.Entries));
        Assert.Equal("updated", first.Entry.LiveText);
    }

    [Fact]
    public void SetPending_AtParagraphPause_StartsALiveOnlyBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.5));

        vm.SetPending(SpokenLanguage.English, "two");

        Assert.Equal(2, vm.Entries.Count);
        Assert.NotSame(first.Entry, vm.Entries[1]);
        Assert.False(vm.Entries[1].HasSentences);
        Assert.Equal(string.Empty, vm.Entries[1].Original);
        Assert.Equal("two", vm.Entries[1].LiveText);
    }

    [Fact]
    public void SetPending_AtOneHundredWords_StartsALiveOnlyBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        string original = string.Join(" ", Enumerable.Repeat("word", 100));
        vm.AddSentence(SpokenLanguage.English, original, CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));

        vm.SetPending(SpokenLanguage.English, "next");

        Assert.Equal(2, vm.Entries.Count);
        Assert.False(vm.Entries[1].HasSentences);
        Assert.Equal("next", vm.Entries[1].LiveText);
    }

    [Fact]
    public void StartNewBlock_NextPendingTextStartsANewBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.StartNewBlock();

        vm.SetPending(SpokenLanguage.English, "live");

        Assert.Equal(2, vm.Entries.Count);
        Assert.NotSame(first.Entry, vm.Entries[1]);
        Assert.False(vm.Entries[1].HasSentences);
    }

    [Fact]
    public void AddSentence_LateCompletedSentence_KeepsFollowingLiveTextInSameBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        vm.SetPending(SpokenLanguage.English, "two");
        var live = Assert.Single(vm.Entries);

        var accepted = vm.AddSentence(
            SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(-2));

        Assert.Same(live, accepted.Entry);
        vm.SetPending(SpokenLanguage.English, "three");

        Assert.Same(live, Assert.Single(vm.Entries));
        Assert.Equal("two", live.Original);
        Assert.Equal("three", live.LiveText);
    }

    [Fact]
    public void AddSentence_DifferentLanguage_MovesPendingTextAndTranslationAfterIt()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.Spanish, "dos");
        vm.SetPendingTranslation("translation");

        var accepted = vm.AddSentence(
            SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.1));

        Assert.Same(first.Entry, accepted.Entry);
        Assert.Equal("one two", first.Entry.Original);
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("dos", vm.PendingText);
        Assert.Equal("translation", vm.PendingTranslation);
        var live = vm.Entries.Single(entry => entry.LiveText.Length > 0);
        Assert.Equal(SpokenLanguage.Spanish, live.Language);
        Assert.Equal("dos", live.LiveText);
        Assert.Equal("translation", live.LiveTranslation);
    }

    [Fact]
    public void AddSentence_ForcedNewBlock_DoesNotRecreateSameLanguageLiveText()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.English, "two");
        vm.StartNewBlock();

        var accepted = vm.AddSentence(
            SpokenLanguage.English, "two finished", CompletedAtUtc.AddSeconds(0.1));

        Assert.NotSame(first.Entry, accepted.Entry);
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("one", first.Entry.Original);
        Assert.Equal(string.Empty, first.Entry.LiveText);
        Assert.Equal("two finished", accepted.Entry.Original);
        Assert.Equal(string.Empty, accepted.Entry.LiveText);
        Assert.Equal(string.Empty, vm.PendingText);
        Assert.Equal(string.Empty, vm.PendingTranslation);
    }

    [Fact]
    public void Add_ClearsPendingTranslation()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPendingTranslation("hola");

        vm.Add(SpokenLanguage.English, "finished", CompletedAtUtc);

        Assert.Equal(string.Empty, vm.PendingTranslation);
    }

    [Fact]
    public void Clear_ClearsPendingTranslation()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.SetPending(SpokenLanguage.English, "hello");
        vm.SetPendingTranslation("hola");

        vm.ClearCommand.Execute(null);

        Assert.Equal(string.Empty, vm.PendingTranslation);
    }

    // ---- ConversationViewModel: text size ----

    [Fact]
    public void LargerTextCommand_StepsByTwo_StopsAt48AndRaisesCanExecuteChanged()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        int raised = 0;
        vm.LargerTextCommand.CanExecuteChanged += (_, _) => raised++;

        while (vm.LargerTextCommand.CanExecute(null))
        {
            vm.LargerTextCommand.Execute(null);
        }

        Assert.Equal(48, vm.TextSize);
        Assert.Equal(52, vm.TranslationTextSize);
        Assert.False(vm.LargerTextCommand.CanExecute(null));
        Assert.True(vm.SmallerTextCommand.CanExecute(null));
        Assert.True(raised > 0);
    }

    [Fact]
    public void LargerTextCommand_ExecutedAtTheMaximum_DoesNotExceed48()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        while (vm.TextSize < 48)
        {
            vm.LargerTextCommand.Execute(null);
        }

        vm.LargerTextCommand.Execute(null); // disabled in the UI, clamped anyway

        Assert.Equal(48, vm.TextSize);
    }

    [Fact]
    public void SmallerTextCommand_StepsByTwo_StopsAt14AndRaisesCanExecuteChanged()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.LargerTextCommand.Execute(null);
        int raised = 0;
        vm.SmallerTextCommand.CanExecuteChanged += (_, _) => raised++;

        while (vm.SmallerTextCommand.CanExecute(null))
        {
            vm.SmallerTextCommand.Execute(null);
        }

        Assert.Equal(14, vm.TextSize);
        Assert.Equal(18, vm.TranslationTextSize);
        Assert.False(vm.SmallerTextCommand.CanExecute(null));
        Assert.True(vm.LargerTextCommand.CanExecute(null));
        Assert.True(raised > 0);
    }

    [Fact]
    public void SmallerTextCommand_ExecutedAtTheMinimum_DoesNotGoBelow14()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.LargerTextCommand.Execute(null);

        while (vm.TextSize > 14)
        {
            vm.SmallerTextCommand.Execute(null);
        }

        vm.SmallerTextCommand.Execute(null); // disabled in the UI, clamped anyway

        Assert.Equal(14, vm.TextSize);
    }

    [Fact]
    public void TextSize_Change_NotifiesTextSizeAndTranslationTextSize()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.LargerTextCommand.Execute(null);

        Assert.Equal(16, vm.TextSize);
        Assert.Equal(20, vm.TranslationTextSize);
        Assert.Equal(16, vm.OriginalTextSize);
        Assert.Contains(nameof(ConversationViewModel.TextSize), changed);
        Assert.Contains(nameof(ConversationViewModel.TranslationTextSize), changed);
        Assert.Contains(nameof(ConversationViewModel.OriginalTextSize), changed);
    }

    // ---- ConversationViewModel: following ----

    [Fact]
    public void IsFollowing_SetByView_NotifiesAndControlsJumpToNewest()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(vm.IsFollowing);
        Assert.False(vm.JumpToNewestCommand.CanExecute(null));

        vm.IsFollowing = false;

        Assert.False(vm.IsFollowing);
        Assert.Contains(nameof(ConversationViewModel.IsFollowing), changed);
        Assert.True(vm.JumpToNewestCommand.CanExecute(null));

        vm.JumpToNewestCommand.Execute(null);

        Assert.True(vm.IsFollowing);
        Assert.False(vm.JumpToNewestCommand.CanExecute(null));
    }

    // ---- ConversationEntryViewModel: joined sentences ----

    [Fact]
    public void Entry_AppendSentence_JoinsOriginalsAndKeepsTheFirstTime()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);

        int index = entry.AppendSentence("two");

        Assert.Equal(1, index);
        Assert.Equal("one two", entry.Original);
        Assert.Equal(CompletedAtUtc, entry.CompletedAtUtc);
        Assert.True(entry.IsWaiting);
    }

    [Fact]
    public void Entry_TranslationsCanArriveOutOfOrder()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.AppendSentence("two");

        entry.SetTranslation("dos", 1);

        Assert.Equal("… dos", entry.Translation);
        Assert.False(entry.IsWaiting);

        entry.SetTranslation("uno", 0);

        Assert.Equal("uno dos", entry.Translation);
        Assert.Null(entry.Error);
    }

    [Fact]
    public void Entry_PreviewIsReplacedByFinalTranslationOrError()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, CompletedAtUtc);

        int index = entry.AppendSentence("hello", "hola");

        Assert.Equal(0, index);
        Assert.Equal("hello", entry.Original);
        Assert.Equal("hola", entry.Translation);
        Assert.True(entry.HasSentences);

        entry.SetTranslation("final translation", index);
        Assert.Equal("final translation", entry.Translation);

        entry.AppendSentence("next", "preview");
        Assert.Equal("final translation preview", entry.Translation);

        entry.SetError("boom", 1);
        Assert.Equal("final translation", entry.Translation);
        Assert.Equal("boom", entry.Error);
    }

    [Fact]
    public void Entry_FailedSentenceBetweenTranslations_OmitsItAndKeepsTheError()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.AppendSentence("two");
        entry.AppendSentence("three");
        entry.SetTranslation("uno", 0);
        entry.SetTranslation("tres", 2);

        entry.SetError("boom", 1);

        Assert.Equal("uno tres", entry.Translation);
        Assert.Equal("boom", entry.Error);
        Assert.False(entry.IsWaiting);
    }

    [Fact]
    public void Entry_Error_IsTheNewestFailedSentence()
    {
        var entry = new ConversationEntryViewModel(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.AppendSentence("two");

        entry.SetError("first error", 0);
        entry.SetError("second error", 1);

        Assert.Equal("second error", entry.Error);
        Assert.Null(entry.Translation);
    }

    // ---- ConversationViewModel: AddSentence ----

    [Fact]
    public void AddSentence_JustUnderParagraphPause_JoinsTheLastBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard, time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.499));
        vm.SetPending(SpokenLanguage.English, "two");

        var second = vm.AddSentence(SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.499));

        Assert.Same(first.Entry, second.Entry);
        Assert.Equal(1, second.Sentence);
        Assert.Equal("one two", first.Entry.Original);
        Assert.Equal(CompletedAtUtc, first.Entry.CompletedAtUtc);
        Assert.Single(vm.Entries);
    }

    [Fact]
    public void AddSentence_DifferentLanguage_StartsANewBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);

        var second = vm.AddSentence(SpokenLanguage.Spanish, "dos", CompletedAtUtc.AddSeconds(1));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(0, second.Sentence);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void AddSentence_ParagraphPause_StartsANewBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);

        var second = vm.AddSentence(SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.5));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void AddSentence_PendingTextAfterPause_StartsItsOwnBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(1));
        vm.SetPending(SpokenLanguage.English, "pending");
        var second = vm.AddSentence(SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(2));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("two", second.Entry.Original);

        time.Advance(TimeSpan.FromSeconds(10));
        vm.SetPending(SpokenLanguage.English, "still pending");
        var third = vm.AddSentence(SpokenLanguage.English, "three", CompletedAtUtc.AddSeconds(12));

        Assert.NotSame(second.Entry, third.Entry);
        Assert.Equal(3, vm.Entries.Count);
        Assert.Equal("three", third.Entry.Original);
    }

    [Fact]
    public void AddSentence_AtOneHundredWords_StartsANewBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        string original = string.Join(" ", Enumerable.Repeat("word", 100));
        var first = vm.AddSentence(SpokenLanguage.English, original, CompletedAtUtc);

        var second = vm.AddSentence(SpokenLanguage.English, "next", CompletedAtUtc.AddSeconds(1));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void AddSentence_ChineseParagraphAtOneHundredWords_StartsANewBlock()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        string original = new string('你', 200);
        var first = vm.AddSentence(SpokenLanguage.English, original, CompletedAtUtc);

        var second = vm.AddSentence(
            SpokenLanguage.English, "next", CompletedAtUtc.AddSeconds(0.1));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void AddSentence_ChineseParagraphBelowOneHundredWords_StaysJoined()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        string original = new string('你', 198);
        var first = vm.AddSentence(SpokenLanguage.English, original, CompletedAtUtc);

        var second = vm.AddSentence(
            SpokenLanguage.English, "next", CompletedAtUtc.AddSeconds(0.1));

        Assert.Same(first.Entry, second.Entry);
        Assert.Single(vm.Entries);
        Assert.Equal(1, second.Sentence);
    }

    [Fact]
    public void Clear_ForgetsThePendingStartAndPreviousSentence()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        vm.AddSentence(SpokenLanguage.English, "old", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(1));
        vm.SetPending(SpokenLanguage.English, "pending");
        vm.ClearCommand.Execute(null);

        var first = vm.AddSentence(SpokenLanguage.English, "new", CompletedAtUtc.AddSeconds(2));
        var second = vm.AddSentence(SpokenLanguage.English, "next", CompletedAtUtc.AddSeconds(20));

        Assert.NotSame(first.Entry, second.Entry);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void JoinedBlock_CopyCommandsUseAllSentences()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard, time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.English, "two");
        var second = vm.AddSentence(SpokenLanguage.English, "two", CompletedAtUtc.AddSeconds(0.1));
        first.Entry.SetTranslation("uno", 0);
        first.Entry.SetTranslation("dos", second.Sentence);

        vm.CopyOriginalCommand.Execute(first.Entry);
        vm.CopyTranslationCommand.Execute(first.Entry);
        vm.CopyAllCommand.Execute(null);

        string timeText = CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Equal(
            ["one two", "uno dos", $"[{timeText}] English: one two{Environment.NewLine}uno dos"],
            clipboard.Written);
    }

    // ---- ConversationViewModel: copying ----

    [Fact]
    public void CopyCommands_LiveOnlyBlockCannotCopyAndRaiseWhenItGetsASentence()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var vm = new ConversationViewModel(new FakeClipboard(), time);
        vm.SetPending(SpokenLanguage.English, "live");
        var live = Assert.Single(vm.Entries);
        int originalRaised = 0;
        int allRaised = 0;
        vm.CopyOriginalCommand.CanExecuteChanged += (_, _) => originalRaised++;
        vm.CopyAllCommand.CanExecuteChanged += (_, _) => allRaised++;

        Assert.False(vm.CopyOriginalCommand.CanExecute(live));
        Assert.False(vm.CopyAllCommand.CanExecute(null));

        vm.AddSentence(SpokenLanguage.English, "finished", time.GetUtcNow().UtcDateTime);

        Assert.True(vm.CopyOriginalCommand.CanExecute(live));
        Assert.True(vm.CopyAllCommand.CanExecute(null));
        Assert.True(originalRaised > 0);
        Assert.True(allRaised > 0);
    }

    [Fact]
    public void CopyAllCommand_ExcludesLiveTextAndLiveOnlyBlocks()
    {
        var time = new FakeTimeProvider(CompletedAtUtc);
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard, time);
        var first = vm.AddSentence(SpokenLanguage.English, "one", CompletedAtUtc);
        first.Entry.SetTranslation("uno");
        time.Advance(TimeSpan.FromSeconds(0.1));
        vm.SetPending(SpokenLanguage.English, "live words");
        vm.SetPendingTranslation("live translation");
        string timeText = CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string expected = $"[{timeText}] English: one{Environment.NewLine}uno";

        vm.CopyAllCommand.Execute(null);

        Assert.Equal([expected], clipboard.Written);

        vm.SetPending(SpokenLanguage.Spanish, "live only");
        vm.CopyAllCommand.Execute(null);

        Assert.Equal([expected, expected], clipboard.Written);
        Assert.DoesNotContain("live", clipboard.Written[^1]);
    }

    [Fact]
    public void CopyOriginalCommand_CopiesTheEntryOriginalAndSetsCopied()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        var entry = vm.Add(SpokenLanguage.English, "hello world", CompletedAtUtc);

        vm.CopyOriginalCommand.Execute(entry);

        Assert.Equal(["hello world"], clipboard.Written);
        Assert.Equal("Copied.", vm.CopyMessage);
    }

    [Fact]
    public void CopyOriginalCommand_NullOrWrongParameter_CannotExecuteAndCopiesNothing()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        vm.Add(SpokenLanguage.English, "hi", CompletedAtUtc);

        Assert.False(vm.CopyOriginalCommand.CanExecute(null));
        Assert.False(vm.CopyOriginalCommand.CanExecute("not an entry"));

        vm.CopyOriginalCommand.Execute(null);
        vm.CopyOriginalCommand.Execute("not an entry");

        Assert.Empty(clipboard.Written);
        Assert.Equal(string.Empty, vm.CopyMessage);
    }

    [Fact]
    public void CopyTranslationCommand_CopiesTheTranslationAndSetsCopied()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        var entry = vm.Add(SpokenLanguage.English, "hello", CompletedAtUtc);
        entry.SetTranslation("hola");

        vm.CopyTranslationCommand.Execute(entry);

        Assert.Equal(["hola"], clipboard.Written);
        Assert.Equal("Copied.", vm.CopyMessage);
    }

    [Fact]
    public void CopyTranslationCommand_WithoutTranslation_CannotExecuteAndCopiesNothing()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        var entry = vm.Add(SpokenLanguage.English, "hello", CompletedAtUtc);

        Assert.False(vm.CopyTranslationCommand.CanExecute(entry));

        vm.CopyTranslationCommand.Execute(entry);

        Assert.Empty(clipboard.Written);
        Assert.Equal(string.Empty, vm.CopyMessage);
    }

    [Fact]
    public void CopyTranslationCommand_CanExecuteChanged_RaisedWhenTheTranslationChanges()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var entry = vm.Add(SpokenLanguage.English, "hello", CompletedAtUtc);
        int raised = 0;
        vm.CopyTranslationCommand.CanExecuteChanged += (_, _) => raised++;

        entry.SetTranslation("hola");

        Assert.Equal(1, raised);
        Assert.True(vm.CopyTranslationCommand.CanExecute(entry));

        entry.SetError("translation failed");

        Assert.Equal(2, raised);
        Assert.False(vm.CopyTranslationCommand.CanExecute(entry));
    }

    [Fact]
    public void CopyAllCommand_CopiesBlocksOldestFirst_SeparatedByAnEmptyLine()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        var first = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        first.SetTranslation("uno");
        var second = vm.Add(SpokenLanguage.Spanish, "dos", CompletedAtUtc.AddSeconds(1));
        second.SetError("translation failed");
        vm.SetPending(SpokenLanguage.English, "pending text");

        vm.CopyAllCommand.Execute(null);

        string firstTime = CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string secondTime = CompletedAtUtc.AddSeconds(1).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string expected =
            $"[{firstTime}] English: one{Environment.NewLine}uno" +
            $"{Environment.NewLine}{Environment.NewLine}" +
            $"[{secondTime}] Spanish: dos";

        Assert.Equal([expected], clipboard.Written);
        Assert.Equal("Copied.", vm.CopyMessage);
    }

    [Fact]
    public void CopyAllCommand_WithoutEntries_CannotExecute_RaisesWhenEntriesComeAndGo()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        int raised = 0;
        vm.CopyAllCommand.CanExecuteChanged += (_, _) => raised++;

        Assert.False(vm.CopyAllCommand.CanExecute(null));

        vm.Add(SpokenLanguage.English, "hi", CompletedAtUtc);

        Assert.True(vm.CopyAllCommand.CanExecute(null));
        Assert.Equal(1, raised);

        vm.ClearCommand.Execute(null);

        Assert.False(vm.CopyAllCommand.CanExecute(null));
        Assert.Equal(2, raised);
    }

    [Fact]
    public void CopyMessage_NotifiesWhenCopyRunsAndWhenAnEntryIsAdded()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var entry = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.CopyOriginalCommand.Execute(entry);
        vm.Add(SpokenLanguage.English, "two", CompletedAtUtc);

        Assert.Equal(string.Empty, vm.CopyMessage);
        Assert.Equal(
            2,
            changed.Count(name => name == nameof(ConversationViewModel.CopyMessage)));
    }

    [Fact]
    public void Clear_RemovesTheCopyMessage()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        var entry = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        vm.CopyOriginalCommand.Execute(entry);

        vm.ClearCommand.Execute(null);

        Assert.Equal(string.Empty, vm.CopyMessage);
    }

    [Fact]
    public void Copy_WhenTheClipboardRefuses_SetsTheFailureMessage()
    {
        var clipboard = new FakeClipboard { Result = false };
        var vm = new ConversationViewModel(clipboard);
        var entry = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.SetTranslation("uno");

        vm.CopyOriginalCommand.Execute(entry);
        Assert.Equal("Could not copy. Please try again.", vm.CopyMessage);

        vm.CopyTranslationCommand.Execute(entry);
        Assert.Equal("Could not copy. Please try again.", vm.CopyMessage);

        vm.CopyAllCommand.Execute(null);
        Assert.Equal("Could not copy. Please try again.", vm.CopyMessage);
        Assert.Equal(3, clipboard.Written.Count);
    }

    [Fact]
    public void AddAndSetPending_DoNotCopyAnythingWithoutAClick()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        var entry = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.SetTranslation("uno");
        vm.SetPending(SpokenLanguage.English, "um…");

        Assert.Empty(clipboard.Written);
        Assert.Equal(string.Empty, vm.CopyMessage);
    }

    // ---- ConversationViewModel: Clear ----

    [Fact]
    public void Clear_RemovesEverythingExceptTheTextSizeAndResetsFollowing()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        vm.Add(SpokenLanguage.Spanish, "two", CompletedAtUtc.AddSeconds(1));
        vm.SetPending(SpokenLanguage.English, "hmm");
        for (int i = 0; i < 3; i++)
        {
            vm.LargerTextCommand.Execute(null);
        }

        vm.IsFollowing = false;
        vm.ClearCommand.Execute(null);

        Assert.Empty(vm.Entries);
        Assert.Equal(string.Empty, vm.PendingText);
        Assert.Null(vm.PendingLanguage);
        Assert.True(vm.IsFollowing);
        Assert.Equal(20, vm.TextSize);
        Assert.Equal(24, vm.TranslationTextSize);
        Assert.False(vm.HasContent);
        Assert.False(vm.ClearCommand.CanExecute(null));
        Assert.False(vm.JumpToNewestCommand.CanExecute(null));
    }

    [Fact]
    public void Clear_NotifiesHasContentFalse()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.Add(SpokenLanguage.English, "hi", CompletedAtUtc);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.ClearCommand.Execute(null);

        Assert.False(vm.HasContent);
        Assert.Contains(nameof(ConversationViewModel.HasContent), changed);
    }

    // ---- ConversationViewModel: caption view ----

    [Fact]
    public void ViewModel_New_UsesBothView()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        Assert.Equal(CaptionView.Both, vm.View);
        Assert.True(vm.ShowOriginal);
        Assert.True(vm.ShowTranslation);
        Assert.Equal(vm.TextSize, vm.OriginalTextSize);
        Assert.True(vm.IsBothView);
        Assert.False(vm.IsOriginalOnlyView);
        Assert.False(vm.IsTranslationOnlyView);
    }

    [Fact]
    public void View_ChangesVisibilitySizeAndNotifies()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.LargerTextCommand.Execute(null);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.View = CaptionView.OriginalOnly;

        Assert.Equal(CaptionView.OriginalOnly, vm.View);
        Assert.True(vm.ShowOriginal);
        Assert.False(vm.ShowTranslation);
        Assert.Equal(vm.TranslationTextSize, vm.OriginalTextSize);
        Assert.False(vm.IsBothView);
        Assert.True(vm.IsOriginalOnlyView);
        Assert.False(vm.IsTranslationOnlyView);
        Assert.Contains(nameof(ConversationViewModel.View), changed);
        Assert.Contains(nameof(ConversationViewModel.ShowOriginal), changed);
        Assert.Contains(nameof(ConversationViewModel.ShowTranslation), changed);
        Assert.Contains(nameof(ConversationViewModel.OriginalTextSize), changed);
        Assert.Contains(nameof(ConversationViewModel.IsBothView), changed);
        Assert.Contains(nameof(ConversationViewModel.IsOriginalOnlyView), changed);
        Assert.Contains(nameof(ConversationViewModel.IsTranslationOnlyView), changed);

        vm.View = CaptionView.TranslationOnly;

        Assert.False(vm.ShowOriginal);
        Assert.True(vm.ShowTranslation);
        Assert.Equal(vm.TextSize, vm.OriginalTextSize);
        Assert.True(vm.IsTranslationOnlyView);

        vm.View = CaptionView.Both;

        Assert.True(vm.ShowOriginal);
        Assert.True(vm.ShowTranslation);
        Assert.True(vm.IsBothView);
    }

    [Fact]
    public void ViewChoiceBools_SelectViewAndIgnoreFalse()
    {
        var vm = new ConversationViewModel(new FakeClipboard());

        vm.IsOriginalOnlyView = true;
        Assert.Equal(CaptionView.OriginalOnly, vm.View);
        vm.IsOriginalOnlyView = false;
        Assert.Equal(CaptionView.OriginalOnly, vm.View);

        vm.IsTranslationOnlyView = true;
        Assert.Equal(CaptionView.TranslationOnly, vm.View);
        vm.IsTranslationOnlyView = false;
        Assert.Equal(CaptionView.TranslationOnly, vm.View);

        vm.IsBothView = true;
        Assert.Equal(CaptionView.Both, vm.View);
        vm.IsBothView = false;
        Assert.Equal(CaptionView.Both, vm.View);
    }

    [Fact]
    public void View_UndefinedValue_IsTreatedAsBoth()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.View = CaptionView.OriginalOnly;

        vm.View = (CaptionView)999;

        Assert.Equal(CaptionView.Both, vm.View);
        Assert.True(vm.ShowOriginal);
        Assert.True(vm.ShowTranslation);
        Assert.Equal(vm.TextSize, vm.OriginalTextSize);
        Assert.True(vm.IsBothView);
        Assert.False(vm.IsOriginalOnlyView);
        Assert.False(vm.IsTranslationOnlyView);
    }

    [Fact]
    public void CopyAll_OriginalOnly_LeavesOutTranslations()
    {
        var clipboard = new FakeClipboard();
        var vm = new ConversationViewModel(clipboard);
        vm.View = CaptionView.OriginalOnly;
        var entry = vm.Add(SpokenLanguage.English, "one", CompletedAtUtc);
        entry.SetTranslation("uno");

        vm.CopyAllCommand.Execute(null);

        string timeText = CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        Assert.Equal([$"[{timeText}] English: one"], clipboard.Written);
    }

    [Fact]
    public void Clear_KeepsView()
    {
        var vm = new ConversationViewModel(new FakeClipboard());
        vm.View = CaptionView.OriginalOnly;
        vm.Add(SpokenLanguage.English, "hi", CompletedAtUtc);

        vm.ClearCommand.Execute(null);

        Assert.Equal(CaptionView.OriginalOnly, vm.View);
        Assert.True(vm.ShowOriginal);
        Assert.False(vm.ShowTranslation);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public FakeTimeProvider(DateTime utcNow) => Now = new DateTimeOffset(utcNow);

        public DateTimeOffset Now { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan duration) => Now += duration;
    }
}

/// <summary>
/// A fake <see cref="IClipboardService"/> that records every text the view
/// models asked it to copy and always reports the configured result; the
/// tests never touch the real clipboard.
/// </summary>
public sealed class FakeClipboard : IClipboardService
{
    /// <summary>The result <see cref="TrySetText"/> reports; false makes the clipboard "refuse".</summary>
    public bool Result { get; init; } = true;

    /// <summary>Every text asked to be copied, in order, whether it was accepted or refused.</summary>
    public List<string> Written { get; } = new();

    /// <inheritdoc/>
    public bool TrySetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Written.Add(text);
        return Result;
    }
}