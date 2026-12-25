using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CaptionStudio.App.Models;

[assembly: InternalsVisibleTo("CaptionStudio.Tests")]

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// The most common words of English and Spanish, used to decide which
/// language a recognizer really heard.
///
/// The sets hold lower-case words. Spanish words are listed with their
/// correct accents; lookups ignore accents on both sides, because the
/// recognizers drop them ("esta" and "está" must both count). A word that
/// is common in BOTH languages is in NEITHER set (a, no, me, he, son,
/// once, come, sin, red, pie, van, has, solo, real, hospital, doctor,
/// normal, favor and friends): it tells the languages apart not at all,
/// so counting it would only add noise.
///
/// This is pure logic: no timers, no threads, no UI, no files, no
/// processes.
/// </summary>
internal static class LanguageWords
{
    // The most common English words: function words (articles, pronouns,
    // prepositions, conjunctions, auxiliaries and very common verbs),
    // greetings, days, number words, common phone and medical words, and
    // the common contractions (which count as English). Shared words are
    // left out on purpose.
    internal static readonly HashSet<string> English =
    [
        // articles, pronouns, determiners
        "the", "this", "that", "these", "those", "there", "here", "it", "its",
        "my", "your", "our", "his", "her", "their", "him", "them", "us", "we",
        "you", "they", "she", "who", "which", "what",

        // prepositions, conjunctions, adverbs
        "of", "to", "in", "for", "as", "with", "about", "after", "again",
        "against", "all", "also", "and", "any", "because", "before",
        "between", "but", "by", "down", "during", "each", "even", "every",
        "few", "further", "into", "just", "more", "most", "only", "or",
        "other", "over", "own", "same", "so", "some", "such", "than",
        "through", "too", "very", "up", "out", "off", "then", "now", "when",
        "where", "why", "how", "while", "if", "until", "upon", "under",
        "at", "on",

        // auxiliaries, copulas and very common verbs
        "am", "an", "be", "is", "are", "was", "were", "been", "being",
        "have", "had", "do", "does", "did", "done", "can", "could",
        "should", "will", "would", "may", "might", "must", "not", "get",
        "got", "know", "think", "see", "want", "use", "find", "give",
        "tell", "work", "call", "calling",

        // contractions (the apostrophe is part of the word)
        "i'm", "i've", "i'll", "i'd", "you're", "you've", "you'll", "you'd",
        "he's", "she's", "it's", "that's", "there's", "what's", "don't",
        "doesn't", "isn't", "aren't", "wasn't", "weren't", "can't",
        "couldn't", "shouldn't", "wouldn't", "won't", "they're", "we're",

        // greetings and everyday speech
        "hello", "hi", "good", "morning", "afternoon", "evening", "night",
        "day", "please", "thank", "thanks", "yes", "sorry", "welcome",
        "excuse",

        // phone and medical words
        "phone", "number", "name", "appointment", "message", "office",
        "clinic", "nurse", "insurance", "health", "problem", "pain",
        "medicine", "pill", "prescription", "pharmacy",

        // days
        "monday", "tuesday", "wednesday", "thursday", "friday", "saturday",
        "sunday",

        // number words
        "one", "two", "three", "four", "five", "six", "seven", "eight",
        "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen",
        "sixteen", "seventeen", "eighteen", "nineteen", "twenty", "thirty",
        "forty", "fifty", "hundred", "thousand",
    ];

    // The most common Spanish words, with their correct accents. Lookups
    // ignore accents on both sides. Shared words are left out on purpose.
    internal static readonly HashSet<string> Spanish =
    [
        // articles, pronouns, determiners
        "el", "la", "los", "las", "un", "una", "unos", "unas", "yo", "ella",
        "ellos", "ellas", "te", "le", "nos", "les", "mi", "tu", "este",
        "esta", "esto", "estos", "estas", "ese", "esa", "eso", "esos", "esas",

        // prepositions, conjunctions, adverbs
        "de", "que", "en", "con", "por", "para", "se", "lo", "como",
        "cuando", "donde", "porque", "pero", "si", "también", "aunque",
        "contra", "durante", "hasta", "desde", "y", "o", "ahora", "nunca",
        "aquí", "después", "luego",

        // auxiliaries, copulas and very common verbs
        "es", "hay", "fue", "era", "tiene", "tengo", "puede", "puedo",
        "quiere", "quiero", "dice", "hace", "hago", "voy", "habla", "hablo",
        "llamo", "llama", "necesito", "está", "estoy", "están", "cierra",

        // common adjectives and adverbs
        "bien", "mal", "muy", "más", "menos", "todo", "todos", "toda",
        "todas", "mucho", "mucha", "muchos", "muchas", "poco", "poca",
        "grande", "pequeño", "bueno", "buena", "buenos", "lista",

        // greetings and everyday speech
        "hola", "adiós", "buenas", "tardes", "tarde", "noche", "noches",
        "días", "mañana", "año", "gracias", "perdón", "licencia", "claro",

        // phone and medical words
        "teléfono", "número", "nombre", "cita", "citas", "mensaje",
        "mensajes", "farmacia", "enfermera", "oficina", "clínica", "seguro",
        "salud", "problema", "problemas", "dolor", "medicina", "pastilla",
        "pastillas", "receta", "emergencia",

        // days
        "lunes", "martes", "miércoles", "jueves", "viernes", "sábado",
        "domingo",

        // number words
        "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho",
        "nueve", "diez", "doce", "trece", "catorce", "quince", "veinte",
        "treinta", "cuarenta", "cincuenta", "cien", "mil",
    ];

    // The sets above store the words with their correct accents; these hold
    // the same words in the form lookups use (lower case, no accents), so
    // accents and case are ignored on BOTH sides of every comparison.
    private static readonly HashSet<string> EnglishLookup = BuildLookup(English);
    private static readonly HashSet<string> SpanishLookup = BuildLookup(Spanish);
    private static readonly HashSet<string> EnglishLookupWithExtras =
        BuildLookup(English.Concat(LanguageWordLists.EnglishExtra));
    private static readonly HashSet<string> SpanishLookupWithExtras =
        BuildLookup(Spanish.Concat(LanguageWordLists.SpanishExtra));
    private static readonly HashSet<string> PortugueseLookup = BuildLookup(LanguageWordLists.Portuguese);
    private static readonly HashSet<string> FrenchLookup = BuildLookup(LanguageWordLists.French);
    private static readonly HashSet<string> GermanLookup = BuildLookup(LanguageWordLists.German);
    private static readonly HashSet<string> ItalianLookup = BuildLookup(LanguageWordLists.Italian);
    private static readonly HashSet<string> DanishLookup = BuildLookup(LanguageWordLists.Danish);

    internal static IReadOnlySet<string>? LookupFor(string language)
    {
        if (string.Equals(language, "en", StringComparison.OrdinalIgnoreCase))
        {
            return EnglishLookupWithExtras;
        }

        if (string.Equals(language, "es", StringComparison.OrdinalIgnoreCase))
        {
            return SpanishLookupWithExtras;
        }

        if (string.Equals(language, "pt", StringComparison.OrdinalIgnoreCase))
        {
            return PortugueseLookup;
        }

        if (string.Equals(language, "fr", StringComparison.OrdinalIgnoreCase))
        {
            return FrenchLookup;
        }

        if (string.Equals(language, "de", StringComparison.OrdinalIgnoreCase))
        {
            return GermanLookup;
        }

        if (string.Equals(language, "it", StringComparison.OrdinalIgnoreCase))
        {
            return ItalianLookup;
        }

        if (string.Equals(language, "da", StringComparison.OrdinalIgnoreCase))
        {
            return DanishLookup;
        }

        return null;
    }

    private static HashSet<string> BuildLookup(IEnumerable<string> words)
    {
        var lookup = new HashSet<string>(StringComparer.Ordinal);
        foreach (string word in words)
        {
            lookup.Add(ToLookupForm(word));
        }

        return lookup;
    }

    /// <summary>
    /// Scores text for one language: +1 for every word in that language's
    /// set, -1 for every word in the other language's set, 0 otherwise.
    /// Text is split on everything that is not a letter or an apostrophe,
    /// and words are compared without case and without accents, because
    /// the recognizers drop accents ("esta" and "está" both count).
    /// Contractions such as "I'm" and "don't" are in the English set, so
    /// they count as English.
    /// </summary>
    /// <param name="text">The text to score (possibly empty).</param>
    /// <param name="language">The language the text is scored for.</param>
    /// <returns>The score: own-language words minus other-language words.</returns>
    internal static int Score(string text, SpokenLanguage language)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        HashSet<string> own = language == SpokenLanguage.English ? EnglishLookup : SpanishLookup;
        HashSet<string> other = language == SpokenLanguage.English ? SpanishLookup : EnglishLookup;

        int score = 0;
        foreach (string word in SplitWords(text))
        {
            string form = ToLookupForm(word);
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

    /// <summary>
    /// Splits text into words on everything that is not a letter or an
    /// apostrophe, so contractions stay whole ("I'm", "don't").
    /// </summary>
    internal static IEnumerable<string> SplitWords(string text)
    {
        var word = new StringBuilder();
        foreach (char c in text)
        {
            if (char.IsLetter(c) || c == '\'' || c == '\u2019')
            {
                word.Append(c == '\u2019' ? '\'' : c);
            }
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    /// <summary>
    /// The comparison form of a word: lower case with the accents removed,
    /// so "ESTÁ", "esta" and "está" all become "esta".
    /// </summary>
    internal static string ToLookupForm(string word)
    {
        string normalized = word.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(word.Length);
        foreach (char c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }
}