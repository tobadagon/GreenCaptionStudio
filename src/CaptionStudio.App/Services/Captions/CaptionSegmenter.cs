using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// Turns the stream of raw <see cref="CaptionSnapshot"/>s that a caption
/// engine produces into finished pieces of text plus the unfinished rest.
///
/// Every snapshot is the whole visible text, which grows and is revised:
/// punctuation, capitals and even words in OLD text change, a full stop can
/// appear too early and vanish again, and old text scrolls off the top. The
/// segmenter therefore never tracks sentences by their exact text or by
/// character position. It keeps the comparison forms of the last completed
/// words plus the pending text, aligns a new snapshot against that pair by
/// score (a word-for-word alignment that may start partway through and end
/// anywhere), completes the pending text up to a boundary that stayed stable
/// long enough (or all of it once it went idle), and delivers each completed
/// word exactly once, never again even when the engine revises it later.
/// Pending text that grows beyond the configured word limit is cut into parts
/// instead, preferring sentence and clause boundaries and holding back the
/// newest words that the engine may still revise.
///
/// This is pure logic: no timers, no threads, no UI, no files, no processes.
/// The caller decides when to call <see cref="Process"/> (when a snapshot
/// arrives) and <see cref="Tick"/> (regularly, because snapshots only arrive
/// when the text changes), and passes the current time; nothing here waits.
/// </summary>
public sealed class CaptionSegmenter
{
    // Abbreviations whose trailing period does not end a sentence.
    private static readonly string[] Abbreviations =
    [
        "mr", "mrs", "ms", "dr", "dra", "sr", "sra", "srta", "ud", "uds",
    ];

    // Closing quotes and brackets that may follow a boundary punctuation mark.
    private const string ClosingCharacters = "\"'»“”)]}>’\"";

    // At most this many comparison forms of the pending text take part in the
    // alignment with a new snapshot, so a huge pending text stays cheap.
    private const int MaxPendingAlignForms = 200;

    // A recent sentence end gives the normal boundary rule a little extra
    // time to finish before the length rule cuts around it.
    private const int SentenceEndWaitMarginWords = 10;

    private readonly string _workerId;
    private readonly TimeSpan _stableTime;
    private readonly TimeSpan _idleTime;
    private readonly int _minWordsAfter;
    private readonly int _alignmentWords;
    private readonly int _maxPendingWords;
    private readonly int _cutHoldBackWords;
    private readonly int _minCutWords;

    // The comparison forms of the last completed words, used to align a new
    // snapshot against and to find where the new text begins.
    private readonly List<string> _completedTail = [];

    // The unfinished text: its raw words, whether a line break precedes each
    // word, and when this exact text first became pending.
    private List<Token> _pending = [];
    private string _pendingText = string.Empty;
    private DateTime? _pendingSinceUtc;

    // When each pending boundary was first seen. A boundary is identified by
    // the number of pending words up to and including the word it follows and
    // the comparison form of that word, so revisions that keep that shape do
    // not reset it, while a boundary that appears, changes shape or
    // disappears does.
    private readonly Dictionary<(int WordsBefore, string Form), DateTime> _boundarySeen = [];

    /// <summary>Initializes the segmenter for one caption worker.</summary>
    /// <param name="workerId">The caption worker the segments will belong to.</param>
    /// <param name="options">Timing and size tuning; null uses the defaults.</param>
    public CaptionSegmenter(string workerId, SegmenterOptions? options = null)
    {
        _workerId = workerId ?? string.Empty;
        SegmenterOptions options2 = options ?? new SegmenterOptions();
        _stableTime = options2.StableTime < TimeSpan.Zero ? TimeSpan.Zero : options2.StableTime;
        _idleTime = options2.IdleTime < TimeSpan.Zero ? TimeSpan.Zero : options2.IdleTime;
        _minWordsAfter = options2.MinWordsAfter < 0 ? 0 : options2.MinWordsAfter;
        _alignmentWords = options2.AlignmentWords < 0 ? 0 : options2.AlignmentWords;
        _maxPendingWords = options2.MaxPendingWords;
        _cutHoldBackWords = Math.Max(0, options2.CutHoldBackWords);
        _minCutWords = Math.Max(1, options2.MinCutWords);
    }

    /// <summary>
    /// Feeds one raw snapshot in. The snapshot's time is "now": boundary
    /// stability and idleness are measured against it. Returns the segments
    /// that just became finished (possibly none) and the pending text that
    /// remains unfinished (possibly empty).
    /// </summary>
    /// <param name="snapshot">The engine's full visible text right now.</param>
    /// <returns>What this step completed and what is still pending.</returns>
    public SegmenterUpdate Process(CaptionSnapshot snapshot)
    {
        string text = snapshot?.Text ?? string.Empty;
        DateTime now = snapshot?.ObservedAtUtc ?? default;
        List<Token> tokens = Tokenize(text);

        // Empty text: nothing can complete, but if text was still pending
        // when the screen was cleared, deliver it now so nothing is lost.
        // The completed tail goes too: the screen really was cleared, so a
        // later snapshot must not align against words that are no longer
        // there (and must not have its own words swallowed by them).
        if (tokens.Count == 0)
        {
            var cleared = new List<CaptionSegment>();
            if (_pending.Count > 0)
            {
                cleared.Add(new CaptionSegment(_workerId, _pendingText, now));
                _pending = [];
                _pendingText = string.Empty;
                _pendingSinceUtc = null;
            }

            _completedTail.Clear();
            _boundarySeen.Clear();
            return new SegmenterUpdate(cleared, string.Empty);
        }

        // Comparison forms of the snapshot's words, and the raw token index
        // each form came from (the pending text needs the raw tokens).
        var forms = new List<string>(tokens.Count);
        var formToToken = new List<int>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            string form = ToComparisonForm(tokens[i].Word);
            if (form.Length > 0)
            {
                forms.Add(form);
                formToToken.Add(i);
            }
        }

        // Align the completed tail plus the pending text against the new
        // snapshot and find where the new text begins.
        Alignment alignment = AlignSnapshot(forms);
        List<CaptionSegment> completed = [];
        int startToken;
        if (alignment.Matched)
        {
            startToken = alignment.BoundaryForm > 0
                ? formToToken[alignment.BoundaryForm - 1] + 1
                : 0;

            // The completed part is what the snapshot shows before the new
            // text begins; keep its last AlignmentWords forms as the new tail.
            if (alignment.BoundaryForm > 0)
            {
                _completedTail.Clear();
                int from = Math.Max(0, alignment.BoundaryForm - _alignmentWords);
                for (int f = from; f < alignment.BoundaryForm; f++)
                {
                    _completedTail.Add(forms[f]);
                }
            }
        }
        else
        {
            startToken = 0;
            if (_pending.Count > 0)
            {
                // The old pending text can no longer be found in the new
                // snapshot: deliver it once, at this snapshot's time, so it
                // is never lost. The tail goes with it: the screen was
                // cleared or scrolled away, nothing aligns any more.
                completed.Add(new CaptionSegment(_workerId, _pendingText, now));
                _pending = [];
                _pendingText = string.Empty;
                _pendingSinceUtc = null;
            }

            // Nothing aligns any more, whether or not text was pending: the
            // tail and the boundary keys describe a screen state that is
            // gone. Clear them always, so a later snapshot is not aligned
            // against words that are no longer there.
            _boundarySeen.Clear();
            _completedTail.Clear();
        }

        List<Token> pendingWords = tokens.GetRange(startToken, tokens.Count - startToken);
        string newText = Collapse(pendingWords);
        _pending = pendingWords;
        if (newText != _pendingText)
        {
            _pendingText = newText;
            _pendingSinceUtc = now;
        }

        RefreshBoundaries(now);
        SegmenterUpdate step = CompleteStep(now);
        if (completed.Count > 0)
        {
            List<CaptionSegment> all = [.. completed, .. step.Completed];
            return new SegmenterUpdate(all, step.PendingText);
        }

        return step;
    }

    /// <summary>
    /// Re-evaluates the pending text without a new snapshot. Snapshots only
    /// arrive when the text changes, so a boundary maturing or the pending
    /// text going idle would otherwise wait for the next change. Pass the
    /// current time; nothing here waits.
    /// </summary>
    /// <param name="nowUtc">The current time (UTC).</param>
    /// <returns>What this tick completed and what is still pending.</returns>
    public SegmenterUpdate Tick(DateTime nowUtc)
    {
        if (_pending.Count == 0)
        {
            return new SegmenterUpdate([], _pendingText);
        }

        return CompleteStep(nowUtc);
    }

    /// <summary>
    /// Clears all state: completed tail, pending text, boundary stability.
    /// The segmenter starts over as if freshly created.
    /// </summary>
    public void Reset()
    {
        _completedTail.Clear();
        _pending = [];
        _pendingText = string.Empty;
        _pendingSinceUtc = null;
        _boundarySeen.Clear();
    }

    /// <summary>
    /// Marks the text already on screen when a session starts as already
    /// delivered: first does what <see cref="Reset"/> does, then stores the
    /// comparison forms of the snapshot's words — at most the last
    /// <see cref="_alignmentWords"/> of them — as the completed tail. Nothing
    /// is pending and nothing is returned; later snapshots align against the
    /// tail, so only the words that come after it are delivered. A null
    /// snapshot, empty text or text without letters and digits behaves the
    /// same as <see cref="Reset"/>.
    /// </summary>
    /// <param name="snapshot">The engine's full visible text at the start.</param>
    public void StartAfter(CaptionSnapshot snapshot)
    {
        Reset();

        string text = snapshot?.Text ?? string.Empty;
        List<Token> tokens = Tokenize(text);
        if (tokens.Count == 0)
        {
            return;
        }

        // The comparison forms of the snapshot's words. Text without letters
        // and digits yields no form at all: the same as a reset.
        var forms = new List<string>(tokens.Count);
        foreach (Token token in tokens)
        {
            string form = ToComparisonForm(token.Word);
            if (form.Length > 0)
            {
                forms.Add(form);
            }
        }

        if (forms.Count == 0)
        {
            return;
        }

        // The last forms become the completed tail, exactly like the tail
        // Process keeps after a completion: the text counts as already
        // delivered, so a later snapshot aligns against it and only the
        // words after it are new.
        int from = Math.Max(0, forms.Count - _alignmentWords);
        for (int f = from; f < forms.Count; f++)
        {
            _completedTail.Add(forms[f]);
        }
    }

    /// <summary>
    /// Aligns the completed tail plus the pending text against a new snapshot
    /// and finds where the new text begins. Returns whether a match was found
    /// and the boundary form index (the number of snapshot words before the
    /// new text; 0 when the whole snapshot is new).
    /// </summary>
    private Alignment AlignSnapshot(List<string> snapshotForms)
    {
        // Build A: comparison forms of the completed tail plus the pending text.
        int t = _completedTail.Count;
        var aForms = new List<string>(t + Math.Min(_pending.Count, MaxPendingAlignForms));
        aForms.AddRange(_completedTail);
        for (int i = 0; i < _pending.Count && i < MaxPendingAlignForms; i++)
        {
            string form = ToComparisonForm(_pending[i].Word);
            if (form.Length > 0)
            {
                aForms.Add(form);
            }
        }

        // A empty: nothing to align against. The snapshot may still hold text
        // (punctuation alone produces no comparison forms). Report "matched,
        // boundary 0" so the punctuation-only snapshot is not delivered as
        // text: the whole empty snapshot is the new text.
        if (aForms.Count == 0)
        {
            return new Alignment(true, 0);
        }

        // B: the snapshot's comparison forms.
        List<string> bForms = snapshotForms;

        // B empty: there is nothing to align against; nothing matches.
        if (bForms.Count == 0)
        {
            return new Alignment(false, 0);
        }

        // DP over A (rows i) against B (columns j), maximising a score: an
        // equal word pair scores +2, a replaced pair, a word only in A and a
        // word only in B each score -1. Starting is free at any (0, j) (older
        // text above) and at any (i, 0) (the first i words of A scrolled off
        // the top). The alignment must end at i = A.Count, at any j (the rest
        // of B is new text).
        //
        // Every cell carries (Score, Boundary, Matches, FirstA). Boundary is
        // the column j where the path first reaches row t, the first pending
        // word: a path that arrives at row t from row t-1 (diagonal or down)
        // gets Boundary = j; a path that arrives from the left inside row t
        // keeps the left cell's Boundary; the start cell (t, 0) has Boundary
        // 0. A cell in a row above t has Boundary 0 (not known yet). In rows
        // below t the Boundary is copied from the cell the path came from.
        // When t == 0, row 0 IS row t and every start cell has Boundary 0, so
        // the boundary is always 0. FirstA is the row where the path started.
        //
        // Only two rows are kept: the previous row (i-1) and the current row
        // (i), so the table never grows with the length of A.
        int rows = aForms.Count + 1;
        int cols = bForms.Count + 1;
        DPCell[] prev = new DPCell[cols];
        DPCell[] cur = new DPCell[cols];

        // Row 0: a free start at any (0, j). When t > 0, row 0 is above row t
        // and the boundary is not known yet (0); when t == 0, row 0 IS row t
        // and nothing was completed, so the boundary is 0 too. FirstA is 0:
        // the path started at row 0.
        for (int j = 0; j < cols; j++)
        {
            prev[j] = new DPCell(0, 0, 0, 0);
        }

        for (int i = 1; i < rows; i++)
        {
            // Column 0: a free start at (i, 0), the first i words of A
            // scrolled off the top. A start at or below row t has Boundary 0;
            // a start above row t has not reached row t yet, so it is 0 too.
            // FirstA is i.
            cur[0] = new DPCell(0, 0, 0, i);

            for (int j = 1; j < cols; j++)
            {
                string aWord = aForms[i - 1];
                string bWord = bForms[j - 1];
                bool equal = string.Equals(aWord, bWord, StringComparison.OrdinalIgnoreCase);

                // The Boundary of each candidate, from the row it lands in
                // and where its path came from:
                //  - a row above t: 0, the boundary is not known yet;
                //  - row t: diagonal and down arrive from row t-1, so the
                //    boundary is this column j; right arrives from the left
                //    inside row t, so it keeps the left cell's boundary;
                //  - a row below t: copy the boundary of the cell the path
                //    came from.
                int diagonalBoundary;
                int downBoundary;
                int rightBoundary;
                if (i < t)
                {
                    diagonalBoundary = 0;
                    downBoundary = 0;
                    rightBoundary = 0;
                }
                else if (i == t)
                {
                    diagonalBoundary = j;
                    downBoundary = j;
                    rightBoundary = cur[j - 1].Boundary;
                }
                else
                {
                    diagonalBoundary = prev[j - 1].Boundary;
                    downBoundary = prev[j].Boundary;
                    rightBoundary = cur[j - 1].Boundary;
                }

                // The three candidate cells, each built complete:
                //  - diagonal consumes one A word and one B word (a match,
                //    +2, or a replacement, -1);
                //  - down skips one A word (it is not in the snapshot), -1;
                //  - right skips one B word (new text), -1.
                DPCell diagonal = new(
                    prev[j - 1].Score + (equal ? 2 : -1),
                    diagonalBoundary,
                    prev[j - 1].Matches + (equal ? 1 : 0),
                    prev[j - 1].FirstA);
                DPCell down = new(prev[j].Score - 1, downBoundary, prev[j].Matches, prev[j].FirstA);
                DPCell right = new(cur[j - 1].Score - 1, rightBoundary, cur[j - 1].Matches, cur[j - 1].FirstA);

                // Keep the best candidate: highest Score, then smallest
                // Boundary, then largest FirstA.
                cur[j] = BestOf(diagonal, BestOf(down, right));
            }

            (prev, cur) = (cur, prev);
        }

        // prev now holds the last row (i = A.Count). Pick the best cell there,
        // at any j, by the same rule.
        DPCell final = prev[0];
        for (int j = 1; j < cols; j++)
        {
            final = BestOf(final, prev[j]);
        }

        // Accept only if the match is strong enough: a positive score, at
        // least half of the words actually compared matched — the smaller of
        // the A words the path walked and the B words it consumed, so a
        // snapshot shorter than the old text still accepts a clear match —
        // and at least two matches unless the path started at row 0.
        if (!(final.Score > 0 && final.Matches * 2 >= Math.Min(aForms.Count - final.FirstA, bForms.Count) && (final.FirstA == 0 || final.Matches >= 2)))
        {
            return new Alignment(false, 0);
        }

        // The boundary form index is where the new text begins in B.
        return new Alignment(true, final.Boundary);
    }

    /// <summary>
    /// Picks the better of two cells: the higher Score wins; on a tie the
    /// smaller Boundary wins; on a further tie the larger FirstA wins.
    /// </summary>
    private static DPCell BestOf(DPCell a, DPCell b)
    {
        if (a.Score != b.Score)
        {
            return a.Score > b.Score ? a : b;
        }

        if (a.Boundary != b.Boundary)
        {
            return a.Boundary < b.Boundary ? a : b;
        }

        return a.FirstA >= b.FirstA ? a : b;
    }

    /// <summary>
    /// Completes the pending text if a boundary matured, a length cut is due,
    /// or the text went idle. Returns the completed segments (possibly none)
    /// and the remaining pending text.
    /// </summary>
    private SegmenterUpdate CompleteStep(DateTime now)
    {
        if (_pending.Count == 0)
        {
            return new SegmenterUpdate([], _pendingText);
        }

        // Check for a matured boundary first.
        int? maturedBoundary = FindMaturedBoundary(now);
        if (maturedBoundary.HasValue)
        {
            return CompleteWords(maturedBoundary.Value, now);
        }

        // No matured boundary: cut an overlong pending text before applying
        // the idle rule. CompleteStep performs at most one completion.
        int? lengthCut = FindLengthCut();
        if (lengthCut.HasValue)
        {
            return CompleteWords(lengthCut.Value, now);
        }

        // No matured boundary or length cut: check the idle rule.
        if (_pendingSinceUtc.HasValue && now - _pendingSinceUtc.Value >= _idleTime)
        {
            return CompleteWords(_pending.Count, now);
        }

        return new SegmenterUpdate([], _pendingText);
    }

    /// <summary>
    /// Finds a cut for pending text that has grown beyond MaxPendingWords.
    /// Returns the number of words to complete, or null when no cut is due.
    /// </summary>
    private int? FindLengthCut()
    {
        int count = _pending.Count;
        if (_maxPendingWords <= 0 || count <= _maxPendingWords)
        {
            return null;
        }

        int limit = Math.Min(count - _cutHoldBackWords, _maxPendingWords + SentenceEndWaitMarginWords);
        if (limit < 1)
        {
            return null;
        }

        // If the newest words contain a sentence end and the text is only a
        // little over the limit, let the ordinary boundary rule finish it.
        // Once the text is farther over the limit, a held-back sentence end
        // must not prevent the length cut indefinitely.
        if (count - _maxPendingWords <= SentenceEndWaitMarginWords)
        {
            int firstHeldBack = Math.Max(0, count - _cutHoldBackWords);
            for (int i = firstHeldBack; i < count; i++)
            {
                if (EndsSentence(_pending[i].Word))
                {
                    return null;
                }
            }
        }

        // Prefer the rightmost sentence or line-break boundary in the
        // permitted range. MinCutWords applies to punctuation cuts; the
        // fallback can be shorter when the hold-back leaves fewer words.
        for (int p = limit; p >= _minCutWords; p--)
        {
            int i = p - 1;
            if (EndsSentence(_pending[i].Word)
                || (i + 1 < _pending.Count && _pending[i + 1].LineBreakBefore))
            {
                return p;
            }
        }

        // Then prefer the rightmost clause punctuation, ignoring closing
        // quotes and brackets that follow the punctuation.
        for (int p = limit; p >= _minCutWords; p--)
        {
            if (EndsClausePunctuation(_pending[p - 1].Word))
            {
                return p;
            }
        }

        return limit;
    }

    /// <summary>
    /// Checks whether a word ends in a comma, semicolon or colon, including
    /// the punctuation characters used by Spanish and Chinese text.
    /// </summary>
    private static bool EndsClausePunctuation(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return false;
        }

        int end = word.Length;
        while (end > 0 && ClosingCharacters.Contains(word[end - 1]))
        {
            end--;
        }

        if (end == 0)
        {
            return false;
        }

        return word[end - 1] is ',' or ';' or ':' or '،' or '、' or '，' or '；' or '：';
    }

    /// <summary>
    /// Finds the last boundary that has been stable long enough to mature.
    /// Returns the number of pending words up to and including the word the
    /// boundary follows, or null if none matured.
    /// </summary>
    private int? FindMaturedBoundary(DateTime now)
    {
        if (_pending.Count == 0)
        {
            return null;
        }

        int? lastMatured = null;
        foreach ((var key, DateTime firstSeen) in _boundarySeen)
        {
            int wordsBefore = key.WordsBefore;

            // The boundary must have enough words after it. WordsBefore counts
            // the pending words up to and including the word the boundary
            // follows, so the words after it are everything from there on.
            int wordsAfter = _pending.Count - wordsBefore;
            if (wordsAfter < _minWordsAfter)
            {
                continue;
            }

            // The boundary must have been stable long enough.
            if (now - firstSeen < _stableTime)
            {
                continue;
            }

            // Track the last (rightmost) matured boundary.
            if (!lastMatured.HasValue || wordsBefore > lastMatured.Value)
            {
                lastMatured = wordsBefore;
            }
        }

        return lastMatured;
    }

    /// <summary>
    /// Completes the pending text up to and including the given number of
    /// words and returns the completed segment plus the remaining pending text.
    /// </summary>
    private SegmenterUpdate CompleteWords(int count, DateTime now)
    {
        if (count <= 0 || count > _pending.Count)
        {
            return new SegmenterUpdate([], _pendingText);
        }

        // The completed text is the first "count" words of the pending text.
        var completedTokens = _pending.GetRange(0, count);
        string completedText = Collapse(completedTokens);
        var segment = new CaptionSegment(_workerId, completedText, now);

        // The remaining text is what's left after the completed words.
        var remainingTokens = _pending.GetRange(count, _pending.Count - count);
        string remainingText = Collapse(remainingTokens);

        // Shift the boundary keys down by the number of completed words. A key
        // becomes the number of remaining words up to and including the word
        // the boundary follows; only keys still greater than 0 mark a boundary
        // inside the remaining text, so drop the rest.
        var shiftedBoundaries = new Dictionary<(int WordsBefore, string Form), DateTime>();
        foreach ((var key, DateTime firstSeen) in _boundarySeen)
        {
            int newWordsBefore = key.WordsBefore - count;
            if (newWordsBefore > 0)
            {
                shiftedBoundaries[(newWordsBefore, key.Form)] = firstSeen;
            }
        }

        _boundarySeen.Clear();
        foreach ((var key, DateTime firstSeen) in shiftedBoundaries)
        {
            _boundarySeen[key] = firstSeen;
        }

        // The completed words join the tail: append their comparison forms,
        // then trim the tail from the front so at most AlignmentWords forms
        // are kept for aligning later snapshots. The tail is never cleared
        // here, so words completed earlier still help align a revision.
        for (int i = 0; i < count; i++)
        {
            string form = ToComparisonForm(_pending[i].Word);
            if (form.Length > 0)
            {
                _completedTail.Add(form);
            }
        }

        int excess = _completedTail.Count - _alignmentWords;
        if (excess > 0)
        {
            _completedTail.RemoveRange(0, excess);
        }

        _pending = remainingTokens;
        _pendingText = remainingText;

        // The remaining text did not change: keep its idle time. Only a
        // brand-new pending text starts a new idle window.
        if (remainingText.Length == 0)
        {
            _pendingSinceUtc = null;
        }

        return new SegmenterUpdate([segment], remainingText);
    }

    /// <summary>
    /// Refreshes the boundary tracking: records when each boundary was first
    /// seen and removes boundaries that are no longer present.
    /// </summary>
    private void RefreshBoundaries(DateTime now)
    {
        if (_pending.Count == 0)
        {
            _boundarySeen.Clear();
            return;
        }

        var currentBoundaries = new HashSet<(int WordsBefore, string Form)>();
        for (int i = 0; i < _pending.Count; i++)
        {
            // Word i carries a boundary only if it ends a sentence or the next
            // word starts a new line. The last word without punctuation is not
            // a boundary: there is no break after it yet.
            bool isBoundary = EndsSentence(_pending[i].Word)
                || (i + 1 < _pending.Count && _pending[i + 1].LineBreakBefore);
            if (!isBoundary)
            {
                continue;
            }

            string form = ToComparisonForm(_pending[i].Word);
            if (form.Length == 0)
            {
                continue;
            }

            // WordsBefore counts the pending words up to and including the
            // word the boundary follows.
            var key = (i + 1, form);
            currentBoundaries.Add(key);

            // Record the first time this boundary was seen.
            if (!_boundarySeen.ContainsKey(key))
            {
                _boundarySeen[key] = now;
            }
        }

        // Remove boundaries that are no longer present.
        var toRemove = new List<(int WordsBefore, string Form)>();
        foreach (var key in _boundarySeen.Keys)
        {
            if (!currentBoundaries.Contains(key))
            {
                toRemove.Add(key);
            }
        }

        foreach (var key in toRemove)
        {
            _boundarySeen.Remove(key);
        }
    }

    /// <summary>
    /// Checks whether a word ends a sentence (has sentence-ending punctuation
    /// and is not a known abbreviation).
    /// </summary>
    private static bool EndsSentence(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return false;
        }

        // Strip trailing closing quotes and brackets.
        int end = word.Length;
        while (end > 0 && ClosingCharacters.Contains(word[end - 1]))
        {
            end--;
        }

        if (end == 0)
        {
            return false;
        }

        char last = word[end - 1];

        // The ellipsis also ends a sentence.
        if (last == '…')
        {
            return true;
        }

        if (last != '.' && last != '?' && last != '!')
        {
            return false;
        }

        // The abbreviation rule applies only to a word ending in a full stop,
        // and only when its comparison form EQUALS a known abbreviation: "Dra."
        // is not a boundary, but "salud." is, although it ends in "ud".
        string form = ToComparisonForm(word[..end]);
        foreach (string abbreviation in Abbreviations)
        {
            if (string.Equals(form, abbreviation, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Splits text into tokens, marking the first word of each line after the
    /// first with LineBreakBefore=true.
    /// </summary>
    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }

        // Split on \r\n first, then on \n.
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string[] words = lines[lineIndex].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int wordIndex = 0; wordIndex < words.Length; wordIndex++)
            {
                bool lineBreakBefore = lineIndex > 0 && wordIndex == 0;
                tokens.Add(new Token(words[wordIndex], lineBreakBefore));
            }
        }

        return tokens;
    }

    /// <summary>
    /// Collapses a list of tokens into a single string with single spaces.
    /// </summary>
    private static string Collapse(List<Token> tokens)
    {
        if (tokens.Count == 0)
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(tokens[i].Word);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Converts a word to its comparison form: lowercase, keeping only
    /// letters and digits (removing punctuation).
    /// </summary>
    private static string ToComparisonForm(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(word.Length);
        foreach (char c in word)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    /// <summary>A token: a raw word and whether a line break precedes it.</summary>
    private readonly record struct Token(string Word, bool LineBreakBefore);

    /// <summary>The result of aligning a snapshot against the old state.</summary>
    private readonly record struct Alignment(bool Matched, int BoundaryForm);

    /// <summary>A cell in the dynamic programming table for alignment.</summary>
    private readonly record struct DPCell(int Score, int Boundary, int Matches, int FirstA);
}