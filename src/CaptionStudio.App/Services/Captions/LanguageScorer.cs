namespace CaptionStudio.App.Services.Captions;

internal sealed class LanguageScorer(string firstLanguage, string secondLanguage)
{
    private readonly (IReadOnlySet<string> First, IReadOnlySet<string> Second) _only =
        BuildOnlySets(firstLanguage, secondLanguage);

    /// <summary>
    /// Creates a scorer when both word lists exist and the languages differ.
    /// </summary>
    public static LanguageScorer? TryCreate(string first, string second)
    {
        if (LanguageWords.LookupFor(first) is null
            || LanguageWords.LookupFor(second) is null
            || string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new LanguageScorer(first, second);
    }

    private static (IReadOnlySet<string> First, IReadOnlySet<string> Second) BuildOnlySets(
        string firstLanguage, string secondLanguage)
    {
        IReadOnlySet<string>? first = LanguageWords.LookupFor(firstLanguage);
        IReadOnlySet<string>? second = LanguageWords.LookupFor(secondLanguage);
        if (first is null || second is null)
        {
            throw new ArgumentException("Unknown language.");
        }

        if (string.Equals(firstLanguage, secondLanguage, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Languages must be different.");
        }

        var firstOnly = new HashSet<string>(first, StringComparer.Ordinal);
        firstOnly.ExceptWith(second);
        var secondOnly = new HashSet<string>(second, StringComparer.Ordinal);
        secondOnly.ExceptWith(first);
        return (firstOnly, secondOnly);
    }

    public int Score(string? text, bool forFirst)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        IReadOnlySet<string> own = forFirst ? _only.First : _only.Second;
        IReadOnlySet<string> other = forFirst ? _only.Second : _only.First;
        int score = 0;
        foreach (string word in LanguageWords.SplitWords(text))
        {
            string form = LanguageWords.ToLookupForm(word);
            if (form.Length == 0)
            {
                continue;
            }

            if (own.Contains(form))
            {
                score++;
            }
            else if (other.Contains(form))
            {
                score--;
            }
        }

        return score;
    }
}
