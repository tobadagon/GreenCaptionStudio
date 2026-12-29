using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Captions;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>One startable caption session and the events its view model consumes.</summary>
public interface ICaptionSession : IAsyncDisposable
{
    /// <summary>The language-selection mode used by this session.</summary>
    LanguageMode Mode { get; set; }

    /// <summary>Whether accepted sentences and pending captions are translated.</summary>
    bool TranslationEnabled { get; set; }

    /// <summary>Raised when a complete sentence is accepted.</summary>
    event EventHandler<AcceptedSentence>? SentenceAccepted;

    /// <summary>Raised when the translation of an accepted sentence arrives.</summary>
    event EventHandler<TranslatedSegment>? SentenceTranslated;

    /// <summary>Raised when the unfinished caption changes.</summary>
    event EventHandler<PendingCaption>? PendingChanged;

    /// <summary>Raised when the translation of the unfinished caption arrives.</summary>
    event EventHandler<PendingTranslation>? PendingTranslated;

    /// <summary>Raised when the session's worker fails.</summary>
    event EventHandler<Exception>? Failed;

    /// <summary>Starts this session.</summary>
    Task StartAsync();

    /// <summary>Stops this session.</summary>
    Task StopAsync();

    /// <summary>Shows or hides both engines' caption windows without stopping the session.</summary>
    Task SetEngineHiddenAsync(bool hidden);
}
