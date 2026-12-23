using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class ReviewTests
{
    const string Target = "抱娃的渔民媳妇", Misread = "抱娃的渔民娘妇";

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        using var stream = new GZipStream(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", "fisherPairs.gray.gz")), CompressionMode.Decompress);
        var tile = new Frame(238, 40, new byte[238 * 40]);
        int selected = 0, rawHits = 0, wrong = 0, recovered = 0;
        // Remove the sibling and prompt. Use actual model output on both
        // the requested name and a truly different rendering.
        for (int i = 0; i < 72; i++)
        {
            stream.ReadExactly(tile.Gray);
            if (i % 3 == 1) continue;
            var raw = reader.Read(tile, tile.Area);
            var rows = await PopupReader.Read(tile, new(new(0, 0, 206, 48), [tile.Area]), Target,
                _ => raw, (_, _) => Task.FromResult<string?>(null), default,
                reread: (r, pad) => reader.Read(tile, r, pad));
            if (i % 3 == 0 && raw.Text == Target) rawHits++;
            if (PopupSearch.Choice(Target, rows, out _) != 0) continue;
            if (i % 3 != 0) wrong++;
            else
            {
                selected++;
                if (rows[0].VisualReading == Misread) recovered++;
            }
        }
        check(selected > rawHits && recovered > 0 && wrong == 0,
            $"single 12px real OCR {rawHits} -> {selected}/24, true near names selected {wrong}/24");

        // A fake reader reports the actual crop requested by the algorithm.
        async Task<Candidate[]> Read(string name, string original, string? full = null,
            string? conflict = null, bool failPart = false, bool blankFirst = false, string? windows = null)
        {
            var frame = new Frame(240, 40, new byte[240 * 40]);
            for (int y = 10; y < 24; y++)
                Array.Fill(frame.Gray, (byte)244, y * 240 + 4, name.Length * 14);
            int reads = 0;
            return await PopupReader.Read(frame, new(frame.Area, [frame.Area]), name, _ => new(original, .999),
                (_, _) => Task.FromResult(windows), default, (_, _) => full, reread: (r, _) =>
                {
                    if (r.Width < 240)
                        return new(failPart ? "冲突" : name.Substring((r.Left - 4) / 14, r.Width / 14), .99);
                    reads++;
                    if (reads == 1 && blankFirst) return new("", 0);
                    return new(reads == 2 ? conflict ?? name : name, .99);
                });
        }
        int Pick(Candidate[] rows) => PopupSearch.Choice(Target, rows, out _);
        var success = await Read(Target, Misread, blankFirst: true);
        check(Pick(success) == 0 && success[0].VisualReading == Misread, "known pair may retry a blank margin");
        check(Pick(await Read(Target, Misread, full: Misread)) < 0, "browser title vetoes OCR votes");
        check(Pick(await Read(Target, Misread, conflict: Misread)) < 0, "one contradicting margin vetoes recovery");
        check(Pick(await Read(Target, Misread, failPart: true, windows: Target)) < 0, "local crop vetoes Windows guess");
        check(Pick([success[0], success[0]]) < 0 && Pick([success[0], new("", new(0, 0), true)]) < 0,
            "ambiguous or unreadable siblings block recovery");
        int positions = 0;
        for (int n = 3; n <= 12; n++)
        {
            string name = "林知夏慈善晚宴高定礼服图"[..n];
            for (int i = 0; i < name.Length; i++)
            {
                string other = name.Remove(i, 1).Insert(i, "误");
                if (PopupSearch.Choice(name, await Read(name, other), out _) != 0 ||
                    PopupSearch.Choice(name, await Read(name, other, failPart: true), out _) >= 0)
                    throw new Exception($"Wrong crop for length {n}, index {i}");
                positions++;
            }
        }
        check(positions == 75, "every position of a 3 to 12 character label requires the correct local crop");
        foreach (char separator in "·-_")
        {
            string name = "林知夏" + separator + "蓝色长裙";
            var rows = await Read(name, "林如夏" + separator + "蓝色长群");
            check(PopupSearch.Choice(name, rows, out _) == 0 && rows[0].VisualReading != null,
                $"one confirmed substitution per segment {separator}");
        }
        foreach (var (name, other) in new[] {
            ("小张", "小李"), ("林知夏·冬装", "林知夏·夏装"), ("林知夏-礼服", "林知夏·礼服"),
            ("林知夏", "林如霞"), ("林知夏1", "林知夏2"), ("林知夏", "林知夏…"),
            ("林知夏·冬装", "林如夏冬装"), ("林知夏-礼服", "林知夏-礼…") })
            check(PopupSearch.Choice(name, await Read(name, other), out _) < 0, $"no spelling inference {name} vs {other}");
        check(PopupSearch.Choice("林知夏", await Read("林知夏", "林如夏", blankFirst: true), out _) < 0,
            "unlisted substitution needs both normal margins");
    }
}
