using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class LongNames
{
    private const string Village = "白沙湾村口晒谷场与村部";
    private const string Extended = Village + "办公室";

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        check(References.Unique(Village, [Village + "_..."]) == 0 &&
            References.Unique(Village, [Village + "_智…"]) == 0, "long name with barely visible export suffix");
        check(References.Unique(Extended, [Village + "…"]) == 0, "long original title is clipped");
        check(References.Unique(Extended, ["白沙湾村口…", Village, Village + "小…", Village + "·"]) < 0,
            "no short, unmarked or mismatched prefixes");
        check(References.Unique(Extended, [Village + "…", Village + "办…"]) < 0,
            "ambiguous long names");
        check(References.Unique(Village, [Village + "_…", Village, Village + "_智能超清4k"]) == 1,
            "full name beats a clipped match");
        var inferred = new Candidate(Village + "…", new(611, 535));
        check(PopupSearch.Choice(Extended, [inferred, new(Village + "食堂", new(611, 587))], out _) < 0,
            "another visible row shares the same prefix");
        long now = 0;
        var late = await PopupSearch.Wait(Extended, () => Task.FromResult<Candidate[]?>(now < 450
            ? [inferred] : [inferred, inferred with { Center = new(611, 587) }]), default,
            () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
        check(late.Candidates.Length == 0 && now == 4000, "late second clipped result prevents a premature click");

        var before = new Frame(1500, 900, new byte[1500 * 900]);
        for (int y = 302; y < 767; y++) Array.Fill(before.Gray, (byte)30, y * before.Width + 570, 852);
        var editor = before.Editor();
        var caret = new Point(801, 592);
        var anchor = before.PopupAnchor(new(Village, caret), editor);
        check(Math.Abs(anchor.X - 592) <= 2 && before.PopupAnchor(new(Extended, caret, 592), editor).X == 592,
            "locate popup from estimated or accessible @ position");
        foreach (string file in new[] { "village", "prefix" })
        {
            using var compressed = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", file + ".gray.gz"));
            using var stream = new GZipStream(compressed, CompressionMode.Decompress);
            var tile = new byte[300 * 110];
            stream.ReadExactly(tile);
            var after = new Frame(before.Width, before.Height, (byte[])before.Gray.Clone());
            for (int i = 0; i < tile.Length; i++)
                if (tile[i] != 0) after.Gray[(460 + i / 300) * after.Width + 442 + i % 300] = tile[i];
            check(after.OpenedMenu(caret, before, editor.Width, out _) == null,
                "reproduce caret 59 pixels beyond popup");
            var menu = after.OpenedMenu(anchor, before, editor.Width, out _)!;
            string wanted = file == "village" ? Village : Extended;
            Task<Candidate[]> Read(string? full) => PopupReader.Read(after, menu, wanted, r => reader.Read(after, r),
                (_, _) => Task.FromResult<string?>(null), default, (_, _) => full);
            var clipped = await Read(null);
            check(PopupSearch.Choice(wanted, clipped, out _) == 0 &&
                References.Rank(wanted, clipped.Single().Name) == 1 &&
                new Rectangle(507, 523, 211, 24).Contains(clipped.Single().Center),
                $"OCR through ellipsis to label center {file}");
            check((await Read(wanted)).Single().Name == wanted, $"accessible full name confirms {file}");
            check(PopupSearch.Choice(wanted, await Read(wanted + "_智能修复"), out _) < 0,
                $"accessible different full name vetoes {file}");
            if (file == "prefix") continue;

            // A spinner or a list with a custom height has no selectable rows.
            for (int y = 536; y < 570; y++)
                Array.Copy(before.Gray, y * before.Width, after.Gray, y * before.Width, before.Width);
            check(after.OpenedMenu(anchor, before, editor.Width, out _) == null &&
                after.Overlay(anchor, before, editor.Width) != null, "detect residual even without valid row geometry");
            var recovery = new PopupRecovery(before, editor, anchor, caret);
            int clicks = 0, escapes = 0;
            Frame screen = after;
            Task Click(Frame frame, Rectangle patch)
            {
                check(editor.Contains(patch) && patch.Top > 570 && patch.Right < 1400 && patch.Left > caret.X,
                    "recovery click stays on a blank part of the prompt line");
                clicks++;
                screen = before;
                return Task.CompletedTask;
            }
            Task Escape() { escapes++; screen = before; return Task.CompletedTask; }
            static Task NoDelay(int ms, CancellationToken token) => Task.CompletedTask;
            check(await recovery.Close(() => screen, Click, Escape, default, NoDelay) && clicks == 1 && escapes == 0,
                "one blank click clears the overlay");
            check(!await recovery.Close(() => screen, Click, Escape, default, NoDelay) && clicks == 1 && escapes == 0,
                "no popup causes no input");
            screen = after;
            check(await recovery.Close(() => screen, (_, _) => { clicks++; return Task.CompletedTask; },
                Escape, default, NoDelay) && clicks == 2 && escapes == 1, "Escape fallback after ignored click");
            try
            {
                await recovery.Close(() => after, Click, Escape, new CancellationToken(true), NoDelay);
                throw new Exception("cancelled recovery accepted");
            }
            catch (OperationCanceledException) { check(clicks == 2 && escapes == 1, "cancel before recovery input"); }
            for (int y = 570; y < 620; y++) Array.Fill(after.Gray, (byte)220, y * after.Width, after.Width);
            screen = after;
            check(await recovery.Close(() => screen, Click, Escape, default, NoDelay) && clicks == 2 && escapes == 2,
                "never click a non-blank patch");
            try
            {
                await recovery.Close(() => after, Click, Escape, default, NoDelay);
                throw new Exception("persistent overlay ignored");
            }
            catch (InvalidOperationException) { check(escapes == 3 && clicks == 2, "bounded recovery stops on a stuck overlay"); }
        }
    }
}
