using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

// Compare the real selector with diagnostic cutoffs. A normalized edit distance is NOT a selection rule.
static class ThresholdStudy
{
    private static double Similarity(string wanted, string observed)
    {
        int[] costs = Enumerable.Range(0, observed.Length + 1).ToArray();
        for (int i = 1; i <= wanted.Length; i++)
        {
            int diagonal = costs[0];
            costs[0] = i;
            for (int j = 1; j <= observed.Length; j++)
            {
                int old = costs[j];
                costs[j] = Math.Min(Math.Min(old, costs[j - 1]) + 1,
                    diagonal + (wanted[i - 1] == observed[j - 1] ? 0 : 1));
                diagonal = old;
            }
        }
        return 1 - (double)costs[^1] / Math.Max(wanted.Length, observed.Length);
    }

    public static async Task Run()
    {
        using var reader = new LocalOcr();
        int clearMisses = 0, looseHits = 0, looseOther = 0;
        var results = new List<(bool Original, bool Exact, double Confidence, double Similarity, bool Selected)>();
        static GZipStream Open(string name) => new(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", name + ".gray.gz")), CompressionMode.Decompress);
        async Task Sample(Stream stream, Size size, int font, string name, bool original)
        {
            var frame = new Frame(size.Width, size.Height, new byte[size.Width * size.Height]);
            stream.ReadExactly(frame.Gray);
            var read = reader.Read(frame, frame.Area);
            var popup = new Popup(new(0, 0, (int)Math.Round(font * 240 / 14.0), 88), [frame.Area]);
            var rows = await PopupReader.Read(frame, popup, name, _ => read,
                (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(frame, r, pad));
            var loose = await PopupReader.Read(frame, popup, name, _ => read,
                (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(frame, r, pad),
                allowSingleOption: true);
            if (PopupSearch.Choice(name, loose, out _) == 0)
            {
                if (original) looseHits++;
                else looseOther++;
            }
            bool selected = PopupSearch.Choice(name, rows, out _) == 0;
            if (original != selected)
            {
                if (original && (size.Width == 200 || font >= 14)) clearMisses++;
                Console.WriteLine($"Sample {results.Count} {font}px expected={original} target={name} read={read.Text} confidence={read.Confidence:F3} selected={selected}");
            }
            results.Add((original, read.Text == name, read.Confidence, Similarity(name, read.Text), selected));
        }

        using var strips = Open("omissions");
        foreach (int font in new[] { 12, 14, 17, 18 })
            for (int weight = 0; weight < 2; weight++)
                foreach (string name in new[] { "老孙家婶子", "抱娃的渔民媳妇", "林知夏", "张未明", "大壮哥", "县城国营大饭店" })
                    for (int i = 0; i < 8; i++)
                        await Sample(strips, new(200, 36), font, name, i < 2);
        using var noisy = Open("glyphs");
        for (int font = 11; font <= 16; font++)
            for (int i = 0; i < 48; i++)
                await Sample(noisy, new(128, 32), font, "抱娃的渔民媳妇", i % 2 == 0);

        Console.WriteLine("rule,originals_selected,other_assets_selected");
        foreach (double cutoff in new[] { 1, .95, .90, .85, .82, .80 })
        {
            var exact = results.Where(r => r.Exact && r.Confidence >= cutoff);
            var similar = results.Where(r => r.Similarity >= cutoff);
            Console.WriteLine($"exact+confidence {cutoff:F2},{exact.Count(r => r.Original)},{exact.Count(r => !r.Original)}");
            Console.WriteLine($"similarity {cutoff:F2},{similar.Count(r => r.Original)},{similar.Count(r => !r.Original)}");
        }
        Console.WriteLine($"single row,{results.Count(r => r.Selected && r.Original)},{results.Count(r => r.Selected && !r.Original)}");
        Console.WriteLine($"loose single row without title or glyph reference,{looseHits},{looseOther}");
        if (looseHits < results.Count(r => r.Selected && r.Original))
            throw new Exception("Relaxed matching lost strict originals");
        if (results.Count != 672 || results.Count(r => r.Original) != 240 || results.Any(r => r.Selected && !r.Original))
            throw new Exception("Unexpected sample count or incorrect single-row selection");
        if (clearMisses > 0 || results.Count(r => r.Selected && r.Original) < 222)
            throw new Exception($"Single-row recognition regressed. Missed {clearMisses} clear or larger originals.");
    }
}
