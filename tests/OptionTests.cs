using System.Drawing;
using Assistant.Core;

static class OptionTests
{
    // Ink widths and row positions are independent of the injected OCR errors.
    private record Row(double Width, string First, string? Second = null, string? Third = null,
        double Confidence = .81, string? Title = null);

    public static async Task Run(Workflow workflow, Action<bool, string> check)
    {
        const string book = "蓝皮旧账本", actor = "叶海川", hall = "老屋堂屋";
        var pads = new List<int>();
        async Task<Candidate[]> Read(string target, Row[] labels, bool loose = true, bool bound = false, bool pattern = false)
        {
            pads.Clear();
            var frame = new Frame(240, labels.Length * 40, new byte[240 * labels.Length * 40]);
            var areas = Enumerable.Range(0, labels.Length).Select(i => new Rectangle(0, i * 40, 240, 40)).ToArray();
            foreach (var r in areas)
                for (int y = r.Y + 10; y < r.Y + 24; y++)
                    for (int x = 0; x < (int)(labels[r.Y / 40].Width * 14); x++)
                        frame.Gray[y * 240 + 4 + x] = pattern && (x + y) % 4 == 0 ? (byte)0 : (byte)245;
            int[] counts = new int[labels.Length];
            Reading Vote(Rectangle r, int? pad)
            {
                if (r.Width != 240) return new("", 0);
                int i = r.Top / 40;
                if (i == 0 && pad.HasValue) pads.Add(pad.Value);
                var label = labels[i];
                var text = counts[i]++ switch { 0 => label.First, 1 => label.Second ?? label.First, _ => label.Third ?? label.First };
                return new(text, text.Length == 0 ? 0 : label.Confidence);
            }
            return await PopupReader.Read(frame, new(frame.Area, areas), target, r => Vote(r, null),
                (_, _) => Task.FromResult<string?>(null), default, (r, _) => labels[r.Top / 40].Title,
                reread: (r, pad) => Vote(r, pad), binding: bound ? new(target, (_, _) => []) : null,
                allowSingleOption: loose);
        }
        int Pick(string target, Candidate[] rows) => PopupSearch.Choice(target, rows, out _);
        foreach (string text in new[] { "蓝皮L旧账本", "蓝皮I旧账本", "蓝皮1旧账本", "蓝皮账本", "蓝皮日账本", "蓝皮·旧账本" })
        {
            var rows = await Read(book, [new(5, text)]);
            check(Pick(book, rows) == 0 && (rows[0].VisualReading ?? rows[0].Name) == text && pads.Distinct().Count() == 2,
                $"single actual option with edit and two distinct retries {text}");
        }
        foreach (string name in new[] { "孙宝财", "王秀娥", "冯三猴" })
        {
            var rows = await Read(name, [new(3, "", name, name)]);
            check(Pick(name, rows) == 0 && pads.Count == 2 && rows[0].VisualReading == "未读清",
                $"two full reads rescue blank {name}");
        }
        check(Pick(book, await Read(book, [new(5, "完全不同", Confidence: .30)])) < 0 &&
            Pick(book, await Read(book, [new(5, "")])) < 0 &&
            Pick(book, await Read(book, [new(5, "", book, "")])) < 0, "30 percent, all empty or one usable vote cannot authorize a loose click");
        var sole = await Read(book, [new(5, "完全不同", Confidence: .31)]);
        check(Pick(book, sole) == 0 && Pick(book, await Read(book, [new(5, "完全不同")], false)) < 0,
            "sole selectable row above floor, with strict opt-out");
        check(Pick(book, await Read(book, [new(5, "完全不同")], bound: true)) < 0 &&
            Pick(book, await Read(book, [new(5, "完全不同", Title: "另一本书")])) < 0,
            "a binding or a different browser title vetoes sole-row guessing");
        check(Pick(book, await Read(book, [new(5, "完全不同"), new(3, "")])) < 0,
            "one readable row out of two is not a sole option");
        foreach (string text in new[] { "蓝皮1旧账本", "蓝皮旧本", "蓝皮账本", "蓝皮旧账" })
        {
            var corrected = await Read(book, [new(5, text), new(7, book + "封面")]);
            check(Pick(book, corrected) == 0, $"unique indel among other options {text}");
        }
        check(Pick(book, await Read(book, [new(5, "蓝皮账本"), new(5, "蓝皮L旧账本")])) < 0,
            "two one-edit options are ambiguous");
        check(Pick(book, await Read(book, [new(5, "蓝皮L旧账本"), new(5, book, Confidence: .99)])) == 1,
            "literal beats a one-edit alternative");
        Row[] actors = [new(3, "川", actor, actor), new(3.55, "川1"),
            new(5.5, actor + "新郎"), new(5.5, actor + "_进城")];
        var recovered = await Read(actor, actors);
        check(Pick(actor, recovered) == 0 && recovered[0].Center.Y < 40 && recovered[1].Name != actor,
            "recover truncated first label without selecting the numbered row");
        var fragment = await Read(actor, [new(3, "川", Confidence: .99), actors[1],
            new(5.5, actor + "新郎", Confidence: .99), actors[3]], pattern: true);
        check(Pick(actor, fragment) == 0, "truncated high-confidence reading corroborated by outfit pixels");
        check(Pick(actor, await Read(actor, [new(3.5, actor + "1"), actors[2]])) < 0,
            "numbered sibling is not an extra OCR digit");
        foreach (var suffix in new[] { "智能超清4k", "智能超清 4K", "_智能超清 4k", " 智能超清4K" })
        {
            var row = await Read(hall, [new(9, hall + suffix, Confidence: .99)], false);
            check(Pick(hall, row) == 0 && row[0].Name == hall + suffix && References.Unique(hall, [hall + suffix, hall]) == 1,
                $"complete 4K suffix with optional divider {suffix}");
        }
        var weakExport = await Read(hall, [new(9, hall + "智能超清4k")], false);
        check(Pick(hall, weakExport) == 0 && weakExport[0].Name != hall, "two moderate 4K votes preserve the actual export");
        check(PopupSearch.Describe(await Read(book, [new(5, "")])).Contains("三次识别"), "failed retries remain visible");
        check(References.Unique(hall, [hall + "智能超清4k", hall + "_智能超清 4K"]) < 0 &&
            References.Unique(hall, [hall + "智能超清8K", hall + "智能超清4K夜景", hall + "夜景智能超清4k"]) < 0,
            "multiple exports and other suffixes do not authorize a 4K match");
        long now = 0;
        async Task<Candidate[]> Poll(Func<long, Candidate[]> sample)
        {
            now = 0;
            return (await PopupSearch.Wait(book, () => Task.FromResult<Candidate[]?>(sample(now)), default,
                () => now, (ms, _) => { now += ms; return Task.CompletedTask; })).Candidates;
        }
        Candidate[] many = [new("不同", default), new("其他", default)];
        check(Pick(book, await Poll(_ => sole)) == 0 && now == 3000, "sole fallback waits for list to finish loading");
        check((await Poll(t => t < 2700 ? sole : many)).Length == 0 &&
            (await Poll(t => t < 300 ? many : sole)).Length == 0, "changing row count cancels the single-option shortcut");
        var ignored = await Read(book, [new(5, "完全不同", "上段尾帧", "完全不同")]);
        var canvas = new FakeCanvas(book) { OverrideMenu = _ => ignored };
        await new Runner(workflow with { Ignore = ["上段尾帧"] }, canvas, _ => { }, default).Run();
        check(canvas.Picked.Count == 0 && canvas.Dismissed == 1, "second OCR reading cannot restore an ignored name");
    }
}
