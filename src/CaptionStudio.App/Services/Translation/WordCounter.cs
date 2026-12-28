using System.Text;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Counts whitespace-delimited words, including runs of Han and kana written
/// without spaces. Rune iteration makes supplementary-plane ideographs one
/// character, while the whole-piece fallback preserves other languages.
/// </summary>
internal static class WordCounter
{
    internal static int Count(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int count = 0;
        foreach (string piece in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            count += CountPiece(piece);
        }

        return count;
    }

    private static int CountPiece(string piece)
    {
        int count = 0;
        int scriptLength = 0;
        bool hasScript = false;
        bool inOtherRun = false;
        bool otherHasLetterOrDigit = false;

        foreach (Rune rune in piece.EnumerateRunes())
        {
            if (IsNoSpaceScript(rune))
            {
                if (inOtherRun)
                {
                    if (otherHasLetterOrDigit)
                    {
                        count++;
                    }

                    inOtherRun = false;
                    otherHasLetterOrDigit = false;
                }

                hasScript = true;
                scriptLength++;
                continue;
            }

            if (scriptLength > 0)
            {
                count += (scriptLength + 1) / 2;
                scriptLength = 0;
            }

            if (Rune.IsPunctuation(rune) || Rune.IsSymbol(rune))
            {
                // A punctuation-only run contributes zero. A preceding
                // no-space run was already ended above; punctuation within
                // an other run does not split that run.
                continue;
            }

            inOtherRun = true;
            if (Rune.IsLetterOrDigit(rune))
            {
                otherHasLetterOrDigit = true;
            }
        }

        if (scriptLength > 0)
        {
            count += (scriptLength + 1) / 2;
        }

        if (inOtherRun && otherHasLetterOrDigit)
        {
            count++;
        }

        // Without a no-space script, retain the original whitespace-based
        // result, including for a piece containing only punctuation.
        return hasScript ? count : 1;
    }

    private static bool IsNoSpaceScript(Rune rune)
    {
        int value = rune.Value;
        if (value == 0x3005 || value == 0x3007 || value == 0x30FC || IsHan(value))
        {
            return true;
        }

        // The Kana blocks also contain punctuation and symbols. Those are
        // ordinary other characters, not no-space script characters.
        return IsKana(value) && !Rune.IsPunctuation(rune) && !Rune.IsSymbol(rune);
    }

    private static bool IsHan(int value) =>
        value is >= 0x3400 and <= 0x4DBF // Extension A
            or >= 0x4E00 and <= 0x9FFF // Unified ideographs
            or >= 0xF900 and <= 0xFAFF // Compatibility ideographs
            or >= 0x20000 and <= 0x2A6DF // Extension B
            or >= 0x2A700 and <= 0x2B73F // Extension C
            or >= 0x2B740 and <= 0x2B81F // Extension D
            or >= 0x2B820 and <= 0x2CEAF // Extension E
            or >= 0x2CEB0 and <= 0x2EBEF // Extension F
            or >= 0x2EBF0 and <= 0x2EE5F // Extension I
            or >= 0x2F800 and <= 0x2FA1F // Compatibility supplement
            or >= 0x30000 and <= 0x3134F // Extension G
            or >= 0x31350 and <= 0x323AF // Extension H
            or >= 0x323B0 and <= 0x3347F; // Extension J

    private static bool IsKana(int value) =>
        value is >= 0x3040 and <= 0x309F // Hiragana
            or >= 0x30A0 and <= 0x30FF // Katakana
            or >= 0x31F0 and <= 0x31FF // Katakana phonetic extensions
            or >= 0xFF66 and <= 0xFF9F // Half-width Katakana
            or >= 0x1AFF0 and <= 0x1AFFF // Kana Extended-B
            or >= 0x1B000 and <= 0x1B16F; // Kana supplement and extensions
}
