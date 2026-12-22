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
Check(logs.Count == 1 && report.Opened.Count == 0, "automatic read-only subflow");
var canceled = new CancellationTokenSource();
try { await new Runner(workflow, report, _ => canceled.Cancel(), canceled.Token).Run(); throw new Exception(); }
catch (OperationCanceledException) { Check(report.Opened.Count == 0, "cancel before click"); }
try { await new Runner(workflow, new FakeCanvas("未替换"), _ => { }, default).Run(); throw new Exception(); }
catch (InvalidOperationException e) { Check(e.Message.Contains("未确认"), "verify after choose"); }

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
    Check(!f.Stable(before, new(292 * scale, 391 * scale, 20, 12)) && f.Menu(point) == null, "stale or unreadable row");
}

// Optional local replay. Never commit customer frames.
if (args.Length > 0)
{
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
    public Task<Candidate[]> Open(Target item)
    {
        if (item.Caret.Y != generation) throw new Exception("stale point");
        Opened.Add(item.Caret.X);
        string[] options = item.Name switch
        {
            "重名" => ["重名", "重名"],
            "缺失" => ["缺失-后缀"],
            _ => [item.Name + "-后缀", item.Name]
        };
        return Task.FromResult(options.Select((name, i) => new Candidate(name, new(i, 0))).ToArray());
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
