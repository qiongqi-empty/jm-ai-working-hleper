using System.Drawing;
using System.IO.Compression;
using Assistant;
using Assistant.Core;

static class SeparatorTests
{
    const string Name = "许清禾·冬装", Hyphen = "许清禾-冬装";
    static int Pick(Candidate[] rows) => PopupSearch.Choice(Name, rows, out _);

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        string[] dividers = ["", "·", "•", "・", "‧", "∙", "⋅", ".", "．", "。", ",", "，",
            "-", "‐", "‑", "‒", "–", "—", "―", "−", "－", "﹣", "_", "＿"];
        int pairs = 0;
        foreach (var actor in new[] { "许清禾", "老孙", "抱娃的渔民媳妇" })
        foreach (var a in dividers)
        foreach (var b in dividers)
        {
            if (a == b) continue;
            string target = actor + a + "冬装", candidate = actor + b + "冬装";
            if (References.Unique(target, [actor, candidate]) != 1 ||
                References.Unique(target, [candidate, target]) != 1 ||
                References.Unique(target, [candidate, candidate]) >= 0 ||
                References.Unique(target, [actor, actor + b + "夏装", candidate + "2", actor + b + "冬…"]) >= 0)
                throw new Exception($"Bad divider ranking {target}/{candidate}");
            pairs++;
        }
        check(pairs == 1656, "1656 ordered separator pairs, exact priority, duplicates, other outfits and numbers");
        foreach (string wrong in new[] { "许清禾一冬装", "许清禾--冬装", "许清禾-冬装…", "许·清禾冬装",
            "许清禾/冬装", "许清禾+冬装", "许清禾-冬", "许晴禾-冬装", "许清禾-冬装_副本", "许清禾冬装-" })
            check(References.Unique(Name, [wrong]) < 0, $"no text-only guess for {wrong}");
        check(References.Unique("场景1-2", ["场景12", "场景1.2"]) < 0 &&
            References.Unique("甲·乙-丙", ["甲-乙_丙"]) < 0, "numeric ranges and multiple substitutions stay distinct");
        check(References.Unique("许清禾", ["许清禾-智能超清4K"]) == 0 &&
            References.Unique("许清禾", ["许清禾-智能超清4K", "许清禾_智能超清 4k"]) < 0,
            "full export with a misread separator still requires a unique match");
        var tile = new Frame(370, 160, new byte[370 * 160]);
        using var stream = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory,
            "fixtures", "separator.gray.gz")), CompressionMode.Decompress);
        for (int y = 0; y < 110; y++) stream.ReadExactly(tile.Gray.AsSpan((y + 5) * 370 + 35, 300));
        var popup = tile.OpenedMenu(new(185, 137), new Frame(370, 160, new byte[370 * 160]), 855, out _)!;
        Task<Candidate[]> Read(Reading? result = null, string? full = null) =>
            PopupReader.Read(tile, popup, Name, r => result ?? reader.Read(tile, r),
                (_, _) => Task.FromResult<string?>(null), default, (_, _) => full,
                reread: (r, pad) => reader.Read(tile, r, pad));
        var rows = await Read();
        check(Pick(rows) == 0 && new Rectangle(100, 67, 108, 27).Contains(rows[0].Center),
            "real model and reconstructed 125% highlighted 许清禾 menu");
        var hyphen = await Read(new(Hyphen, .70));
        check(Pick(hyphen) == 0 && hyphen[0].Name == Hyphen && Pick(await Read(new(Hyphen, .69))) < 0,
            "separator confidence boundary and original reading retained");
        check(Pick(await Read(new(Hyphen, .99), "许清禾-夏装")) < 0, "a different browser title vetoes inferred separator");
        check(Pick([hyphen[0], new("", new(0, 50), true)]) < 0, "unreadable neighbor blocks a unique separator match");
        check(Pick([hyphen[0], new("许清禾·冬…", new(0, 50))]) < 0 &&
            Pick([hyphen[0], new("许清禾·夏…", new(0, 50))]) == 0, "only a plausible hidden duplicate blocks selection");
        long now = 0;
        async Task<MenuResult> Poll(string? late)
        {
            now = 0;
            return await PopupSearch.Wait(Name, () => Task.FromResult<Candidate[]?>(now < 2760 || late == null
                ? hyphen : [hyphen[0], new(late, new(100, 120))]), default, () => now,
                (ms, _) => { now += ms; return Task.CompletedTask; });
        }
        check(Pick((await Poll(null)).Candidates) == 0 && now == 3000, "unique symbol variant at deadline");
        check(Pick((await Poll(Name)).Candidates) == 1, "literal row loaded after 2.76 seconds wins");
        var tie = await Poll("许清禾_冬装");
        check(tie.Candidates.Length == 0 && tie.Reason!.Contains("分隔符"), "late second variant blocks selection");
        using var mini = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory,
            "fixtures", "separatorRows.gray.gz")), CompressionMode.Decompress);
        string[] samples = (from sep in "·-_.—•一" select $"12 Regular 许清禾{sep}冬装 0.5").ToArray();
        await Evaluate(reader, mini, samples, 6, 1);
        check(true, "blurred 12px prompt, six separator variants and real numeral");
        var batch = new FakeCanvas(Hyphen, Name);
        await new Runner(Library.BuiltIn(), batch, _ => { }, default).Run();
        check(batch.Picked.SequenceEqual([Hyphen]) && batch.Dismissed == 1, "cannot borrow a batch sibling's hyphenated asset");
        foreach (bool stale in new[] { false, true })
        {
            var canvas = new ChangingMarker(stale);
            string summary = await new Runner(Library.BuiltIn(), canvas, _ => { }, default).Run();
            check(canvas.Clicks == 1 && summary.Contains(stale ? "已引用 0 项" : "已引用 1 项"),
                $"rescan separator drift before and after click, stale={stale}");
        }
    }

    sealed class ChangingMarker(bool stale) : ICanvas
    {
        int scans;
        public int Clicks;
        public Task<Target[]> Scan(string[] ignore) => Task.FromResult<Target[]>(Clicks > 0 && !stale
            ? [] : [new(scans++ == 0 ? Name : Hyphen, new(8, 8))]);
        public Task<MenuResult> Open(Target item, int timeoutSeconds) =>
            Task.FromResult(new MenuResult([new(Hyphen, new(10, 10))]));
        public Task<bool> Choose(Candidate item) { Clicks++; return Task.FromResult(true); }
        public Task Dismiss() => Task.CompletedTask;
    }

    public static async Task Sweep(string folder)
    {
        using var reader = new LocalOcr();
        using var data = File.OpenRead(Path.Combine(folder, "tiles"));
        await Evaluate(reader, data, File.ReadLines(Path.Combine(folder, "names")), 480, 80);
    }

    static async Task Evaluate(LocalOcr reader, Stream data, IEnumerable<string> lines, int positives, int negatives)
    {
        int found = 0, selected = 0, both = 0, total = 0, rejected = 0;
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            int size = int.Parse(parts[0]), w = (int)Math.Round(47.5 * size);
            string label = parts[2], target = label[..^3] + "·冬装";
            var image = new Frame(w, 120, new byte[w * 120]);
            data.ReadExactly(image.Gray);
            var editor = new Rectangle(0, 0, w, 60);
            var marker = image.LeadingMarkers(editor, r => reader.Read(image, r)).SingleOrDefault();
            string? text = marker == null ? null : image.ReadMarkerName(marker, editor, pad => reader.Read(image, marker.Label, pad));
            var popup = new Popup(new(0, 60, (int)Math.Round(size * 240.0 / 14), 60), [new(0, 60, 240, 60)]);
            var rows = await PopupReader.Read(image, popup, target, r => reader.Read(image, r),
                (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(image, r, pad));
            bool scan = text != null && References.Rank(target, text) >= References.SeparatorMatch;
            bool pick = PopupSearch.Choice(target, rows, out _) == 0;
            if (label[^3] == '一')
            {
                if (scan || pick) throw new Exception($"Real numeral confused with separator: {line}");
                rejected++;
                continue;
            }
            total++;
            if (scan) found++;
            if (pick) selected++;
            if (scan && pick) both++;
            else Console.WriteLine($"Miss {line}, prompt={text}, candidate={rows[0].Name}");
        }
        Console.WriteLine($"Prompt {found}, candidate {selected}, both {both}/{total}, rejected numeral {rejected}");
        if (total != positives || rejected != negatives || both != total) throw new Exception("Separator regression");
    }
}
