using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class RemainingTests
{
    static GZipStream Open(string name) => new(File.OpenRead(Path.Combine(
        AppContext.BaseDirectory, "fixtures", name + ".gray.gz")), CompressionMode.Decompress);

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        using var bands = Open("remaining");
        int strict = 0, recovered = 0, rejected = 0;
        foreach (int size in new[] { 12, 14, 16, 17, 18, 20, 21 })
            foreach (string weight in new[] { "Regular", "Bold" })
                for (int type = 0; type < 5; type++)
                {
                    int width = (int)Math.Round(47.5 * size);
                    var frame = new Frame(width, 120, new byte[width * 120]);
                    Array.Fill(frame.Gray, (byte)30);
                    for (int y = 0; y < 40; y++) bands.ReadExactly(frame.Gray, (40 + y) * width, 256);
                    // Linked chips on the lines immediately above and below.
                    foreach (int y in new[] { 18, 98 })
                        for (int j = -size / 2; j < size / 2; j++)
                        {
                            Array.Fill(frame.Gray, (byte)184, (y + j) * width + 10, size);
                            Array.Fill(frame.Gray, (byte)164, (y + j) * width + 14 + size, 3 * size);
                        }
                    var box = frame.Area;
                    var found = frame.LeadingMarkers(box, r => reader.Read(frame, r)).ToArray();
                    if (type != 0)
                    {
                        if (found.Length != 0) throw new Exception($"False @ shape {type} {size} {weight}");
                        rejected++;
                        continue;
                    }
                    if (frame.LeadingMarkers(box).Any()) strict++;
                    var targets = await MarkerResolver.Combine([], found, m =>
                        Task.FromResult(m.ConfirmedName ?? MarkerResolver.Local(m, box, pad => reader.Read(frame, m.Label, pad))), []);
                    if (targets is not [{ Name: "许清禾" } hit] || Math.Abs(hit.Caret.X - (10 + 4 * size)) > 2 ||
                        Math.Abs(hit.Caret.Y - 59) > 3 || Math.Abs(frame.PopupAnchor(hit, box).X - 10) > 3)
                        throw new Exception($"Wrong remaining marker {size} {weight}: {string.Join(", ", targets.Select(t => t.Name))}");
                    recovered++;
                    if (size == 18 && weight == "Regular")
                    {
                        check(!frame.LeadingMarkers(box, _ => new("许清禾", .99)).Any(), "borderline @ requires literal sign");
                        check(!frame.LeadingMarkers(box, _ => new("@许清禾", .50)).Any(), "uncertain OCR cannot rescue borderline shape");
                        check(!hit.BrowserText && hit.AtX != null, "rescued marker keeps its own @ coordinate and source");
                    }
                }
        Console.WriteLine($"Remaining marker: {strict} -> {recovered}, rejected {rejected}");
        check(recovered == 14 && rejected == 56, "one remaining @许清禾 between chips plus four non-@ shapes");
        await Unreadable(reader, check);
        // Approved grayscale menu regions only. Surroundings are synthetic.
        foreach (var (second, wanted, count) in new[] { (2, "许曼妮", 4), (6, "心腹佣人", 1),
            (8, "林知夏", 4), (14, "庄园海选草坪", 1) })
        {
            using var menu = Open($"recorded{second}");
            int height = 36 + 52 * count;
            var scene = new Frame(300, height + 60, new byte[300 * (height + 60)]);
            for (int y = 0; y < height; y++) menu.ReadExactly(scene.Gray, (y + 20) * 300 + 30, 240);
            var popup = scene.OpenedMenu(new(150, height + 38), new Frame(300, scene.Height, new byte[scene.Gray.Length]), 666, out _);
            check(popup?.Rows.Length == count, $"public menu crop {second}s locates all rows");
            var rows = await PopupReader.Read(scene, popup!, wanted, r => reader.Read(scene, r),
                (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(scene, r, pad));
            check(PopupSearch.Choice(wanted, rows, out _) == 0 && popup!.Rows[0].Contains(rows[0].Center),
                $"public menu crop {second}s reads {wanted} and locates its click");
        }
    }

    static async Task Unreadable(LocalOcr reader, Action<bool, string> check)
    {
        const string name = "陆小满";
        using var file = Open("xiaoman");
        var frame = new Frame(320, 230, new byte[320 * 230]);
        for (int y = 0; y < 175; y++) file.ReadExactly(frame.Gray, (y + 4) * 320 + 18, 300);
        var popup = frame.OpenedMenu(new(168, 201), new Frame(320, 230, new byte[320 * 230]), 833, out _)!;
        var first = popup.Rows[0];
        Task<Candidate[]> Read(Reading raw, string? full = null, string second = "陆小满冬装") =>
            PopupReader.Read(frame, popup, name, r => r == first ? raw : new(second, .98),
                (_, _) => Task.FromResult<string?>(null), default, (r, _) => r == first ? full : null);
        int Pick(Candidate[] rows) => PopupSearch.Choice(name, rows, out _);
        var actual = await PopupReader.Read(frame, popup, name, r => reader.Read(frame, r),
            (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(frame, r, pad));
        check(Pick(actual) == 0, "real model selects 陆小满 in 125% popup");
        var verified = await Read(new("", 0));
        check(Pick(verified) == 0 && verified[0].VisualReading == "未读清" && first.Contains(verified[0].Center),
            "untranscribed but fully visible 陆小满 corroborated by winter");
        check(Pick(await Read(new("陆小满", .79))) == 0, "low confidence still requires matching pixels");
        check(Pick(await Read(new("", 0), "陆小蒲")) < 0, "conflicting accessible title");
        check(Pick(await Read(new("", 0), second: "陆小蒲冬装")) < 0, "no exact prefix evidence");
        check(Pick([.. verified, verified[0]]) < 0, "two corroborated original rows are ambiguous");
        for (int y = first.Top; y < first.Bottom; y++)
            Array.Fill(frame.Gray, (byte)55, y * frame.Width + first.X, first.Width);
        check(Pick(await Read(new("", 0))) < 0, "blank first row cannot use winter title");
    }
}
