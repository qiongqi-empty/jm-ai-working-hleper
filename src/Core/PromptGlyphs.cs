using System.Drawing;

namespace Assistant.Core;

// Compare the actual rendering before opening the menu with an unabridged
// label. A close spelling alone is never evidence that two assets are equal.
public sealed class PromptGlyphs
{
    private readonly Frame before;
    private readonly Rectangle label;
    private readonly Target item;

    private PromptGlyphs(Frame before, Rectangle label, Target item) =>
        (this.before, this.label, this.item) = (before, label, item);

    private static bool Han(string value) => value.All(c => c is >= '\u3400' and <= '\u9fff');

    public static PromptGlyphs? Capture(Frame frame, Rectangle editor, Target item)
    {
        int length = item.Name.Length;
        if (length is < 2 or > 12 || !Han(item.Name) || !editor.Contains(item.Caret)) return null;
        double font = editor.Width / 47.5;
        var marker = frame.LeadingMarkers(editor).FirstOrDefault(m => m.Near(item));
        var area = marker?.Label;
        // A browser range can locate an inline @ even without a leading marker.
        if (area == null && item.AtX is int x && Math.Abs((item.Caret.X + 1 - x) / font - length - 1) < .35)
        {
            int half = (int)Math.Ceiling(font * .65);
            area = Rectangle.FromLTRB(x + (int)Math.Round(font), item.Caret.Y - half,
                item.Caret.X + 1, item.Caret.Y + half);
        }
        if (area == null || !editor.Contains(area.Value)) return null;
        // At small sizes the tail of @ can extend into the leading marker
        // crop. Anchor the grid at the colon before measuring its ink.
        var crop = area.Value;
        int left = item.Caret.X + 1 - (int)Math.Round(font * length);
        if (marker != null && left > crop.Left && left - crop.Left <= font * .30)
        {
            // The colon can lie a pixel or two inside its cell. Do not cut
            // into the first character when the estimated edge touches ink.
            if (!frame.HasInk(new(crop.Left, crop.Top, 1, crop.Height), 1))
                while (left > crop.Left && frame.HasInk(new(left - 1, crop.Top, 1, crop.Height), 1)) left--;
            crop = Rectangle.FromLTRB(left, crop.Top, crop.Right, crop.Bottom);
        }
        var ink = frame.InkBounds(crop);
        // The editor's background is about 8 levels darker than the menu.
        // A blurred outer stroke may fall just under the normal threshold.
        if (ink.Width < font * (length - .5) || ink.Height < 9)
            ink = frame.InkBounds(crop, 117);
        if (ink.Height < Math.Max(9, font * .7) || ink.Height > font * 1.3 ||
            Math.Abs(ink.Width / font - length) > .50) return null;
        return new(frame, ink, item);
    }

    // Per-cell zero-mean correlation removes the normal/hover background.
    // Search one pixel around each origin for antialiasing/rounding. Never
    // stretch a shorter name or drop a trailing glyph to get a better score.
    private static double Score(Frame before, Frame after, Rectangle cell, int x, int y)
    {
        if (!after.Area.Contains(new Rectangle(x, y, cell.Width, cell.Height))) return 0;
        double a = 0, b = 0, aa = 0, bb = 0, ab = 0;
        for (int j = 0; j < cell.Height; j++)
            for (int i = 0; i < cell.Width; i++)
            {
                int u = before.Gray[(cell.Y + j) * before.Width + cell.X + i];
                int v = after.Gray[(y + j) * after.Width + x + i];
                a += u; b += v; aa += u * u; bb += v * v; ab += u * v;
            }
        double n = cell.Width * cell.Height;
        double va = aa - a * a / n, vb = bb - b * b / n;
        if (Math.Min(va, vb) < n * 16 * 16) return 0;
        return (ab - a * b / n) / Math.Sqrt(va * vb);
    }

    // A costume can supply a second rendering of the base name even when
    // the editor is obscured. Compare every cell at one common offset.
    internal static bool SamePrefix(Frame frame, Rectangle original, Rectangle variant, int length)
    {
        if (Math.Abs(original.Left - variant.Left) > 2 || Math.Abs(original.Height - variant.Height) > 3)
            return false;
        // A hover tint can shift the first above-threshold pixel by one
        // column even though both labels start in the same physical column.
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                bool matches = true;
                for (int i = 0; i < length; i++)
                {
                    int left = original.Width * i / length;
                    var cell = new Rectangle(original.Left + left, original.Top,
                        original.Width * (i + 1) / length - left, original.Height);
                    if (Score(frame, frame, cell, variant.Left + left + dx, variant.Top + dy) < .99)
                    {
                        matches = false;
                        break;
                    }
                }
                if (matches) return true;
            }
        return false;
    }

    internal bool Identical(Frame frame, Rectangle ink, string target) =>
        Compare(frame, ink, target, true) == true;

    internal bool Contradicts(Frame frame, Rectangle ink, string target) =>
        Compare(frame, ink, target, false) == false;

    // true = all cells agree, false = one visibly different character in
    // otherwise identical typography, null = insufficient evidence.
    private bool? Compare(Frame frame, Rectangle ink, string target, bool requireIdentical)
    {
        if (target != item.Name || Math.Abs(ink.Width - label.Width) > 2 ||
            Math.Abs(ink.Height - label.Height) > 2) return null;
        int n = target.Length;
        double sum = 0, worst = 1;
        for (int i = 0; i < n; i++)
        {
            int start = label.Width * i / n;
            var cell = new Rectangle(label.Left + start, label.Top,
                label.Width * (i + 1) / n - start, label.Height);
            double best = 0;
            for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++)
                    best = Math.Max(best, Score(before, frame, cell, ink.Left + ink.Width * i / n + x, ink.Top + y));
            sum += best;
            worst = Math.Min(worst, best);
        }
        double others = (sum - worst) / (n - 1);
        // Short names and near-identical rendering need the strictest test:
        // the two horizontal strokes in 未/末 can still correlate at 0.98.
        if (requireIdentical || n <= 4 || others >= .985)
        {
            if (worst >= .992) return true;
        }
        else if (worst >= .94 && others >= .955 && others - worst <= .035) return true;
        if (others >= .985 && worst < .985 && others - worst > .01) return false;
        if (worst < .80 && others >= .96) return false;
        return null;
    }

    // With a browser-confirmed prompt and no usable OCR result, require
    // near-identical rasterization of *every* cell. Never apply this to
    // a different browser title, a visible qualifier or a short name.
    private bool CanUsePixels(string model) =>
        item.BrowserText && item.Name.Length >= 6 && Han(model) &&
        model.Length >= item.Name.Length - 1 && model.Length <= item.Name.Length;

    internal static bool OneSubstitution(string name, string text) =>
        text.Length == name.Length && Han(text) &&
        name.Zip(text).Count(pair => pair.First != pair.Second) == 1;

    private bool CanReconcile(string text, bool browserTitle)
    {
        if (browserTitle && item.BrowserText) return false;
        string name = item.Name;
        if (text.Length == name.Length) return OneSubstitution(name, text);
        // The row OCR can drop one glyph. The measured width and the
        // image of every character must still match the original.
        return !browserTitle && name.Length >= 4 && Han(text) && MissingIndex(name, text) >= 0;
    }

    internal static int MissingIndex(string name, string text)
    {
        if (text.Length != name.Length - 1 || !Han(name)) return -1;
        int i = 0;
        while (i < text.Length && name[i] == text[i]) i++;
        return name.AsSpan(i + 1).SequenceEqual(text.AsSpan(i)) ? i : -1;
    }

    internal (string Name, string? VisualReading) Verify(Frame frame, Rectangle ink, string target,
        string text, string model, bool browserTitle, bool lowConfidence)
    {
        if (target.Length == 2 || (browserTitle && item.BrowserText)) return (text, null);
        string original = text.Length == 0 ? model : text;
        // The alternative Windows reader can make additional mistakes.
        // Keep the closer transcription only for a full, unqualified row.
        if (!browserTitle && original != target && !CanReconcile(original, false) &&
            Han(original) && original.Length <= target.Length && CanReconcile(model, false))
            original = model;
        bool weak = original != target && !CanReconcile(original, browserTitle);
        if (weak && (browserTitle || text.Length != 0 || !lowConfidence || !CanUsePixels(model))) return (text, null);
        bool? agrees = Compare(frame, ink, target, weak);
        if (agrees == true && text != target) return (target, original);
        // Do not let OCR collapse two visibly different names into one.
        if (agrees == false && text == target) return ("", null);
        return (text, null);
    }
}
