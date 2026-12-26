using Assistant.Core;
using System.Drawing;
using System.IO.Compression;

static class GlyphTests
{
    const string Name = "抱娃的渔民媳妇", Other = "抱娃的渔民娘妇", Winter = Name + "-冬装";

    static GZipStream Open(string name) => new(File.OpenRead(Path.Combine(
        AppContext.BaseDirectory, "fixtures", name + ".gray.gz")), CompressionMode.Decompress);

    // Draw the pre-click prompt on a different background and at a different
    // location from the candidate. The editor may expose an inline UIA range.
    static PromptGlyphs? Prompt(Frame tile, int size, string name = Name, bool browser = true)
    {
        var editor = new Frame((int)Math.Round(size * 47.5), 60, new byte[(int)Math.Round(size * 47.5) * 60]);
        Array.Fill(editor.Gray, (byte)30);
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 128; x++)
                editor.Gray[(y + 12) * editor.Width + 50 + x] = (byte)Math.Max(0, tile.Gray[y * tile.Width + x] - 8);
        var item = new Target(name, new Point(54 + size * name.Length, 30), 55 - size) { BrowserText = browser };
        return PromptGlyphs.Capture(editor, editor.Area, item);
    }

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        using var matrix = Open("glyphs");
        int errors = 0, recovered = 0, correct = 0, rejected = 0, falseClicks = 0;
        static Frame Tile(Stream stream)
        {
            var tile = new Frame(128, 32, new byte[128 * 32]);
            stream.ReadExactly(tile.Gray);
            return tile;
        }
        using var strokes = Open("strokes");
        int verified = 0, blankVerified = 0, boundRecovered = 0;
        foreach (int size in new[] { 11, 14, 16, 18 })
            foreach (string weight in new[] { "Regular", "Bold" })
                foreach (string pair in new[] { "未末", "土士", "日目", "千干", "己已", "白百", "渔鱼", "媳娘", "娃姓", "天夫" })
                {
                    string wanted = $"林{pair[0]}清", wrong = $"林{pair[1]}清";
                    var before = Tile(strokes);
                    var different = Tile(strokes);
                    var proof = Prompt(before, size, wanted);
                    var popup = new Popup(new(0, 0, (int)Math.Round(240 * size / 14.0), 88), [before.Area]);
                    var binding = new BoundGlyphs(wanted, (value, _) => [value == wanted ? before : different]);
                    async Task<Candidate> Bound(Frame pixels, string? browser = null) =>
                        (await PopupReader.Read(pixels, popup, wanted, _ => new Reading(wrong, .99),
                            (_, _) => Task.FromResult<string?>(null), default, (_, _) => browser, binding: binding)).Single();
                    var fixedRow = await Bound(before);
                    if (fixedRow.VerifiedBinding && fixedRow.Name == wanted && fixedRow.VisualReading == wrong) boundRecovered++;
                    if ((await Bound(different)).Name == wanted || (await Bound(before, wrong)).Name == wanted)
                        throw new Exception($"Binding verification failed {pair} {size} {weight}");
                    async Task<bool> Select(Frame tile, bool collapse = false, bool blank = false)
                    {
                        var rows = await PopupReader.Read(tile, popup, wanted, _ => blank ? new Reading("", 0) : new Reading(collapse ? wanted : wrong, .98),
                            (_, _) => Task.FromResult<string?>(null), default, prompt: proof);
                        return PopupSearch.Choice(wanted, rows, out _) == 0;
                    }
                    if (await Select(different)) throw new Exception($"False short name {pair} {size} {weight}");
                    if (await Select(different, true)) throw new Exception($"False exact {pair} {size} {weight}");
                    if (await Select(different, blank: true)) throw new Exception($"False unreadable {pair} {size} {weight}");
                    if (await Select(before, blank: true)) blankVerified++;
                    if (await Select(before)) verified++;
                    else Console.WriteLine($"Skipped {pair} {size} {weight}");
                }
        check(boundRecovered == 80, $"bound glyphs recover {boundRecovered}/80 misreads, reject all different strokes and conflicting browser titles");
        check(blankVerified == 80, $"single unreadable short names recover {blankVerified}/80 and reject different strokes");
        check(verified == 80, "80 short names recover with identical glyphs and reject real stroke differences");
        // Compare a single sharp reference of each weight/size with the whole
        // resampled matrix. Never generate the reference from a blurred test row.
        using var rivals = Open("bindingRivals");
        BoundGlyphs? bindingMatrix = null;
        int boundCrossScale = 0, boundPicks = 0, boundFalse = 0;
        PromptGlyphs? example = null;
        Frame? source = null;
        foreach (int size in Enumerable.Range(11, 6))
            foreach (string weight in new[] { "Regular", "Bold" })
                foreach (double blur in new[] { 0, .4, .65, .8 })
                    foreach (double scale in new[] { 1, .88, .72 })
                    {
                        var tile = Tile(matrix);
                        var other = Tile(matrix);
                        var prompt = Prompt(tile, size);
                        if (size == 14 && weight == "Regular" && blur == .65 && scale == .88)
                            (example, source) = (prompt, tile);
                        var menu = new Popup(new Rectangle(0, 0, (int)Math.Round(240 * size / 14.0), 88), [tile.Area]);
                        async Task<bool> Picks(Frame f, Reading ocr)
                        {
                            var rows = await PopupReader.Read(f, menu, Name, _ => ocr,
                                (_, _) => Task.FromResult<string?>(null), default, prompt: prompt,
                                reread: (r, pad) => reader.Read(f, r, pad), allowSingleOption: true);
                            return PopupSearch.Choice(Name, rows, out _) == 0;
                        }
                        if (blur == 0 && scale == 1)
                        {
                            var templates = new[] { "抱娃的渔民她妇", "抱娃的渔民姐妇", "抱娃的渔民妮妇", "胞娃的渔民媳妇" }
                                .ToDictionary(label => label, _ => Tile(rivals));
                            templates[Name] = tile;
                            templates[Other] = other;
                            bindingMatrix = new BoundGlyphs(Name, (label, _) => templates.TryGetValue(label, out var sample) ? [sample] : []);
                        }
                        if (bindingMatrix!.Confirms(tile, tile.InkBounds(tile.Area), size, Name, Other)) boundCrossScale++;
                        if (bindingMatrix.Confirms(other, other.InkBounds(other.Area), size, Name, Other))
                            throw new Exception($"Incorrect bound name at {size} {weight} {blur} {scale}");
                        async Task<bool> SelectBound(Frame f, Reading reading)
                        {
                            var rows = await PopupReader.Read(f, menu, Name, _ => reading,
                                (_, _) => Task.FromResult<string?>(null), default,
                                reread: (r, pad) => reader.Read(f, r, pad), binding: bindingMatrix, allowSingleOption: true);
                            if (ReferenceEquals(f, tile) && size == 11 && weight == "Bold" && blur == .8 && scale == .88)
                                check(rows.Single() is { WholeRowConfirmed: true, VisualReading: "抱娃的渔民姐妇", Name: Name } &&
                                    PopupSearch.Choice(Name, rows, out _) == 0,
                                    "v0.3.2 missed 11px 姐/媳 candidate now confirmed by two complete OCR reads");
                            return PopupSearch.Choice(Name, rows, out _) == 0;
                        }
                        var raw = reader.Read(tile, tile.Area);
                        if (await SelectBound(tile, raw)) boundPicks++;
                        if (await SelectBound(other, reader.Read(other, other.Area))) boundFalse++;
                        bool picked = await Picks(tile, raw);
                        if (raw.Text != Name) { errors++; if (picked) recovered++; }
                        if (picked) correct++; else Console.WriteLine($"Miss {size} {weight} {blur} {scale} {raw.Text} {prompt != null}");
                        if (await Picks(other, reader.Read(other, other.Area))) falseClicks++;
                        if (!await Picks(other, new Reading(Other, .99))) rejected++;
                        else throw new Exception($"False substitution at {size} {weight} {blur} {scale}");
                    }
        Console.WriteLine($"Matrix: {errors} raw errors, {recovered} recovered, {correct} picked, {rejected} different labels rejected");
        check(boundCrossScale >= 128, $"bound glyph templates correct {boundCrossScale}/144 across blur and scale, no wrong substitutions");
        check(boundFalse == 0, $"bound OCR and rereads reject real differences, {boundFalse}/144 false clicks");
        check(boundPicks >= 132, $"bound OCR and rereads recover {boundPicks}/144 originals");
        check(falseClicks == 0, "144 real OCR negatives with a genuine character change");
        check(rejected == 144, "144 different single-character labels never promoted by spelling");
        check(correct == 144, "144 scaled, compressed, blurred labels with real model");
        check(example != null, "capture pre-click name at browser range");
        using var fixture = Open("fisher");
        var scene = new Frame(320, 240, new byte[320 * 240]);
        fixture.ReadExactly(scene.Gray);
        var menu2 = scene.OpenedMenu(new(160, 180), new Frame(320, 240, new byte[320 * 240]), 666, out _)!;
        check(menu2.Rows.Length == 2, "detect both original and winter rows");
        Task<Candidate[]> Read(PromptGlyphs? prompt, string? first = null, string? browser = null,
            string? fallback = null, string target = Name) =>
            PopupReader.Read(scene, menu2, target,
                r => first == null ? reader.Read(scene, r) : new Reading(r == menu2.Rows[0] ? first : Winter, .99),
                (_, _) => Task.FromResult(fallback), default, (r, _) => r == menu2.Rows[0] ? browser : null, prompt);
        int Pick(Candidate[] rows) => PopupSearch.Choice(Name, rows, out _);
        var model = await Read(example);
        Console.WriteLine($"Fisher: {model[0].VisualReading ?? model[0].Name} / {model[1].Name}");
        check(Pick(model) == 0 && model[1].Name == Winter, "real OCR and pixels choose original over winter");
        var fixedRows = await Read(example, Other);
        check(Pick(fixedRows) == 0 && fixedRows[0].VisualReading == Other, "high confidence OCR substitution with matching pixels");
        check(Pick([fixedRows[1], fixedRows[0]]) == 1, "winter first, original second");
        check(Pick([fixedRows[0], fixedRows[0]]) < 0 && Pick([fixedRows[0], new(Name, new(0, 0))]) < 0,
            "corrected duplicate and later literal duplicate both veto selection");
        check(Pick(await Read(example, Name[1..])) == 0, "one missing OCR glyph with all seven cells verified");
        check(Pick(await Read(example, Other, fallback: "抱娃的渔民娘子")) == 0,
            "a second OCR reader cannot hide a visually verified substitution");
        check(Pick(await Read(example, Other, browser: Other)) < 0, "two conflicting browser strings veto image recovery");
        check(Pick(await Read(example, Name, browser: Winter)) < 0, "browser outfit vetoes exact OCR");
        check(Pick(await Read(example, Other, browser: Name.Insert(2, "\u2060\u200E"))) == 0, "ignore browser formatting marks");
        foreach (string wrong in new[] { Name + "…", Name + "_", Name + "1", Winter, "抱娃的渔民娘子", Name.Insert(2, " ") })
            check(Pick(await Read(example, wrong)) < 0, $"never rewrite {wrong}");
        var promptError = Prompt(source!, 14, Other, false);
        var reversed = await Read(promptError, Name, browser: Name, target: Other);
        check(PopupSearch.Choice(Other, reversed, out _) == 0 && reversed[0].VisualReading == Name,
            "OCR error on the prompt side with browser-supplied candidate");
        var noProof = await Read(null, Other);
        check(Pick(noProof) < 0, "no crop means no guessing");
        async Task<MenuResult> Poll(Func<long, Candidate[]> sample)
        {
            long now = 0;
            return await PopupSearch.Wait(Name, () => Task.FromResult<Candidate[]?>(sample(now)), default,
                () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        }
        check((await Poll(_ => noProof)).Reason?.Contains("第 1 行第 6 字不同") == true, "log differing row and character");
        check((await Poll(t => t < 1500 ? fixedRows : [.. fixedRows, new(Name, new(1, 1))])).Candidates.Length == 0,
            "late duplicate cancels pending image match");
        check(Pick((await Poll(t => t < 1800 ? [fixedRows[1]] : fixedRows)).Candidates) == 0,
            "original loads after winter and remains stable");
    }
}
