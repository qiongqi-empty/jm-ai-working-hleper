using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class HoverTests
{
    const string Aunt = "老孙家婶子";
    static Frame Tile(string file)
    {
        using var stream = new GZipStream(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", file + ".gray.gz")), CompressionMode.Decompress);
        var pixels = new byte[300 * 175];
        stream.ReadExactly(pixels);
        return new(300, 175, pixels);
    }

    static (Frame Before, Frame After, Point Anchor, Rectangle Box, int Editor) Scene(
        Frame tile, string background, double scale, int edge, bool above)
    {
        int w = (int)Math.Round(240 * scale), h = (int)Math.Round(140 * scale);
        int width = w + 260, height = h + 210;
        var pixels = new byte[width * height];
        var box = new Rectangle(edge switch { -1 => 6, 1 => width - w - 6, _ => 129 }, above ? 31 : 131, w, h);
        var anchor = new Point(box.X + w / 2, (above ? box.Bottom : box.Top) + (above ? 1 : -1) * (int)(18 * scale));
        void Fill(Rectangle area, byte color)
        {
            var clip = Rectangle.Intersect(new(0, 0, width, height), area);
            for (int y = clip.Top; y < clip.Bottom; y++) Array.Fill(pixels, color, y * width + clip.Left, clip.Width);
        }
        Fill(new(0, 0, width, height), 13);
        Fill(new(anchor.X - 20, 0, width, height), 30);
        if (background == "same") Fill(new(anchor.X - 20, 0, width, height), 38);
        if (background == "connector") Fill(new(0, box.Top + 41, width, 4), 46);
        if (background == "flat") Fill(Rectangle.Inflate(box, 40, 36), 38);
        var before = new Frame(width, height, (byte[])pixels.Clone());
        if (background == "focus") Fill(new(anchor.X - 20, 0, width, height), 41);
        if (background == "shadow") Fill(Rectangle.Inflate(box, 25, 21), 35);
        if (background == "strip") Fill(new(0, box.Top + 8, width, box.Height - 16), 47);
        if (background == "border") Fill(new(box.Left - 5, box.Top - 6, box.Width + 12, box.Height + 40), 36);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte gray = tile.Gray[y * tile.Height / h * tile.Width + x * tile.Width / w];
                if (gray != 0) pixels[(box.Top + y) * width + box.Left + x] = gray;
            }
        return (before, new Frame(width, height, pixels), anchor, box, (int)Math.Round(666 * scale));
    }

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        var strong = Tile("strong");
        int total = 0, correct = 0, refused = 0;
        foreach (var surface in new[] { "plain", "same", "connector", "focus", "shadow", "strip", "border", "flat" })
        {
            int hits = 0;
            foreach (double zoom in new[] { .8, 1, 1.1, 1.2, 1.25, 1.5 })
                foreach (int side in new[] { -1, 0, 1 })
                    foreach (bool up in new[] { true, false })
                    {
                        var (before, after, anchor, box, editor) = Scene(strong, surface, zoom, side, up);
                        var popup = after.OpenedMenu(anchor, before, editor, out var issue);
                        if (surface == "flat")
                        {
                            // No outer edge is visible. Do not infer the number of rows.
                            if (popup == null) { hits++; refused++; }
                            continue;
                        }
                        total++;
                        if (popup?.Rows.Length == 2 && popup.Bounds.Contains(box.Left + box.Width / 2, box.Top + 10) &&
                            Math.Abs(popup.Bounds.Left - box.Left) <= 3 && Math.Abs(popup.Bounds.Top - box.Top) <= 3 &&
                            after.Overlay(anchor, before, editor) == popup.Bounds)
                        { hits++; correct++; }
                        else if (zoom == 1.25 && side == 0 && up)
                            Console.WriteLine($"{surface} expected {box} got {popup?.Bounds} {issue}");
                    }
            Console.WriteLine($"Geometry {surface}: {hits}/36");
        }
        Console.WriteLine($"Geometry located: {correct}/{total}, no boundary: {refused}/36 refused");
        foreach (var (file, name) in new[] { ("strong", "大壮"), ("aunt", Aunt) })
        {
            var (before, after, anchor, box, editor) = Scene(Tile(file), "plain", 1.25, 0, true);
            var popup = after.OpenedMenu(anchor, before, editor, out _)!;
            var rows = await PopupReader.Read(after, popup, name, r => reader.Read(after, r), (_, _) => Task.FromResult<string?>(null), default);
            check(PopupSearch.Choice(name, rows, out _) == 0 && popup.Rows[0].Contains(rows[0].Center),
                $"read and choose {name} in two-row highlighted menu");
            if (name != Aunt)
            {
                check(PopupSearch.Choice(name, rows[1..], out _) < 0, "winter alone cannot match a two-character name");
                check(PopupSearch.Choice(name, [rows[1], rows[0]], out _) == 1, "two-character original can follow winter");
                continue;
            }
            Task<Candidate[]> Read(string? browser = null, string? winter = null) =>
                PopupReader.Read(after, popup, name, r => new Reading(r == popup.Rows[0] ? "老孙家子" : winter ?? Aunt + "冬装", .999),
                    (_, _) => Task.FromResult<string?>(null), default, (r, _) => r == popup.Rows[0] ? browser : null);
            var fixedRows = await Read();
            check(PopupSearch.Choice(name, fixedRows, out _) == 0 && fixedRows[0].VisualReading == "老孙家子",
                "model loses 婶 and the winter separator without a prompt crop");
            check(PopupSearch.Choice(name, await Read("老孙家子"), out _) < 0, "browser title vetoes an inferred missing character");
            check(PopupSearch.Choice(name, await Read(winter: "老孙家嫂子-冬装"), out _) < 0, "do not borrow a different outfit prefix");
            check(PopupSearch.Choice(name, await Read(winter: Aunt + "-冬…"), out _) < 0, "clipped text is not a witness");
            check(PopupSearch.Choice(name, [.. fixedRows, new(name, new(30, 30))], out _) < 0, "literal duplicate blocks corroborated row");
            long now = 0;
            var failed = await PopupSearch.Wait(name, async () => await Read("老孙家子"), default, () => now,
                (ms, _) => { now += ms; return Task.CompletedTask; });
            check(failed.Reason?.Contains("第 4 字「婶」") == true, "timeout identifies an omitted character");
        }
        check(correct == total && refused == 36, "252 positioned menus recognized and 36 indistinguishable boundaries rejected");
        await Fisher(reader, check);
        await NoisyPairs(reader, check);
        await Omissions(reader, check);
    }

    static async Task Fisher(LocalOcr reader, Action<bool, string> check)
    {
        const string target = "抱娃的渔民媳妇", misread = "抱娃的渔民娘妇", winter = target + "-冬装";
        var (before, after, anchor, _, editor) = Scene(Tile("fisherHover"), "focus", 1.25, 0, true);
        var popup = after.OpenedMenu(anchor, before, editor, out _)!;
        check(popup.Rows.Length == 2, "125% highlighted fisher menu located");
        var first = popup.Rows[0];
        int Pick(Candidate[] rows) => PopupSearch.Choice(target, rows, out _);
        Task<Candidate[]> Read(string original = misread, string outfit = winter, string? full = null) =>
            PopupReader.Read(after, popup, target, r => new Reading(r == first ? original : outfit, .999),
                (_, _) => Task.FromResult<string?>(null), default, (r, _) => r == first ? full : null);
        var actual = await PopupReader.Read(after, popup, target, r => reader.Read(after, r),
            (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(after, r, pad));
        check(Pick(actual) == 0, "model reads 125% fisher menu without the prompt crop");
        var recovered = await Read();
        check(Pick(recovered) == 0 && recovered[0].VisualReading == misread && first.Contains(recovered[0].Center)
            && recovered[1].Name == winter, "v0.2.6 sixth character 娘 vs 媳 verified against full winter prefix");
        check(Pick(await Read(outfit: target + "冬装")) == 0, "missing separator on corroborating row");
        check(Pick(await Read(full: misread)) < 0, "conflicting browser name vetoes corrected row");
        check(Pick(await Read(outfit: target + "-冬…")) < 0 && Pick(await Read(outfit: misread + "-冬装")) < 0,
            "truncated and differently named outfits cannot corroborate");
        check(Pick(await Read(original: "抱娃的渔民娘子")) < 0, "multiple different characters are not inferred");
        check(Pick([.. recovered, recovered[0]]) < 0, "two verified originals are ambiguous");
        long now = 0;
        var confirmed = await PopupSearch.Wait(target, () => Task.FromResult<Candidate[]?>(recovered), default,
            () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        check(Pick(confirmed.Candidates) == 0 && now is >= 2000 and < 3000, "stable verified original within default limit");
        now = 0;
        var late = await PopupSearch.Wait(target, () => Task.FromResult<Candidate[]?>(now < 1700 ? recovered :
            [.. recovered, new(target, new(8, 20))]), default,
            () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        check(late.Candidates.Length == 0, "late exact duplicate vetoes verified original");
    }

    static async Task NoisyPairs(LocalOcr reader, Action<bool, string> check)
    {
        const string target = "抱娃的渔民媳妇";
        using var stream = new GZipStream(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", "fisherPairs.gray.gz")), CompressionMode.Decompress);
        var scene = new Frame(238, 120, new byte[238 * 120]);
        Rectangle original = new(0, 0, 238, 40), winter = new(0, 40, 238, 40), other = new(0, 80, 238, 40);
        int selected = 0, corrected = 0, wrong = 0;
        for (int i = 0; i < 24; i++)
        {
            stream.ReadExactly(scene.Gray);
            var longer = reader.Read(scene, winter);
            Task<Candidate[]> Read(Rectangle row) =>
                PopupReader.Read(scene, new(new(0, 0, 206, 120), [row, winter]), target,
                    r => r == winter ? longer : reader.Read(scene, r),
                    (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(scene, r, pad));
            var rows = await Read(original);
            if (PopupSearch.Choice(target, rows, out _) == 0)
            {
                selected++;
                if (rows[0].VisualReading == "抱娃的渔民娘妇") corrected++;
            }
            if (PopupSearch.Choice(target, await Read(other), out _) >= 0) wrong++;
        }
        check(selected >= 20 && corrected >= 3 && wrong == 0,
            $"12px paired OCR: selected {selected}/24, corrected {corrected}, false picks {wrong}/24");
    }

    static async Task Omissions(LocalOcr reader, Action<bool, string> check)
    {
        using var stream = new GZipStream(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", "omissions.gray.gz")), CompressionMode.Decompress);
        int correct = 0, rejected = 0, cases = 0;
        int rawHits = 0, singleHits = 0, singleCount = 0;
        int unknownHits = 0, unknownRejected = 0, replacedHits = 0, replacedRejected = 0;
        foreach (int size in new[] { 12, 14, 17, 18 })
            foreach (string weight in new[] { "Regular", "Bold" })
                foreach (string target in new[] { Aunt, "抱娃的渔民媳妇", "林知夏", "张未明", "大壮哥", "县城国营大饭店" })
                {
                    var strips = new Frame(200, 36 * 8, new byte[200 * 36 * 8]);
                    stream.ReadExactly(strips.Gray);
                    Rectangle Row(int index) => new(0, 36 * index, 200, 36);
                    var bounds = new Rectangle(0, 0, (int)Math.Round(size * 240 / 14.0), 140);
                    foreach (int i in new[] { 0, 1 })
                    {
                        var raw = reader.Read(strips, Row(i));
                        var actual = await PopupReader.Read(strips, new(bounds, [Row(i)]), target,
                            _ => raw, (_, _) => Task.FromResult<string?>(null), default,
                            reread: (r, padding) => reader.Read(strips, r, padding));
                        singleCount++;
                        if (raw.Text == target && raw.Confidence >= (target.Length == 3 ? .90 : .82)) rawHits++;
                        if (PopupSearch.Choice(target, actual, out _) == 0) singleHits++;
                        else Console.WriteLine($"Unconfirmed: {target} {size} {weight} {i}: {raw.Text} {raw.Confidence:F3}");
                    }
                    if (size == 12 && weight == "Regular" && target == Aunt)
                    {
                        var marker = new Marker(new Rectangle(0, 0, 60, 12), new Point(60, 6));
                        check(MarkerResolver.Local(marker, new(0, 0, 570, 200), pad =>
                            pad == 4 ? new(Aunt, .93) : new("老孙家子", .999)) == Aunt,
                            "third padding resolves measured omission in pre-click marker");
                        var shortRow = await PopupReader.Read(strips, new(bounds, [Row(6)]), target,
                            _ => new Reading("老孙家子", .99), (_, _) => Task.FromResult<string?>(target), default);
                        check(PopupSearch.Choice(target, shortRow, out _) < 0, "Windows OCR cannot promote visibly shorter label");
                        var one = new Popup(bounds, [Row(1)]);
                        var raw = reader.Read(strips, one.Rows[0]);
                        var actual = await PopupReader.Read(strips, one, target, r => reader.Read(strips, r),
                            (_, _) => Task.FromResult<string?>(null), default,
                            reread: (r, padding) => reader.Read(strips, r, padding));
                        Console.WriteLine($"Single row: {raw.Text} {raw.Confidence:F3} -> {actual[0].Name}");
                        check(PopupSearch.Choice(target, actual, out _) == 0, "real OCR varying padding, single result without winter");
                        var pair = await PopupReader.Read(strips, new(bounds, [Row(1), Row(2)]), target,
                            r => reader.Read(strips, r), (_, _) => Task.FromResult<string?>(null), default,
                            reread: (r, padding) => reader.Read(strips, r, padding));
                        check(PopupSearch.Choice(target, pair, out _) == 0 && Row(1).Contains(pair[0].Center),
                            "raw 12px model with winter picks the original and keeps the point on its row");
                        var conflict = await PopupReader.Read(strips, one, target, _ => new Reading("老孙家子", 1),
                            (_, _) => Task.FromResult<string?>(null), default,
                            reread: (_, padding) => new Reading(padding == 3 ? target : "老孙家嫂子", .99));
                        check(PopupSearch.Choice(target, conflict, out _) < 0, "disagreeing alternate margins veto selection");
                    }
                    foreach (int hover in new[] { 0, 1 })
                        foreach (bool reverse in new[] { false, true })
                        {
                            var outfit = Row(3 - hover);
                            async Task<int> Index(int variant, string reading)
                            {
                                var label = Row(variant + hover);
                                var menu = new Popup(bounds, reverse ? [outfit, label] : [label, outfit]);
                                var rows = await PopupReader.Read(strips, menu, target, r => r == label
                                    ? new Reading(reading, reading.Length == 0 ? 0 : 1) : new Reading(target + "-冬装", 1),
                                    (_, _) => Task.FromResult<string?>(null), default);
                                return PopupSearch.Choice(target, rows, out _);
                            }
                            if (await Index(0, "") == (reverse ? 1 : 0)) unknownHits++;
                            if (await Index(4, "") < 0) unknownRejected++;
                            if (await Index(6, "") < 0) unknownRejected++;
                            for (int missing = 0; missing < target.Length; missing++)
                            {
                                cases++;
                                var omitted = target.Remove(missing, 1);
                                var replaced = omitted.Insert(missing, "误");
                                if (await Index(0, replaced) == (reverse ? 1 : 0)) replacedHits++;
                                if (await Index(0, omitted) == (reverse ? 1 : 0)) correct++;
                                else if (!reverse && missing == 0) Console.WriteLine($"Miss {target} {size} {weight} {hover}");
                                foreach (int variant in new[] { 4, 6 })
                                {
                                    if (await Index(variant, replaced) < 0) replacedRejected++;
                                    if (await Index(variant, omitted) >= 0)
                                        throw new Exception($"Wrong selection {target} {size} {weight} {hover} {variant} {missing}");
                                    rejected++;
                                }
                            }
                        }
                }
        check(replacedHits == cases && replacedRejected == cases * 2,
            $"substitution matrix {replacedHits}/{cases} recovered, {replacedRejected}/{cases * 2} near or short names rejected");
        check(unknownHits == 192 && unknownRejected == 384, "unreadable originals, real near-names and shorter labels");
        Console.WriteLine($"Single row model: {rawHits} -> {singleHits}/{singleCount}");
        check(singleHits == singleCount, "single-row real OCR across fonts, sizes, names and highlight states");
        Console.WriteLine($"Omission matrix: {correct}/{cases} positives, {rejected} rejected");
        check(correct == cases && rejected == cases * 2, "every omission position, row order, weight and hover state");
    }
}
