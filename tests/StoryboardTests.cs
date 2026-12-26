using System.Drawing;
using System.IO.Compression;
using Assistant;
using Assistant.Core;

static class StoryboardTests
{
    // Optional private corpus. Never extract files or print the script or names.
    public static void CheckArchive(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var project = StoryProject.Load(path);
        var ignore = Library.BuiltIn().Ignore;
        int docs = 0, blocks = 0, ignored = 0, total = 0, dotted = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in archive.Entries.Where(f => f.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
        {
            docs++;
            using var reader = new StreamReader(file.Open());
            var text = reader.ReadToEnd();
            bool inside = false, textBlock = false;
            var expected = new List<string>();
            foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    if (!inside)
                    {
                        textBlock = line.Trim().Equals("```text", StringComparison.OrdinalIgnoreCase);
                        if (textBlock) blocks++;
                    }
                    inside = !inside;
                    continue;
                }
                if (!inside || !textBlock || !line.StartsWith('@')) continue;
                int end = line.IndexOf('：');
                if (end < 2) continue;
                var name = line[1..end];
                if (ignore.Contains(name)) { ignored++; continue; }
                expected.Add(name);
                names.Add(name);
                if (name.Contains('·')) dotted++;
            }
            var actual = project.Shots.Where(s => s.Source == file.FullName.Replace('\\', '/'))
                .SelectMany(shot => shot.ReferenceNames(ignore));
            if (inside || !actual.SequenceEqual(expected))
                throw new InvalidDataException($"Mismatch between headings, notes and markers in document {docs}");
            total += expected.Count;
        }
        if (project.Shots.Count != blocks || project.Shots.GroupBy(s => s.Key).Any(g => g.Count() > 1) ||
            !names.SetEquals(project.Audit(project.Shots, ignore).Select(match => match.Name)))
            throw new Exception($"Project import mismatch: {project.Shots.Count} out of {blocks} blocks, {project.Warnings.Count} warnings");
        if (total == 0) throw new InvalidDataException("No storyboard markers found");
        int conflicts = 0, nearPairs = 0;
        foreach (var name in names)
        {
            string[] others = names.Where(n => n != name).ToArray();
            nearPairs += others.Count(n => string.CompareOrdinal(n, name) < 0 && name.Length == n.Length &&
                name.Zip(n).Count(pair => pair.First != pair.Second) == 1);
            if (References.Unique(name, others) >= 0) conflicts++;
            if (References.Unique(name, [.. others, name]) != others.Length)
                throw new Exception("Exact match lost priority");
            if (name.Contains('·') && References.Unique(name, [name.Replace("·", "")]) != 0)
                throw new Exception("Missing dot was not recovered");
        }
        Console.WriteLine($"Documents {docs}, blocks {blocks}, markers {total}, ignored {ignored}, " +
            $"names {names.Count}, dotted {dotted}, one-character pairs {nearPairs}, other-name matches {conflicts}");
        if (conflicts > 0) throw new Exception("Potential name collisions");
    }

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        const string name = "陆沉舟·冬装", plain = "陆沉舟冬装";
        check(!References.Parse("* **每段 `@` 上限**：9", []).Any(), "skip Markdown mention notation");
        check(References.Parse("说明\n@陆沉舟·冬装：锁定\n@上段尾帧：参考", ["上段尾帧"])
            .Single().Name == name, "preserve literal dot on the prompt");
        foreach (var person in new[] { "陆沉舟", "许清禾", "老孙", "抱娃的渔民媳妇" })
        {
            var literal = person + "·冬装";
            var compact = person + "冬装";
            check(References.Unique(literal, [person, compact]) == 1 &&
                References.Unique(compact, [literal, person]) == 0 &&
                References.Unique(literal, [compact, literal]) == 1 &&
                References.Unique(literal, [compact, compact]) < 0 &&
                References.Unique(person, [literal, compact]) < 0, $"interpunct and exact priority for {person}");
        }
        check(References.Unique(name, ["陆沉舟", "陆沉舟-冬装", "陆沉舟_冬装", "陆沉舟冬装2",
            "陆沉舟夏装", "陆·沉舟冬装", "陆沉舟冬…"]) < 0, "hyphen and underscore variants tie, unrelated suffixes cannot win");
        check(References.Unique("甲·乙·丙", ["甲乙丙"]) < 0, "do not discard multiple dots");
        var row = new Candidate(plain, new(12, 25));
        check(PopupSearch.Choice(name, [row, new("", new(12, 65), true)], out _) < 0, "unknown sibling blocks dot inference");
        async Task<int> Pick(Func<long, Candidate[]> sample)
        {
            long now = 0;
            var result = await PopupSearch.Wait(name, () => Task.FromResult<Candidate[]?>(sample(now)), default,
                () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
            return PopupSearch.Choice(name, result.Candidates, out _);
        }
        check(await Pick(_ => [row]) == 0, "v0.2.6 one row with a missing interpunct");
        check(await Pick(ms => ms < 1700 ? [row] : [row, new(name, new(12, 65))]) == 1, "late exact beats no-dot row");
        check(await Pick(ms => ms < 1700 ? [row] : [row, row with { Center = new(12, 65) }]) < 0,
            "late duplicate dotless rows remain ambiguous");

        var markerBox = new Marker(new Rectangle(8, 0, 48, 12), new(56, 6));
        string? Recover(string vote) => MarkerResolver.Local(markerBox, new(0, 0, 570, 50), pad =>
            pad switch { null => new("帮工子", .99), 5 => new(vote, .83), _ => new("帮工婶子", .81) });
        check(Recover("帮工婶子") == "帮工婶子" && Recover("帮工嫂子") == null,
            "weak missing cell needs three agreeing full readings");
        using var stream = new GZipStream(File.OpenRead(Path.Combine(
            AppContext.BaseDirectory, "fixtures", "storyRows.gray.gz")), CompressionMode.Decompress);
        foreach (var (size, label) in new[] { (14, "跟班甲"), (14, "大婶"), (18, "大婶"),
            (17, "白沙湾村口晒谷场与村部"), (12, "老孙家婶子·冬装"), (18, name) })
        {
            int w = (int)Math.Round(47.5 * size);
            var frame = new Frame(w, 120, new byte[w * 120]);
            stream.ReadExactly(frame.Gray);
            var editor = new Rectangle(0, 0, w, 60);
            var input = new Frame(w, w / 3, new byte[w * (w / 3)]);
            var first = Frame.FirstVideoLine(input.Area);
            Array.Copy(frame.Gray, 0, input.Gray, (first.Top + first.Height / 2 - 28) * w, w * 60);
            string Read(Frame f, Rectangle r) => reader.Read(f, r).Text;
            check(input.ShowsPromptStart(input.Area, $"@{label}：锁定人物", Read) &&
                !input.ShowsPromptStart(input.Area, "画面结尾已经切换到夜景", Read),
                $"verify prompt start vs wrong page at {size}px");
            var marker = frame.LeadingMarkers(editor, r => reader.Read(frame, r)).Single();
            var read = marker.ConfirmedName ?? MarkerResolver.Local(marker, editor, pad => reader.Read(frame, marker.Label, pad));
            var proof = PromptGlyphs.Capture(frame, editor, new Target(label, marker.Caret, marker.AtX) { BrowserText = false });
            var popup = new Popup(new(0, 60, (int)Math.Round(size * 240.0 / 14), 60), [new(0, 60, 240, 60)]);
            var rows = await PopupReader.Read(frame, popup, label, r => reader.Read(frame, r),
                (_, _) => Task.FromResult<string?>(null), default, prompt: proof, reread: (r, pad) => reader.Read(frame, r, pad));
            check(read == label && PopupSearch.Choice(label, rows, out _) == 0, $"storyboard marker and candidate {size}px {label}");
        }
    }
}
