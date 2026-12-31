namespace CaptionStudio.App.Models;

/// <summary>The parts of a conversation shown in the Live Session view.</summary>
public enum CaptionView
{
    /// <summary>Show original sentences and their translations.</summary>
    Both,

    /// <summary>Show only the original sentences and disable translation.</summary>
    OriginalOnly,

    /// <summary>Show only translations, keeping untranslated originals visible.</summary>
    TranslationOnly,
}
