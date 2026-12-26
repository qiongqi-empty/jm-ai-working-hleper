using System.Drawing;

namespace Assistant.Core;

public record NodeOffset(int X = 0, int Y = 0)
{
    public bool Valid => X is >= -500 and <= 2000 && Y is >= -500 and <= 500;
}

public sealed partial class Frame
{
    // The menu can be flipped or clamped against a window edge. Locate the
    // panel independently and read the actual rows before authorizing input.
    public Rectangle? VideoRow(Func<Rectangle, string> read)
    {
        var labels = WorkflowPack.Active.Group.MenuLabels;
        var matches = new List<Rectangle>();
        foreach (var box in Components(35, 43, Area))
        {
            if (box.Width < 118 || box.Width > 520 || box.Height < 2.3 * box.Width || box.Height > 3.7 * box.Width) continue;
            Rectangle Row(int i) => new(box.X + box.Width * 18 / 100,
                box.Y + box.Width * (19 + i * 20) / 100, box.Width * 40 / 100, box.Width * 16 / 100);
            bool Label(int i) => read(Row(i)).Trim() == labels[i];
            if (Label(2) && new[] { 0, 1, 3 }.Count(Label) >= 2)
                matches.Add(Row(2));
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    // Exclude the upload tile and the footer. The placeholder includes a
    // medium-gray @ button, brighter than the rest of its text. Only a narrow
    // insertion caret at the very start may be as bright as actual text.
    public static Rectangle VideoBody(Rectangle field) => Rectangle.FromLTRB(
        field.Left + field.Width / 100, field.Top + field.Width * 9 / 100,
        field.Right - field.Width / 100, field.Bottom - field.Width / 50);

    private static int CaretWidth(Rectangle field) => Math.Max(2, field.Width / 250);

    public bool HasVideoText(Rectangle field)
    {
        var ink = InkBounds(VideoBody(field), 185);
        return ink.Width > CaretWidth(field) && ink.Height >= 4 && HasInk(ink, 10, 185);
    }

    // Ctrl+Home or wheel delivery alone does not establish the viewport.
    // Check the first text line, including ignored @ markers and plain prose.
    public static Rectangle FirstVideoLine(Rectangle field) => new(field.Left + field.Width / 100,
        field.Top + field.Width / 10, field.Width * 45 / 100, field.Width * 4 / 100);

    public bool ShowsPromptStart(Rectangle field, string prompt, Func<Frame, Rectangle, string> read)
    {
        var line = FirstVideoLine(field);
        if (!field.Contains(line) || !HasInk(line, 10, 185)) return false;
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Take(12).ToArray());
        string first = prompt.TrimStart().Split(['\r', '\n'], 2)[0];
        string expected = Key(first);
        string actual = Key(read(this, line));
        if (expected.Length == 0) return false;
        // This tolerance only confirms scrolling. It never authorizes a material.
        return expected == actual || (expected.Length >= 8 && OptionReview.OneEdit(expected, actual));
    }

    public Rectangle? EmptyVideoEditor(Func<Frame, Rectangle, string> read)
    {
        Rectangle field;
        try { field = Editor(); } catch (PanelUnavailableException) { return null; }
        if (field.Height < field.Width * .15 || field.Height > field.Width * .31) return null;
        var region = new Rectangle(field.Left + field.Width / 100, field.Top + field.Width * 10 / 100,
            field.Width * 65 / 100, field.Width * 4 / 100);
        if (!field.Contains(region)) return null;
        var body = VideoBody(field);
        var ink = InkBounds(body, 185);
        if (!ink.IsEmpty && (ink.Width > CaretWidth(field) ||
            ink.Left > body.Left + field.Width / 80 || ink.Bottom > region.Bottom + field.Width / 100))
            return null;
        // Keep the dim-text veto outside the inline @. Remove the caret
        // only from the OCR copy so blinking cannot spoil the first glyph.
        int bright = 0;
        var pixels = new byte[region.Width * region.Height];
        for (int y = 0; y < region.Height; y++)
            for (int x = 0; x < region.Width; x++)
            {
                if (ink.Contains(region.Left + x, region.Top + y)) continue;
                int value = Gray[(region.Top + y) * Width + region.Left + x];
                if (value > 138 && (x < field.Width * .28 || x > field.Width * .48) && ++bright >= 18)
                    return null;
                pixels[y * region.Width + x] = (byte)Math.Clamp((value - 38) * 3, 0, 255);
            }
        var strip = new Frame(region.Width, region.Height, pixels);
        if (!strip.HasInk(strip.Area, 15)) return null;
        var text = read(strip, strip.Area);
        if (WorkflowPack.Active.Group.Placeholder.Count(t => text.Contains(t, StringComparison.Ordinal)) < 2) return null;
        return region;
    }

    public Rectangle? SelectedVideo(Rectangle field)
    {
        // Fast mode docks the editor directly below the node. Other modes
        // insert a palette strip. Thumbnails can join the editor mask to
        // part of that strip. Never choose between two plausible nodes.
        int w = field.Width, center = field.Left + w / 2;
        var search = Rectangle.FromLTRB(center - w / 3, field.Top - w * 2 / 3,
            center + w / 3, field.Top - w / 100);
        var found = Components(18, 48, search, minimumArea: 120)
            .Where(r => r.Width >= 32 && r.Height >= 19 && r.Width < w / 2)
            .Select(NodeBody).Where(r =>
                r.Width >= 32 && r.Height >= 19 &&
                r.Width >= r.Height * .38 && r.Width <= r.Height * 2.6 &&
                Math.Abs(r.Left + r.Width / 2 - center) <= Math.Max(7, r.Width / 5) &&
                field.Top - r.Bottom >= w * .025 && field.Top - r.Bottom <= w * .16 &&
                r.Top > 0 && r.Top > search.Top).ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    // The title above the frame and the two side handles can touch its
    // connected component. Use the dense rectangle for alignment and spacing.
    private Rectangle NodeBody(Rectangle box)
    {
        // Recover the leading pixel skipped by the half-resolution grid.
        box = Rectangle.Intersect(Area, Rectangle.Inflate(box, 1, 1));
        int[] columns = new int[box.Width], rows = new int[box.Height];
        for (int y = 0; y < box.Height; y++)
            for (int x = 0; x < box.Width; x++)
                if (Gray[(box.Top + y) * Width + box.Left + x] is >= 18 and <= 48)
                {
                    columns[x]++;
                    rows[y]++;
                }
        int left = Array.FindIndex(columns, count => count * 2 > box.Height);
        int top = Array.FindIndex(rows, count => count * 2 > box.Width);
        if (left < 0 || top < 0) return Rectangle.Empty;
        int right = Array.FindLastIndex(columns, count => count * 2 > box.Height);
        int bottom = Array.FindLastIndex(rows, count => count * 2 > box.Width);
        return Rectangle.FromLTRB(box.Left + left, box.Top + top, box.Left + right + 1, box.Top + bottom + 1);
    }

    public Point? NextBlank(Rectangle node, NodeOffset offset)
    {
        if (!offset.Valid || !Area.Contains(node) || node.Width < 32 || node.Height < 19) return null;
        int gap = (int)Math.Round(node.Width * WorkflowPack.Active.Group.GapRatio);
        var point = new Point(node.Right + gap + offset.X, node.Top + offset.Y);
        var vacant = new Rectangle(point.X - 9, point.Y - 9, node.Width + 18, node.Height + 18);
        if (point.X <= node.Right + 10 || !Area.Contains(vacant) || point.Y < 12) return null;
        for (int y = vacant.Top; y < vacant.Bottom; y++)
            for (int x = vacant.Left; x < vacant.Right; x++)
                if (Gray[y * Width + x] > 17) return null;
        return point;
    }
}

public interface IEpisodeCanvas : ICanvas
{
    Task WaitForMenu();
    Task CreateVideo();
    Task PasteAndReturnToTop(string text);
    Task ScrollReferences();
    Task DoubleClickNext(NodeOffset offset);
}

public sealed class EpisodeRun(Workflow reference, int timeout, NodeOffset offset, AssetBindings? bindings = null)
{
    public async Task Run(Shot[] shots, IEpisodeCanvas canvas, Action<string> log, Action<Shot> complete, CancellationToken token)
    {
        if (!offset.Valid || shots.Length == 0 || shots.Select(s => s.Episode).Distinct().Count() != 1 ||
            shots.Any(s => string.IsNullOrWhiteSpace(s.Prompt)) || shots.Zip(shots.Skip(1)).Any(x => x.First.Number >= x.Second.Number))
            throw new InvalidDataException("请选择同一集内不重复、按顺序排列的段落，并检查偏移量。");
        var choices = bindings ?? AssetBindings.Empty;
        if (shots.SelectMany(s => s.ReferenceNames(reference.Ignore)).Any(n => choices.Resolve(n).Length == 0))
            throw new InvalidOperationException("已绑定的图片不可用，请重新选择或解除绑定。");
        for (int i = 0; i < shots.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var shot = shots[i];
            var wanted = shot.ReferenceNames(reference.Ignore);
            log($"第 {shot.Episode} 集 · 第 {shot.Number} 段，等待新建节点菜单。");
            if (i > 0)
            {
                await canvas.DoubleClickNext(offset);
                token.ThrowIfCancellationRequested();
            }
            await canvas.WaitForMenu();
            token.ThrowIfCancellationRequested();
            await canvas.CreateVideo();
            token.ThrowIfCancellationRequested();
            await canvas.PasteAndReturnToTop(shot.Prompt);
            int done = 0, scrolls = 0;
            while (done < wanted.Length)
            {
                token.ThrowIfCancellationRequested();
                var pending = await canvas.Scan(reference.Ignore);
                bool MatchesPage() => canvas.Unreadable.Count == 0 && pending.Length <= wanted.Length - done &&
                    pending.Select((t, k) => References.Rank(wanted[done + k], t.Name)).All(rank => rank >= References.SeparatorMatch);
                // A repaint can briefly expose a clipped row or an empty page.
                for (int retry = 0; retry < 2 && (pending.Length == 0 || !MatchesPage()); retry++)
                {
                    await Task.Delay(160, token);
                    pending = await canvas.Scan(reference.Ignore);
                }
                if (pending.Length > wanted.Length - done || canvas.Unreadable.Count != 0)
                    throw new InvalidOperationException($"第 {shot.Number} 段还应有 {wanted.Length - done} 个引用，读到 {pending.Length} 个，未读清 {canvas.Unreadable.Count} 个。已保留节点，请核对后继续。");
                if (pending.Length == 0)
                {
                    // The prompt start has been verified. A long introduction
                    // can put even the first reference below the fold.
                    if (++scrolls > 12)
                        throw new InvalidOperationException($"第 {shot.Number} 段未找到「{wanted[done]}」，已暂停。");
                    log($"向下核对剩余 {wanted.Length - done} 个标记。");
                    await canvas.ScrollReferences();
                    continue;
                }
                if (!MatchesPage())
                    throw new InvalidOperationException($"第 {shot.Number} 段可见标记与剧本从「{wanted[done]}」起的顺序不一致，已暂停。");
                var runner = new Runner(reference, canvas, log, token, popupTimeoutSeconds: timeout,
                    scriptNames: wanted.Take(done).Concat(wanted.Skip(done + pending.Length)).Select(choices.Resolve).ToArray())
                    { EpisodePage = choices.ForPage(wanted, done, pending) };
                log(await runner.Run());
                if (!runner.AllReplaced || runner.ConfirmedCount != pending.Length)
                    throw new InvalidOperationException($"第 {shot.Number} 段有未确认的引用，已暂停，请核对当前节点。");
                done += pending.Length;
                scrolls = 0;
            }
            token.ThrowIfCancellationRequested();
            if (wanted.Length > 0 && ((await canvas.Scan(reference.Ignore)).Length != 0 || canvas.Unreadable.Count != 0))
                throw new InvalidOperationException($"第 {shot.Number} 段仍有未核对的可见标记，已暂停。");
            token.ThrowIfCancellationRequested();
            complete(shot);
        }
    }
}
