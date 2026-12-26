using System.Drawing;

namespace Assistant.Core;

// Keep one entry per visible row. A failed read must never shift click indices.
public static class PopupReader
{
    // Captured videos can include a hand pointer on the empty end of the
    // row. Only clip a detached shape extending to the very bottom, never
    // a suffix on the text baseline.
    private static Rectangle TextArea(Frame frame, Rectangle row)
    {
        int gap = 0;
        bool started = false;
        for (int x = row.Left; x < row.Right; x++)
        {
            if (!frame.HasInk(new(x, row.Y, 1, row.Height), 1))
            {
                if (started) gap++;
                continue;
            }
            if (gap > row.Height)
            {
                var tail = frame.InkBounds(Rectangle.FromLTRB(x, row.Top, row.Right, row.Bottom));
                var label = frame.InkBounds(Rectangle.FromLTRB(row.Left, row.Top, x - gap / 2, row.Bottom));
                // Rounding the popup scale can leave one or two blank scan
                // lines below the hand. A real suffix stays on the baseline.
                if (!label.IsEmpty && tail.Width < row.Height && row.Bottom - tail.Bottom <= 2 &&
                    tail.Bottom - label.Bottom >= row.Height / 6 && tail.Height > label.Height)
                    return Rectangle.FromLTRB(row.Left, row.Top, x - gap / 2, row.Bottom);
            }
            started = true;
            gap = 0;
        }
        return row;
    }

    // Three separate, vertically aligned small dots at the row end can
    // collapse into one token or disappear from the model output.
    private static bool EndsInDots(Frame frame, Rectangle ink, double glyph)
    {
        int runs = 0, top = ink.Bottom, bottom = ink.Top;
        bool previous = false;
        for (int x = ink.Right - 1; x >= Math.Max(ink.Left, ink.Right - glyph); x--)
        {
            var column = frame.InkBounds(new(x, ink.Top, 1, ink.Height));
            if (column.IsEmpty)
            {
                if (runs == 3) return true;
                previous = false;
                continue;
            }
            top = Math.Min(top, column.Top);
            bottom = Math.Max(bottom, column.Bottom);
            if (bottom - top > glyph * .30) return false;
            if (!previous) runs++;
            previous = true;
        }
        return runs == 3;
    }

    // The small dots may decode as a single middle dot, or no text.
    // Reconstruct punctuation only, never guess missing characters.
    private static string NormalizeClip(string text, string target, Rectangle ink, double glyph, bool clipped)
    {
        if (!clipped) return text;
        string stem = text.TrimEnd('…', '.', '·', '。');
        if (stem == target + "__智能" && target.All(c => c is >= '\u3400' and <= '\u9fff') &&
            Math.Abs(ink.Width / glyph - target.Length - 3.4) < .27)
            stem = target + "_智能";
        return stem + "…";
    }

    public static async Task<Candidate[]> Read(
        Frame frame, Popup popup, string target, Func<Rectangle, Reading> recognize,
        Func<Rectangle, Point, Task<string?>> fallback, CancellationToken token,
        Func<Rectangle, Point, string?>? browserName = null, PromptGlyphs? prompt = null,
        Func<Rectangle, int, Reading>? reread = null, BoundGlyphs? binding = null, bool allowSingleOption = false)
    {
        var rows = new List<Candidate>();
        var reviews = new List<(int Index, Rectangle Area, Reading Initial)>();
        var crops = new Dictionary<(Rectangle, int), Reading>();
        Reading ReadAgain(Rectangle area, int pad)
        {
            token.ThrowIfCancellationRequested();
            if (!crops.TryGetValue((area, pad), out var vote))
                crops[(area, pad)] = vote = reread!(area, pad);
            return vote;
        }
        var rechecks = new List<(int Index, string Original, Rectangle Area, bool SingleUnreadable)>();
        var bounds = new Rectangle[popup.Rows.Length];
        var plausible = new List<(int Index, string Reading)>();
        bool han = target.All(c => c is >= '\u3400' and <= '\u9fff');
        double glyph = popup.Bounds.Width * (14.0 / 240);
        foreach (var row in popup.Rows)
        {
            token.ThrowIfCancellationRequested();
            var area = TextArea(frame, row);
            var ink = frame.InkBounds(area);
            bounds[rows.Count] = ink;
            if (ink.Height < 5 || ink.Width < 4)
            {
                rows.Add(new("", new Point(row.Left + row.Width / 4, row.Top + row.Height / 2), true));
                continue;
            }

            var point = new Point(ink.Left + ink.Width / 2, ink.Top + ink.Height / 2);
            // Full-width Han characters make an extra suffix visible even if
            // some words in that longer row cannot be transcribed.
            bool longer = han && ink.Width > glyph * (target.Length + .65);
            var reading = recognize(area);
            bool clipped = row.Right - ink.Right <= glyph * 1.6 && EndsInDots(frame, ink, glyph);
            string Normalize(string value) => NormalizeClip(MarkerResolver.Clean(value), target, ink, glyph, clipped);
            string model = Normalize(reading.Text);
            string text = model;
            // An accessible full title can disambiguate identical prefixes
            // and must veto a different name even when the visible part fits.
            // Also check an apparent exact match: OCR may have dropped
            // the costume qualifier, punctuation or a trailing digit.
            string? full = browserName?.Invoke(row, point);
            string? visualReading = null;
            if (!string.IsNullOrWhiteSpace(full))
            {
                full = MarkerResolver.Clean(full);
                if (!clipped || !text.EndsWith('…') || full != text[..^1]) text = full;
            }
            else
            {
                if (!clipped && reading.Confidence >= RecognitionPolicy.Current.Minimum && target.AsSpan().IndexOfAny(References.Separators) >= 0 &&
                    CharacterReview.OneDifference(target, model))
                {
                    text = frame.ReviewDash(ink, glyph, model);
                    if (text != model) visualReading = model;
                }
                // A separator-only mismatch uses the same confidence floor
                // as the unique low-confidence path. Keep the literal reading
                // so a later exact result or another variant can still win.
                bool separator = !clipped && (visualReading != null || References.SeparatorVariant(target, text));
                double minimum = separator ? RecognitionPolicy.Current.Minimum : target.Length <= 3 && text == target ? .90 : .82;
                if (reading.Confidence < minimum || string.IsNullOrWhiteSpace(text) ||
                    (References.Rank(target, text) == 0 && !longer && !clipped))
                {
                    string? alternate = await fallback(row, point);
                    if (!string.IsNullOrWhiteSpace(alternate)) text = Normalize(alternate);
                    else if (reading.Confidence < minimum) text = "";
                }
                if (References.VisiblePrefix(text) is { } prefix &&
                    (!clipped || Math.Abs(ink.Width / glyph - References.DisplayUnits(prefix) / 2.0 - 1) > 1.2))
                    text = "";
                // An alternative OCR engine alone cannot resolve a
                // confident single-character disagreement.
                if (text == target && han && reading.Confidence >= .90 && PromptGlyphs.OneSubstitution(target, model))
                    text = model;
                if (text == target && han && PromptGlyphs.MissingIndex(target, model) >= 0 &&
                    ink.Width / glyph < target.Length - .65)
                    text = model;
                if (text == target && !han && ink.Width / glyph > References.DisplayUnits(target) / 2.0 + 1.2)
                    text = "";
            }
            if (visualReading == null && prompt != null && !longer && !clipped && References.VisiblePrefix(text) == null)
                (text, visualReading) = prompt.Verify(frame, ink, target, text, model,
                    !string.IsNullOrWhiteSpace(full), reading.Confidence < .82);
            bool verifiedBinding = false;
            if (binding != null && !longer && !clipped && string.IsNullOrWhiteSpace(full) &&
                visualReading == null && model != target && (text.Length == 0 || text == model) &&
                binding.Confirms(frame, ink, glyph, target, model))
            {
                (text, visualReading) = (target, model);
                verifiedBinding = true;
            }
            // For two Han characters, require an exact transcription AND
            // nearly identical pixels in both cells. Never infer a different word.
            if (target.Length == 2 && han && !clipped && string.IsNullOrWhiteSpace(full) &&
                text.Length == 0 && model == target && reading.Confidence >= .82 &&
                Math.Abs(ink.Width / glyph - 2) <= .35 && prompt?.Identical(frame, ink, target) == true)
                (text, visualReading) = (target, "低置信度同名");
            // Count visible rows before filtering unreadable or unrelated labels.
            bool wholeRowOnly = false;
            if (reread != null && visualReading == null && !clipped && !longer &&
                string.IsNullOrWhiteSpace(full) && model != target && (text.Length == 0 || text == model) &&
                prompt?.Contradicts(frame, ink, target) != true &&
                CharacterReview.Confirm(target, model, area, ink, glyph, popup.Rows.Length == 1, ReadAgain, token, out wholeRowOnly))
                (text, visualReading) = (target, model);
            if (!clipped && string.IsNullOrWhiteSpace(full) && visualReading == null && text != target &&
                (text.Length == 0 || text == model) && CharacterReview.Plausible(target, reading, ink, glyph) && prompt?.Contradicts(frame, ink, target) != true)
            {
                // Keep a readable near-name distinct so it cannot hide
                // a literal match that appears later in the same menu.
                if (model != target) text = model;
                plausible.Add((rows.Count, model));
            }
            if (reread != null && !clipped && string.IsNullOrWhiteSpace(full) &&
                (model != target || text.Length == 0 || reading.Confidence < .90) &&
                (!longer || popup.Rows.Length == 1 || References.Rank(target, model) == 2) && prompt?.Contradicts(frame, ink, target) != true)
                reviews.Add((rows.Count, area, reading));
            // A deleted character can leave every emitted token at 100%
            // confidence. The expected number of full cells must be visible.
            if (han && target.Length is >= 3 and <= 12 && !clipped && string.IsNullOrWhiteSpace(full) &&
                Math.Abs(ink.Width / glyph - target.Length) <= .48)
            {
                string raw = text.Length == 0 ? model : text;
                bool fragment = raw.Length > 0 && raw.Length <= target.Length - 2 && target.EndsWith(raw, StringComparison.Ordinal);
                bool unreadable = (text.Length == 0 || fragment) && !PromptGlyphs.OneSubstitution(target, model) && !model.Contains('…') &&
                    model.Length <= target.Length && model.All(c => c is >= '\u3400' and <= '\u9fff');
                // If the independent crop could not verify a substitution,
                // the actual pixels on another row may still corroborate it.
                bool substitution = popup.Rows.Length > 1 && PromptGlyphs.OneSubstitution(target, raw);
                if ((unreadable || substitution || PromptGlyphs.MissingIndex(target, raw) >= 0) &&
                    prompt?.Contradicts(frame, ink, target) != true)
                    rechecks.Add((rows.Count, unreadable ? "" : raw, area,
                        popup.Rows.Length == 1 && unreadable && (model.Length == 0 || model == target)));
            }
            // Keep visibly different clipped outfits in the list. They
            // are not unreadable rows and cannot become the base name.
            if (string.IsNullOrWhiteSpace(text) || (text == target && longer &&
                (!clipped || ink.Width / glyph > target.Length + 2))) text = "";
            rows.Add(new(text, point, text.Length == 0 && !longer, visualReading) {
                VerifiedBinding = verifiedBinding,
                WholeRowConfirmed = wholeRowOnly
            });
        }
        foreach (var (index, original, area, singleUnreadable) in rechecks)
        {
            token.ThrowIfCancellationRequested();
            var ink = bounds[index];
            // Only a longer row independently read with the complete target
            // prefix can corroborate these pixels. Never select that row.
            bool supported = Enumerable.Range(0, rows.Count).Any(i =>
            {
                var row = rows[i];
                return i != index && !row.Uncertain && row.VisualReading == null &&
                row.Name.Length > target.Length && row.Name.StartsWith(target, StringComparison.Ordinal) &&
                References.VisiblePrefix(row.Name) == null && bounds[i].Width > ink.Width + glyph * .65 &&
                PromptGlyphs.SamePrefix(frame, ink, bounds[i], target.Length);
            });
            // Equal-length substitutions cannot be rescued by padding alone.
            // Keep an unverified near-name intact so it cannot block a real exact row.
            if (!supported && original.Length == target.Length) continue;
            bool conflict = false;
            if (!supported && reread != null)
            {
                // Vary the white margin around the same unmodified row.
                // Reject a competing full name, even when one pass agrees.
                bool Confirms(int pad)
                {
                    token.ThrowIfCancellationRequested();
                    var vote = ReadAgain(area, pad);
                    string value = MarkerResolver.Clean(vote.Text);
                    if (value.Length != 0 && value != target) conflict = true;
                    return vote.Confidence >= (target.Length <= 3 ? .90 : .82) && value == target;
                }
                int first = (int)Math.Round(glyph * .25);
                int second = Math.Max(first + 1, (int)Math.Round(glyph * .36));
                // Check both margins even if the first is empty, so either
                // reading can veto a pixel-only recovery.
                supported = Confirms(first) & Confirms(second);
            }
            // A single row has no sibling to compare with. Require the entire
            // pre-click name to be visible and every cell to match exactly.
            if (!supported && singleUnreadable && !conflict && prompt?.Identical(frame, ink, target) == true)
                supported = true;
            if (conflict) plausible.RemoveAll(p => p.Index == index);
            rows[index] = supported
                ? new(target, rows[index].Center, VisualReading: original.Length == 0 ? "未读清" : original)
                : new(original, rows[index].Center, true);
        }
        var proposals = new List<(int Index, Candidate Candidate)>();
        foreach (var (index, area, initial) in reviews)
        {
            var ink = bounds[index];
            int originalPad = Math.Max(1, ink.Height / 7);
            // Reuse full-row readings, including custom workflow margins.
            // Never count the same pixel padding twice or include a local crop.
            var pads = crops.Keys.Where(k => k.Item1 == area).Select(k => k.Item2)
                .Concat(RecognitionPolicy.Current.ReviewMargins.Select(m => (int)Math.Round(m * glyph)))
                .Concat(Enumerable.Range(originalPad + 1, 2))
                .Where(p => p != originalPad).Distinct().Take(2).ToArray();
            Reading[] votes = [initial, ReadAgain(area, pads[0]), ReadAgain(area, pads[1])];
            rows[index] = OptionReview.Evaluate(rows[index], target, votes, ink.Width / glyph,
                rows.Count == 1, allowSingleOption, binding != null, out var proposal);
            if (proposal != null) proposals.Add((index, proposal));
        }
        if (proposals is [(var proposedIndex, var proposed)] && !rows.Where((_, i) => i != proposedIndex).Any(r =>
            r.Uncertain || References.VisiblePrefix(r.Name) != null || References.Rank(target, r.Name) > 0 ||
            OptionReview.OneEdit(target, r.Name)))
            rows[proposedIndex] = proposed;
        // Rank only after every row has had a chance to prove an exact
        // match. Never break a tie using confidence in the OCR output.
        if (plausible.Count == 1)
        {
            var (index, original) = plausible[0];
            bool competing = rows.Where((_, i) => i != index).Any(row =>
                row.Uncertain || row.Name.Length == 0 || References.VisiblePrefix(row.Name) != null ||
                References.Rank(target, row.Name) > 0 || OptionReview.OneEdit(target, row.Name));
            var row = rows[index];
            if (!competing && row.VisualReading == null && row.Name != target &&
                (row.Name.Length == 0 || row.Name == original))
                rows[index] = new(target, row.Center, VisualReading: original) { Nearest = true };
        }
        return rows.ToArray();
    }
}
