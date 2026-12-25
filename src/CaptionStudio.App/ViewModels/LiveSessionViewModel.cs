using System.Windows.Input;
using CaptionStudio.App.Commands;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for the Live Session dashboard: one shared caption session and
/// the large conversation view that fills the rest of the page.
/// </summary>
public sealed class LiveSessionViewModel : ViewModelBase
{
    private bool _isCaptionsOnly;

    public LiveSessionViewModel(
        ConversationViewModel conversation,
        SessionViewModel session,
        LanguagePairViewModel? languages = null)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(session);

        Conversation = conversation;
        Session = session;
        Languages = languages;
        ToggleCaptionsOnlyCommand = new RelayCommand(() => IsCaptionsOnly = !IsCaptionsOnly);
    }

    /// <summary>The large conversation view; starts empty.</summary>
    public ConversationViewModel Conversation { get; }

    /// <summary>The one caption session shared by the shell and Diagnostics.</summary>
    public SessionViewModel Session { get; }

    /// <summary>The optional language pair used by the Live Session page.</summary>
    public LanguagePairViewModel? Languages { get; }

    /// <summary>Whether only the caption area is visible.</summary>
    public bool IsCaptionsOnly
    {
        get => _isCaptionsOnly;
        set => SetProperty(ref _isCaptionsOnly, value);
    }

    /// <summary>Toggles the captions-only view and is always enabled.</summary>
    public ICommand ToggleCaptionsOnlyCommand { get; }
}
