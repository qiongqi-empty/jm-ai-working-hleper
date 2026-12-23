using System.Drawing;
using Assistant.Core;

static class NearestTests
{
    public static async Task Run(Action<bool, string> check)
    {
        const string wanted = "抱娃的渔民媳妇";
        var near = new Reading("抱娃的渔民娘妇", .74) { Alternatives = "     媳 " };
        var exact = new Reading(wanted, .99);
        async Task<Candidate[]> Read(string target, Reading[] items, string? full = null)
        {
            var frame = new Frame(240, 40 * items.Length, new byte[240 * 40 * items.Length]);
            var areas = new List<Rectangle>();
            for (int i = 0; i < items.Length; i++)
            {
                areas.Add(new(0, i * 40, 240, 40));
                for (int y = 10; y < 24; y++)
                    Array.Fill(frame.Gray, (byte)244, (i * 40 + y) * 240 + 4, items[i].Text.Length * 14);
            }
            return await PopupReader.Read(frame, new(frame.Area, areas.ToArray()), target, r => items[r.Y / 40],
                (_, _) => Task.FromResult<string?>(null), default, (_, _) => full);
        }
        int Pick(Candidate[] rows) => PopupSearch.Choice(wanted, rows, out _);
        var only = await Read(wanted, [near]);
        check(Pick(only) == 0 && only[0].Nearest && only[0].VisualReading == near.Text, "one plausible result at 74 percent");
        check(Pick(await Read(wanted, [near with { Confidence = .699 }])) < 0, "below the review floor");
        check(Pick(await Read(wanted, [near with { Alternatives = "    媳  " }])) < 0, "wrong position in alternative spelling");
        check(Pick(await Read(wanted, [near with { Alternatives = "" }])) < 0, "no alternative character, no guessing");
        check(Pick(await Read(wanted, [near], near.Text)) < 0, "browser name outranks character evidence");
        check(Pick(await Read(wanted, [new(wanted + "冬装", .99), near])) == 1, "unique closest after a costume");
        check(Pick(await Read(wanted, [near, exact])) == 1, "exact wins despite an earlier near result");
        check(Pick(await Read(wanted, [near, near with { Confidence = .99 }])) < 0, "confidence cannot break a tie");
        check(Pick(await Read(wanted, [near, new("抱娃的渔民姐妇", .99)])) < 0, "another one-character neighbor");
        check(Pick(await Read(wanted, [near, new("", 0)])) < 0, "unreadable neighbor blocks inference");
        check(Pick(await Read(wanted, [near, new("抱娃的渔民…", .99)])) < 0, "clipped neighbor blocks inference");
        foreach (string target in new[] { "小江", "林知夏", "林知夏·冬装" })
        {
            var rows = await Read(target, [new(target, .70)]);
            check(rows[0].Nearest && PopupSearch.Choice(target, rows, out _) == 0, $"low-confidence complete label {target}");
        }
        foreach (var (name, text, alternate) in new[] { ("林师傅", "陈师傅", "林  "), ("小江", "小汪", " 江"),
            ("助理甲", "助理乙", "  甲"), ("林知夏·冬装", "林知夏·夏装", "    冬 "), ("场景1", "场景2", "  1"),
            ("林知夏", "林之霞", " 知夏") })
            check(PopupSearch.Choice(name, await Read(name, [new(text, .75) { Alternatives = alternate }]), out _) < 0,
                $"do not merge {name} with {text}");
        long clock = 0;
        async Task<Candidate[]> Poll(Func<long, Candidate[]> sample, int seconds = 3)
        {
            clock = 0;
            var result = await PopupSearch.Wait(wanted, () => Task.FromResult<Candidate[]?>(sample(clock)),
                default, () => clock, (ms, _) => { clock += ms; return Task.CompletedTask; }, seconds);
            return result.Candidates;
        }
        check(Pick(await Poll(_ => only)) == 0 && clock == 3000, "nearest result waits the full configured interval");
        var late = await Read(wanted, [near, exact]);
        check(Pick(await Poll(t => t < 2760 ? only : late)) == 1, "late exact at 2.76 seconds wins");
        var tie = await Read(wanted, [near, near]);
        check((await Poll(t => t < 2760 ? only : tie)).Length == 0, "late tie cancels nearest match");
        check((await Poll(_ => only, 1)).Length == 0, "one-second mode preserves exact-only behavior");
    }
}
