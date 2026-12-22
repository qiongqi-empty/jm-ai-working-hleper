using System.Drawing;
using System.Text.Json;
using Assistant.Core;
using Assistant;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception($"Failed: {name}");
    Console.WriteLine($"PASS  {name}");
    passed++;
}

void Reject(string input, string name)
{
    try { Workflow.Parse(input); }
    catch (Exception e) when (e is JsonException or InvalidDataException) { Check(true, name); return; }
    throw new Exception($"Accepted invalid workflow: {name}");
}

var entry = new Entry(Library.BuiltIn(), "Ctrl+F7", true, false);
var saved = JsonSerializer.Serialize(new[] { entry }, Workflow.Json);
var restored = JsonSerializer.Deserialize<List<Entry>>(saved, Workflow.Json)!.Single();
Check(restored.Enabled && restored.TriggerText == "Ctrl+F7" && restored.Definition.Id == "jimeng.reference", "persisted entry");
var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reference.json"));
var workflow = Workflow.Parse(source);
var check = Workflow.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "check.json")));
Check(Workflow.Parse(JsonSerializer.Serialize(workflow, Workflow.Json)).Name == "自动引用素材", "settings round trip");
Reject(source.Replace("\"flow\": \"reference\"", "\"flow\": \"main\""), "recursive call");
Reject(source.Replace("\"reference\": [", "\"other\": ["), "unknown subflow");
Reject(source.Replace("\"scan\"", "\"shell\""), "unknown operation");
Reject(source.Replace("\"F9\"", "\"Alt+F4\""), "unsafe shortcut");
Reject(source.Replace("\"version\": 1", "\"version\": 2"), "schema version");
Reject(source.Replace("\"scan\" }", "\"scan\", \"path\": \"x\" }"), "unexpected fields");
Check(Shortcuts.Valid("Ctrl+Shift+F10") && !Shortcuts.Valid("F0") && !Shortcuts.Valid("F13"), "shortcut parsing");
var script = "@上段尾帧：仅参考\n@许曼妮：锁定\n@心腹佣人：锁定\n@林知夏：锁定\n@周婶：锁定\n@庄园海选草坪：参考";
var refs = References.Parse(script, workflow.Ignore).ToArray();
Check(refs.Select(t => t.Name).SequenceEqual(["许曼妮", "心腹佣人", "林知夏", "周婶", "庄园海选草坪"]), "recording script");
Check(References.Parse("开头@甲：和@乙：再@甲：", []).Select(t => t.Offset).SequenceEqual([2, 6, 10]), "multiple markers per line");
Check(!References.Parse("@a:aaa：@：@a\nb：@ 空格：@尾 ：", []).Any(), "invalid separators and spacing");
Check(References.Unique("许曼妮", ["许曼妮-沙龙套裙", "许曼妮", "许曼妮慈善晚宴"]) == 1, "exact match after prefix");
Check(References.Unique("A", ["a", "Ａ", "A "]) == -1, "ordinal match");
Check(References.Unique("甲", ["甲", "甲"]) == -1, "duplicate menu names");
Check(References.IsCanvas("https://jimeng.jianying.com/ai-tool/ai-canvas/project?enter_from=create_new") &&
      References.IsCanvas("jimeng.jianying.com/ai-tool/ai-canvas"), "canvas URL");
Check(!new[] {"http://jimeng.jianying.com/ai-tool/ai-canvas", "https://jimeng.jianying.com.fake.com/ai-tool/ai-canvas/",
    "jimeng.jianying.com/ai-tool/ai-canvas-other","https://jimeng.jianying.com@elsewhere.example/ai-tool/ai-canvas"}.Any(References.IsCanvas), "unrelated pages");
var canvas = new FakeCanvas("甲", "乙", "甲", "重名", "缺失");
var result = await new Runner(workflow, canvas, Console.WriteLine, default).Run();
Check(canvas.Picked.SequenceEqual(["甲", "乙", "甲"]) && canvas.Dismissed == 2 && result.Contains("已引用 3 项"), "reflow, duplicate, missing, skip");
Check(canvas.Opened.SequenceEqual([4, 3, 2, 1, 0]), "reverse order");
var report = new FakeCanvas("甲");
var logs = new List<string>();
await new Runner(check, report, logs.Add, default).Run();
Check(logs.Count == 2 && report.Opened.Count == 0, "automatic read-only subflow");
var canceled = new CancellationTokenSource();
try { await new Runner(workflow, report, _ => canceled.Cancel(), canceled.Token).Run(); throw new Exception(); }
catch (OperationCanceledException) { Check(report.Opened.Count == 0, "cancel before click"); }
try { await new Runner(workflow, new FakeCanvas("未替换"), _ => { }, default).Run(); throw new Exception(); }
catch (InvalidOperationException e) { Check(e.Message.Contains("未确认"), "verify after choose"); }

// Drive the same polling loop as the desktop adapter without sleeping in tests.
Candidate match = new("林知夏", new Point(207, 130));
Candidate similar = new("林知夏卧室", new Point(207, 78));
async Task<(MenuResult Menu, long Elapsed, int Reads)> Poll(Func<long, Candidate[]?> response)
{
    long now = 0;
    int count = 0;
    var menu = await PopupSearch.Wait(match.Name, () =>
    {
        count++;
        return Task.FromResult(response(now));
    }, default, () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
    return (menu, now, count);
}

var delayed = await Poll(ms => ms switch
{
    < 400 => null,               // no popup yet
    < 1400 => [],                // loading
    < 2100 => [similar],         // first part of search results
    _ => [similar, match]
});
Check(delayed.Reads > 10 && delayed.Elapsed is >= 2100 and < 2600 &&
    delayed.Menu.Candidates.SequenceEqual([similar, match]), "poll until exact match arrives after 2 seconds");
var fast = await Poll(_ => [match]);
Check(fast.Reads == 2 && fast.Elapsed < 500, "fast result does not wait four seconds");
var late = await Poll(ms => ms < 3950 ? [] : [match]);
Check(late.Elapsed == 4000 && late.Menu.Candidates.Single() == match, "one final check at four seconds");
var absent = await Poll(_ => null);
Check(absent.Elapsed == 4000 && absent.Menu.Candidates.Length == 0 && absent.Menu.Reason!.Contains("未检测"),
    "missing menu waits four seconds");
var loading = await Poll(_ => []);
Check(loading.Elapsed == 4000 && loading.Menu.Candidates.Length == 0 && loading.Menu.Reason!.Contains("未加载"),
    "empty menu is retried for four seconds");
var partial = await Poll(_ => [similar]);
Check(partial.Elapsed == 4000 && partial.Menu.Candidates.Length == 0 && partial.Menu.Reason!.Contains("同名"),
    "no early prefix match");
var duplicate = await Poll(ms => ms < 120 ? [match] : [match, match with { Center = new(207, 182) }]);
Check(duplicate.Elapsed == 4000 && duplicate.Menu.Candidates.Length == 0 && duplicate.Menu.Reason!.Contains("多个"),
    "reject transient match followed by duplicate");
using var stop = new CancellationTokenSource();
try
{
    await PopupSearch.Wait(match.Name, () => { stop.Cancel(); return Task.FromResult<Candidate[]?>([match]); }, stop.Token);
    throw new Exception("cancel ignored");
}
catch (OperationCanceledException) { Check(true, "cancel while waiting for results"); }
var skipThenMatch = new FakeCanvas("林知夏", "超时");
var timeouts = new List<string>();
var batch = await new Runner(workflow, skipThenMatch, timeouts.Add, default).Run();
Check(skipThenMatch.Opened.SequenceEqual([1, 0]) && skipThenMatch.Picked.SequenceEqual(["林知夏"]) &&
      timeouts.Any(t => t.Contains("等待 4 秒")) && batch.Contains("已引用 1 项，跳过 1 项"),
      "timeout skips just one marker and continues without clicking it again");

const string lawn = "庄园海选草坪";
Check(MarkerResolver.FromLine("\u200B@庄园海选草坪\u200B：参考空间布局") == lawn,
    "line-level accessibility text with zero-width marks");
Check(MarkerResolver.FromLine("庄园海选草坪：参考") == null &&
    MarkerResolver.FromLine("@甲：@乙：") == null, "reject chips and ambiguous lines");
var lawnMarker = new Marker(new Rectangle(109, 372, 87, 13), new Point(195, 378));
var resolved = await MarkerResolver.Combine([new Target("周婶", new(140, 282))], [lawnMarker],
    _ => Task.FromResult<string?>(lawn), workflow.Ignore);
Check(resolved.Length == 2 && resolved[1] == new Target(lawn, new Point(195, 378)), "partial UIA result plus visual fallback");
Check((await MarkerResolver.Combine(resolved, [lawnMarker], _ => throw new Exception("duplicate OCR"), [])).Length == 2,
    "do not duplicate targets read by both methods");
Check((await MarkerResolver.Combine([], [lawnMarker], _ => Task.FromResult<string?>("上段尾帧"), workflow.Ignore)).Length == 0,
    "ignore exception in image fallback");
try
{
    await MarkerResolver.Combine([], [lawnMarker], _ => Task.FromResult<string?>(null), []);
    throw new Exception("unreadable marker treated as empty");
}
catch (InvalidOperationException ex) { Check(ex.Message.Contains("读清名称"), "unreadable marker is distinct from no match"); }
var onlyLawn = new FakeCanvas(lawn);
await new Runner(workflow, onlyLawn, _ => { }, default).Run();
Check(onlyLawn.Picked.SequenceEqual([lawn]), "select only exact remaining lawn candidate");

foreach (int scale in new[] { 1, 2 })
{
    int width = 1200 * scale, height = 900 * scale;
    var pixels = new byte[width * height];
    var f = new Frame(width, height, pixels);
    void Fill(int x, int y, int w, int h, byte v)
    {
        for (int i = 0; i < h * scale; i++) Array.Fill(pixels, v, (y * scale + i) * width + x * scale, w * scale);
    }
    Fill(300, 420, 680, 370, 29);
    Check(f.Editor().Contains(415 * scale, 600 * scale) && !f.Editor().Contains(950 * scale, 760 * scale), $"exclude submit button x{scale}");
    // Three completed chips above a single unconverted line. Simulate the
    // font at two scales without putting a real user's screenshot in Git.
    foreach (int y in new[] { 520, 544, 568 })
    {
        Fill(317, y, 16, 16, 182);
        Fill(340, y + 2, 200, 12, 200);
    }
    string[] glyph = ["    #####   ","  ###   ### "," ##       ##"," ##  #### ##",
        "##  ## ##  #","## ##  ##  #","## ##  ##  #","## ##  ## ##",
        "## ######## "," ##         "," ###    #   ","   ######   "];
    for (int y = 0; y < glyph.Length; y++)
        for (int x = 0; x < glyph[y].Length; x++)
            if (glyph[y][x] == '#') Fill(317 + x, 594 + y, 1, 1, 245);
    for (int i = 0; i < 6; i++) Fill(331 + 14 * i, 594, 12, 13, 222);
    Fill(417, 597, 2, 2, 235);
    Fill(417, 603, 2, 2, 235);
    Fill(428, 594, 210, 13, 220);
    var marker = f.LeadingMarkers(f.Editor()).Single();
    Check(Math.Abs(marker.Caret.X - 415 * scale) <= 1 && Math.Abs(marker.Caret.Y - 600 * scale) <= 1,
        $"only the last unconverted marker is detected x{scale}");
    var point = new Point(415 * scale, 600 * scale);
    Check(f.Menu(point) == null, "no popup");
    Fill(240, 338, 240, 244, 38);
    for (int i = 0; i < 4; i++) Fill(292, 391 + 52 * i, 42, 14, 220);
    Check(f.Menu(point)?.Rows.Length == 4 && f.Menu(new(0, 0)) == null, $"popup x{scale}");
    var before = new Frame(width, height, (byte[])pixels.Clone());
    Fill(292, 391, 42, 14, 0);
    Check(f.Menu(point, requireInk: false)?.Rows.Length == 4, $"loading popup is visible but not actionable x{scale}");
    Check(!f.Stable(before, new(292 * scale, 391 * scale, 20, 12)) && f.Menu(point) == null, "stale or unreadable row");
}

using (var compressed = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "popup.gray.gz")))
using (var stream = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionMode.Decompress))
using (var reader = new LocalOcr())
{
    var pixels = new byte[320 * 320];
    stream.ReadExactly(pixels);
    var image = new Frame(320, 320, pixels);
    var menu = image.Menu(new Point(210, 282))!;
    Task<string?> Unavailable(Rectangle row, Point point) => Task.FromResult<string?>(null);
    var rows = await PopupReader.Read(image, menu, match.Name, r => reader.Read(image, r), Unavailable, default);
    Console.WriteLine(PopupSearch.Describe(rows));
    var exactChoice = await Poll(_ => rows);
    int found = References.Unique(match.Name, exactChoice.Menu.Candidates.Select(c => c.Name).ToList());
    Check(found == 1 && menu.Rows[1].Contains(rows[found].Center), "synthetic pixels through local OCR to second-row click");
    var longerUnreadable = await PopupReader.Read(image, menu, match.Name,
        r => r.Y == menu.Rows[1].Y ? new Reading(match.Name, .99) : new Reading("", 0), Unavailable, default);
    var retained = await Poll(_ => longerUnreadable);
    Check(retained.Menu.Candidates.Length == 4 && retained.Menu.Candidates[1].Name == match.Name,
        "unreadable but visibly longer rows do not discard the only exact name");
    var ambiguous = await Poll(_ => [match, new Candidate("", new Point(140, 170), true)]);
    Check(ambiguous.Menu.Candidates.Length == 0 && ambiguous.Menu.Reason!.Contains("无法排除重名"),
        "unresolved potential duplicate blocks the click");
    var nonTargetChanges = await Poll(ms => [match, ms == 0 ? similar : new Candidate("林知夏-礼服", similar.Center)]);
    Check(nonTargetChanges.Reads == 2, "other labels changing do not reset a stable exact match");
}

// Optional local replay. Never commit customer frames.
if (args.Length > 0)
{
    using var ocr = new LocalOcr();
    foreach (int t in new[] { 0, 2, 4, 6, 8, 14, 16 })
    {
        var frame = new Frame(1424, 1326, File.ReadAllBytes(Path.Combine(args[0], $"test{t}.gray")));
        if (t is 0 or 4 or 16)
        {
            var markers = frame.LeadingMarkers(frame.Editor()).ToArray();
            Check(markers.Count(m => m.Caret == new Point(557, 1053)) == (t == 16 ? 0 : 1), $"recording {t}s lawn pending vs chip");
            if (t == 0)
            {
                Check(markers.Length == 6, "recording six visible leading markers");
                var withoutOthers = new Frame(1424, 1326, (byte[])frame.Gray.Clone());
                var done = File.ReadAllBytes(Path.Combine(args[0], "test16.gray"));
                Array.Copy(done, 0, withoutOthers.Gray, 0, 1040 * 1424);
                var last = withoutOthers.LeadingMarkers(frame.Editor()).Where(m => m.Caret.Y > 920).Single();
                Check(last.Caret == new Point(557, 1053) && last.Label.Left >= 470 && last.Label.Right < 559,
                    "replay completed rows with lawn remaining");
            }
        }
        if (t == 0)
            foreach (var (x, y) in new[] { (515, 957), (529, 981), (515, 1005), (501, 1029), (557, 1053) })
                Check(frame.BeforeColon(new Point(x - 3, y), 14) is { } caret && Math.Abs(caret.X - x) <= 1,
                    $"recording caret at {x},{y}");
        var menu = frame.Menu(new Point(t == 14 ? 555 : 515, t switch { 2 => 957, 6 => 981, 8 => 1005, _ => 1053 }));
        if (menu != null)
        {
            string name = t switch { 2 => "许曼妮", 6 => "心腹佣人", 8 => "林知夏", 14 => "庄园海选草坪", _ => throw new Exception() };
            var rows = await PopupReader.Read(frame, menu, name, r => ocr.Read(frame, r), (_, _) => Task.FromResult<string?>(null), default);
            Console.WriteLine($"Frame {t}s  {PopupSearch.Describe(rows)} {rows[0].Center}");
            var ready = await PopupSearch.Wait(name, () => Task.FromResult<Candidate[]?>(rows), default);
            int index = References.Unique(name, ready.Candidates.Select(c => c.Name).ToArray());
            Check(index == 0 && menu.Rows[0].Contains(ready.Candidates[index].Center), $"recording {t}s OCR to exact candidate");
            if (t == 8) Check(rows.Select(c => c.Name).SequenceEqual(["林知夏", "林知夏卧室", "林知夏-订婚礼服", "林知夏-慈善晚宴礼服"]), "read every Lin menu label from pixels");
        }
        if (t is 0 or 4 or 16)
            Check(menu == null && frame.Editor().Contains(515, 957) && !frame.Editor().Contains(1090, 1160), $"recording {t}s editor");
        else
            Check(menu?.Rows.Length == (t is 2 or 8 ? 4 : 1) && menu.Rows[0].Contains(397, t switch
            {
                2 => 755,
                6 => 935,
                8 => 803,
                _ => 1007
            }), $"recording {t}s popup");
    }
}
Console.WriteLine($"{passed} tests passed.");

sealed class FakeCanvas(params string[] names) : ICanvas
{
    public List<string> Picked = [];
    public List<int> Opened = [];
    public int Dismissed;
    private int generation;
    private readonly List<string> pending = names.ToList();
    public Task<Target[]> Scan(string[] ignore) =>
        Task.FromResult(pending.Select((name, i) => new Target(name, new(i, generation))).ToArray());
    public Task<MenuResult> Open(Target item)
    {
        if (item.Caret.Y != generation) throw new Exception("stale point");
        Opened.Add(item.Caret.X);
        if (item.Name == "超时") return Task.FromResult(new MenuResult([], "未检测到素材弹窗"));
        string[] options = item.Name switch
        {
            "重名" => ["重名", "重名"],
            "缺失" => ["缺失-后缀"],
            _ => [item.Name + "-后缀", item.Name]
        };
        return Task.FromResult(new MenuResult(options.Select((name, i) => new Candidate(name, new(i, 0))).ToArray()));
    }
    public Task Choose(Candidate item)
    {
        Picked.Add(item.Name);
        if (item.Name != "未替换") pending.RemoveAt(Opened.Last());
        generation++;
        return Task.CompletedTask;
    }
    public void Dismiss() => Dismissed++;
}
