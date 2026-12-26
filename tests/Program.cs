using System.Drawing;
using System.Text.Json;
using Assistant.Core;
using Assistant;

if (args is ["--han-alphabet", var alphabet])
{
    CharacterStudy.Alphabet(alphabet);
    return;
}
if (args is ["--han-scan", var directory])
{
    CharacterStudy.Scan(directory);
    return;
}
if (args is ["--hub", var uri])
{
    try { await StudioTests.Hub(new Uri(uri)); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
    return;
}
if (args is ["--episode-replay", var replay]) { await EpisodeReplay.Run(replay); return; }
if (args is ["--storyboards", var archive])
{
    StoryboardTests.CheckArchive(archive);
    return;
}

if (args is ["--separators", var folder])
{
    await SeparatorTests.Sweep(folder);
    return;
}

if (args is ["--thresholds"])
{
    await ThresholdStudy.Run();
    return;
}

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
var oldEntry = JsonSerializer.Serialize(new { entry.Definition, entry.Key, entry.Enabled, entry.Automatic }, Workflow.Json);
var migrated = JsonSerializer.Deserialize<Entry>(oldEntry, Workflow.Json)!;
Check(migrated.AllowSingleOption && !JsonSerializer.Deserialize<Entry>(JsonSerializer.Serialize(
    entry with { AllowSingleOption = false }, Workflow.Json), Workflow.Json)!.AllowSingleOption,
    "single-option mode defaults on for upgrades and persists opt-out");
Check(!migrated.Continuous && migrated.ToggleKey == "Ctrl+F9" && migrated.Key == entry.Key, "legacy settings preserve key, continuous off");
Check(JsonSerializer.Deserialize<Entry>(JsonSerializer.Serialize(entry with { Continuous = true }, Workflow.Json),
    Workflow.Json)!.Continuous, "continuous persists");
Check(entry.PopupTimeoutSeconds == 3 && migrated.PopupTimeoutSeconds == 3,
    "new and pre-timeout settings use three seconds");
var oldSettings = JsonSerializer.Serialize(new { entry.Definition, entry.Key, entry.Enabled, entry.Automatic,
    Continuous = true, ToggleKey = "Ctrl+Shift+F7" }, Workflow.Json);
var upgraded = JsonSerializer.Deserialize<Entry>(oldSettings, Workflow.Json)!;
Check(upgraded.PopupTimeoutSeconds == 3 && upgraded.Continuous && upgraded.ToggleKey == "Ctrl+Shift+F7",
    "upgrade keeps continuous mode and shortcuts");
Check(new Entry(entry.Definition with { Id = "import.example" }, "", false, false).PopupTimeoutSeconds == 4,
    "existing imported workflows keep their timeout");
foreach (int seconds in new[] { 1, 2, 3, 4, 7, 60 })
{
    var configured = upgraded with { PopupTimeoutSeconds = seconds };
    var loaded = JsonSerializer.Deserialize<Entry>(JsonSerializer.Serialize(configured, Workflow.Json), Workflow.Json)!;
    Check(Entry.TryPopupTimeout($" {seconds} ", out var parsed) && parsed == seconds &&
        loaded.PopupTimeoutSeconds == seconds && loaded.Continuous && loaded.ToggleKey == upgraded.ToggleKey,
        $"save and load {seconds}s popup timeout");
}
Check(new[] { "", " ", "0", "-1", "61", "2.5", "1e1", "3秒", "2147483648" }
    .All(s => !Entry.TryPopupTimeout(s, out _)), "reject invalid popup timeout inputs");
Check((entry with { PopupTimeoutSeconds = -1 }).PopupTimeoutSeconds == 3 &&
    (entry with { PopupTimeoutSeconds = 61 }).PopupTimeoutSeconds == 3, "out-of-range saved timeout falls back safely");
var gate = new ContinuousGate();
var observation = new Observation(10, "canvas", ["甲", "乙"], 0);
Check(!gate.Observe(observation) && gate.Observe(observation) && !gate.Observe(observation), "two stable scans trigger once");
var residual = observation with { Names = ["甲"] };
gate.Pause();
Check(!gate.Observe(residual) && !gate.Observe(residual), "focus bounce and remaining failures do not loop");
var added = observation with { Names = ["甲", "甲"] };
Check(!gate.Observe(added) && gate.Observe(added), "new identical occurrence on same page");
var empty = observation with { Names = [] };
Check(!gate.Observe(empty) && !gate.Observe(empty) && !gate.Observe(added) && gate.Observe(added), "clear rearms");
var changed = added with { Url = "other" };
Check(!gate.Observe(changed) && gate.Observe(changed), "different canvas");
Check(entry.ToggleKey == "Ctrl+F9" && entry.IsReference, "built-in continuous shortcut");
var unbound = entry with { Key = "", ToggleKey = "" };
var noKeys = JsonSerializer.Deserialize<Entry>(JsonSerializer.Serialize(unbound, Workflow.Json), Workflow.Json)!;
Check(noKeys.Key == "" && noKeys.ToggleKey == "" && noKeys.Badge == "无快捷键", "empty shortcuts persist");
Check(Shortcuts.Valid("") && !Shortcuts.TryParse("", out _, out _), "empty shortcut registers nothing");
Check(Shortcuts.TryParse("Ctrl+F9", out uint mods, out uint code) && mods == 2 && code == 120, "two-key toggle");
Check(Shortcuts.TryParse("Ctrl+Shift+R", out mods, out code) && mods == 6 && code == 'R', "three-key run");
Check(Shortcuts.Format(3, 49) == "Ctrl+Alt+1" && Shortcuts.Format(4, 113) == "Shift+F2", "capture modifier combinations");
Check(!Shortcuts.Valid("Ctrl+Ctrl+K") && !Shortcuts.Valid("Alt+F4") && !Shortcuts.Valid("Ctrl+") &&
    !Shortcuts.Valid("A") && !Shortcuts.Valid("Shift+A"), "reject reserved and accidental typing shortcuts");
var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reference.json"));
var workflow = Workflow.Parse(source);
await StudioTests.Check(Check);
await EpisodeReviewTests.Run(Check);
await BindingTests.Check(Check);
await BatchTests.Run(workflow, Check);
await OptionTests.Run(workflow, Check);
Check(Workflow.Parse(source.Replace("F9", "")).Hotkey == "", "import workflow without key");
Check(Workflow.Parse(source.Replace("F9", "Alt+Shift+P")).Hotkey == "Alt+Shift+P", "import three-key workflow");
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
Check(References.Unique("甲", ["甲_智能…", "甲_智能超清 4K", "甲"]) == 2, "prefer exact over 4K");
Check(References.Unique("甲", ["甲_智能…", "甲_智能超清4k"]) == 1, "full suffix outranks inferred");
Check(References.Unique("甲", ["甲_智能超清 4K", "甲_智能超清4k"]) == -1, "ambiguous exports");
Check(References.Unique("甲", ["甲_智能...", "甲_智能超…"]) == -1, "ambiguous clipped rows");
Check(References.Unique("甲", ["甲_智能修复…", "甲_智能超清 8K", "乙_智能...", "甲_智…", "甲_智能", "甲-智能…", "甲_智能超清4K片段"]) == -1, "no fuzzy suffix or base");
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
var uncertainBatch = new FakeCanvas("甲", "未替换");
var uncertainReport = await new Runner(workflow, uncertainBatch, _ => { }, default).Run();
Check(uncertainReport.Contains("未确认") && uncertainReport.Contains("已引用 1 项") &&
    uncertainBatch.Picked.SequenceEqual(["未替换", "甲"]), "unconfirmed click is not repeated or counted and next item runs");
var stale = new FakeCanvas("新内容");
try { await new Runner(workflow, stale, _ => { }, default, observation).Run(); throw new Exception(); }
catch (OperationCanceledException) { Check(stale.Opened.Count == 0, "revalidate automatic observation before opening menu"); }

// Drive the same polling loop as the desktop adapter without sleeping in tests.
Candidate match = new("林知夏", new Point(207, 130));
Candidate similar = new("林知夏卧室", new Point(207, 78));
async Task<(MenuResult Menu, long Elapsed, int Reads)> Poll(Func<long, Candidate[]?> response, int seconds = PopupSearch.DefaultTimeoutSeconds)
{
    long now = 0;
    int count = 0;
    var menu = await PopupSearch.Wait(match.Name, () =>
    {
        count++;
        return Task.FromResult(response(now));
    }, default, () => now, (ms, _) => { now += ms; return Task.CompletedTask; }, seconds);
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
Check(fast.Reads == 2 && fast.Elapsed < 500, "fast result does not wait three seconds");
var late = await Poll(ms => ms < 2950 ? [] : [match]);
Check(late.Elapsed == 3000 && late.Menu.Candidates.Single() == match, "one final check at three seconds");
var absent = await Poll(_ => null);
Check(absent.Elapsed == 3000 && absent.Menu.Candidates.Length == 0 && absent.Menu.Reason!.Contains("未检测"),
    "missing menu waits three seconds");
var loading = await Poll(_ => []);
Check(loading.Elapsed == 3000 && loading.Menu.Candidates.Length == 0 && loading.Menu.Reason!.Contains("未加载"),
    "empty menu is retried for three seconds");
var partial = await Poll(_ => [similar]);
Check(partial.Elapsed == 3000 && partial.Menu.Candidates.Length == 0 && partial.Menu.Reason!.Contains("同名"),
    "no early prefix match");
var uncertainExport = await Poll(_ => [new Candidate(match.Name + "_智能…", match.Center), new Candidate("", similar.Center)]);
Check(uncertainExport.Menu.Candidates.Length == 0, "unreadable long row could duplicate an export");
var duplicate = await Poll(ms => ms < 120 ? [match] : [match, match with { Center = new(207, 182) }]);
Check(duplicate.Elapsed == 3000 && duplicate.Menu.Candidates.Length == 0 && duplicate.Menu.Reason!.Contains("多个"),
    "reject transient match followed by duplicate");
foreach (var seconds in new[] { 1, 2, 4, 5, 60 })
{
    var atDeadline = await Poll(ms => ms < seconds * 1000 ? [] : [match], seconds);
    var afterDeadline = await Poll(ms => ms <= seconds * 1000 ? null : [match], seconds);
    Check(atDeadline.Elapsed == seconds * 1000 && atDeadline.Menu.Candidates.Single() == match &&
        afterDeadline.Elapsed == seconds * 1000 && afterDeadline.Menu.Candidates.Length == 0,
        $"final sample exactly at {seconds}s, no extra poll");
}
var slowLoad = await Poll(ms => ms < 4200 ? [] : [match], 6);
Check(slowLoad.Elapsed is >= 4200 and < 4500 && slowLoad.Menu.Candidates.Single() == match,
    "slow menu gets extra time without always waiting until the limit");
var export = match with { Name = "林知夏_智能超清4K" };
var quickExport = await Poll(_ => [export], 1);
var confirmedExport = await Poll(_ => [export], 2);
Check(quickExport.Menu.Candidates.Length == 0 && quickExport.Menu.Reason!.Contains("至少 2 秒") && confirmedExport.Menu.Candidates.Single() == export &&
    confirmedExport.Elapsed == 2000, "short timeout preserves minimum fallback wait");
Check((await Poll(_ => [match with { VisualReading = "未读清" }], 1)).Menu.Candidates.Length == 0,
    "short timeout cannot bypass corroborated row stability");
using var stop = new CancellationTokenSource();
try
{
    await PopupSearch.Wait(match.Name, () => { stop.Cancel(); return Task.FromResult<Candidate[]?>([match]); }, stop.Token);
    throw new Exception("cancel ignored");
}
catch (OperationCanceledException) { Check(true, "cancel while waiting for results"); }
var obscured = new FakeCanvas("甲", "乙", "丙", "丁", "戊", "己", "超时");
var resumed = await new Runner(workflow, obscured, _ => { }, default).Run();
Check(obscured.Dismissed == 1 && obscured.Picked.Count == 6 && resumed.Contains("已引用 6 项"),
    "one undetected popup cannot hide the six remaining rows");
var changedMenu = new FakeCanvas("甲", "变动");
await new Runner(workflow, changedMenu, _ => { }, default).Run();
Check(changedMenu.Dismissed == 1 && changedMenu.Picked.SequenceEqual(["甲"]), "changing list closes and resumes the batch");
var sharedStem = new FakeCanvas("白沙湾村口晒谷场与村部办公室", "白沙湾村口晒谷场与村部食堂");
await new Runner(workflow, sharedStem, _ => { }, default).Run();
Check(sharedStem.Dismissed == 2 && sharedStem.Picked.Count == 0, "two batch targets share the only visible prefix");
var skipThenMatch = new FakeCanvas("林知夏", "超时");
var timeouts = new List<string>();
var batch = await new Runner(workflow, skipThenMatch, timeouts.Add, default).Run();
Check(skipThenMatch.Opened.SequenceEqual([1, 0]) && skipThenMatch.Picked.SequenceEqual(["林知夏"]) &&
      timeouts.Any(t => t.Contains("等待 3 秒")) && batch.Contains("已引用 1 项，跳过 1 项"),
      "timeout skips just one marker and continues without clicking it again");

var dotBatch = new FakeCanvas("陆沉舟·冬装");
var dotLogs = new List<string>();
var dotSummary = await new Runner(workflow, dotBatch, dotLogs.Add, default).Run();
Check(dotBatch.Picked.SequenceEqual(["陆沉舟冬装"]) && dotSummary.Contains("已引用 1 项") &&
    dotLogs.Any(t => t.Contains("间隔号")), "report dot inference and verify original dotted marker is gone");
var dotConflict = new FakeCanvas("陆沉舟冬装", "陆沉舟·冬装");
await new Runner(workflow, dotConflict, _ => { }, default).Run();
Check(dotConflict.Dismissed == 1 && dotConflict.Picked.Count == 1, "distinct dot aliases in a batch cannot share a single asset");
var similarBatch = new FakeCanvas("林小桃", "林小姚");
await new Runner(workflow, similarBatch, _ => { }, default).Run();
Check(similarBatch.Dismissed == 1 && similarBatch.Picked.SequenceEqual(["林小桃"]),
    "a corrected row may not consume a different name from the same batch");
var customBatch = new FakeCanvas("林知夏", "超时");
var customLogs = new List<string>();
var customSummary = await new Runner(workflow, customBatch, customLogs.Add, default, popupTimeoutSeconds: 7).Run();
Check(customBatch.Timeouts.SequenceEqual([7, 7]) && customLogs.Count(t => t.Contains("最多 7 秒")) == 2 &&
    customLogs.Any(t => t.Contains("等待 7 秒")) && customBatch.Dismissed == 1 && customSummary.Contains("已引用 1 项"),
    "per-item timeout is shared by polling, logs and recovery");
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
var missed = new List<int>();
var mixed = await MarkerResolver.Combine([new Target("周婶", new(140, 282))], [lawnMarker],
    _ => Task.FromResult<string?>(null), [], missed.Add);
Check(missed.SequenceEqual([1]) && mixed.Single().Name == "周婶", "report unreadable marker and preserve readable rows");
Check(MarkerResolver.Local(lawnMarker, new(0, 0, 666, 350), _ => new Reading("庄园海选", .99)) == null,
    "reject confidently truncated name by rendered width");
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
    Fill(942, 475, 3, 240, 255);
    Check(f.LeadingMarkers(f.Editor()).Single() == marker, $"right-side recording overlay x{scale}");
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
    await ColorTests.Run(reader, Check);
    await StoryboardTests.Run(reader, Check);
    await SeparatorTests.Run(reader, Check);
    await ReviewTests.Run(reader, Check);
    await NearestTests.Run(Check);
    await RemainingTests.Run(reader, Check);
    await HoverTests.Run(reader, Check);
    await LongNames.Run(reader, Check);
    await PersonNames.Run(reader, Check);
    await GlyphTests.Run(reader, Check);
    using var lawnFile = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "lawn.gray.gz"));
    using var lawnStream = new System.IO.Compression.GZipStream(lawnFile, System.IO.Compression.CompressionMode.Decompress);
    var tile = new byte[240 * 88];
    lawnStream.ReadExactly(tile);
    foreach (string scene in new[] { "plain", "connector", "panel", "same-gray", "focus", "top", "below" })
    {
        const int width = 1356, height = 893;
        var buffer = new byte[width * height];
        Array.Fill(buffer, (byte)13);
        void Fill(int x, int y, int w, int h, byte value)
        {
            for (int i = y; i < y + h; i++) Array.Fill(buffer, value, i * width + x, w);
        }
        Fill(593, 426, 682, 372, 30);
        if (scene == "connector") Fill(190, 611, 305, 3, 50);
        if (scene == "top") Fill(490, 460, 240, 104, 39);
        if (scene is "panel" or "same-gray") Fill(593, 428, 296, 235, (byte)(scene == "panel" ? 36 : 38));
        var background = new Frame(width, height, (byte[])buffer.Clone());
        if (scene == "focus") Fill(593, 428, 296, 235, 36);
        int top = scene == "below" ? 688 : 564;
        void Paste(int y)
        {
            for (int j = 0; j < 88; j++)
                for (int x = 0; x < 240; x++)
                    if (tile[j * 240 + x] != 0) buffer[(y + j) * width + x + 490] = tile[j * 240 + x];
        }
        Paste(top);
        var opened = new Frame(width, height, buffer);
        var caret = new Point(709, 670);
        if (scene == "connector")
            Check(opened.Menu(caret, false) == null, "reproduce merged connector hiding the menu in a single frame");
        if (scene == "panel")
        {
            var wrong = opened.Menu(caret, false)!;
            Check(wrong.Rows.Length == 3 && wrong.Rows.All(r => !opened.HasInk(r)), "reproduce three unrelated empty rows");
        }
        foreach (double factor in scene == "connector" ? new[] { .8, 1, 1.2, 1.5 } : new[] { 1.0 })
        {
            var prior = factor == 1 ? background : Resize(background, factor);
            var after = factor == 1 ? opened : Resize(opened, factor);
            var point = new Point((int)(caret.X * factor), (int)(caret.Y * factor));
            int editorWidth = (int)(666 * factor);
            var detected = after.OpenedMenu(point, prior, editorWidth, out var issue);
            Check(detected?.Rows.Length == 1 && issue == null, $"locate one row over {scene} x{factor}");
            var choices = await PopupReader.Read(after, detected!, lawn, r => reader.Read(after, r), Unavailable, default);
            var selected = PopupSearch.Choice(lawn, choices, out _);
            Check(selected == 0 && Math.Abs(choices[0].Center.X - 584 * factor) < 6 &&
                Math.Abs(choices[0].Center.Y - (top + 60) * factor) < 6, $"OCR to lawn label center over {scene} x{factor}");
        }
        if (scene == "plain")
        {
            Check(opened.OpenedMenu(caret, opened, 666, out _) == null, "pre-existing menu cannot be a new one");
            Check(opened.OpenedMenu(caret, background, 480, out var why) == null && why != null, "wrong scale is reported");
            Paste(688);
            Check(opened.OpenedMenu(caret, background, 666, out var many) == null && many!.Contains("多个"),
                "two newly opened panels are ambiguous");
            Fill(490, 564, 240, 212, 13);
            Fill(490, 564, 240, 88, 38);
            Fill(542, 619, 84, 12, 230);
            Check(opened.OpenedMenu(caret, background, 666, out var caption) == null && caption != null,
                "new gray tile without caption is not an asset menu");
        }
    }

    foreach (int zoom in new[] { 80, 100, 120 })
        foreach (string kind in new[] { "clip", "full", "other" })
        {
            using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", $"{kind}{zoom}.gray.gz"));
            using var unpack = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
            var gray = new byte[400 * 200];
            unpack.ReadExactly(gray);
            var scene = new Frame(400, 200, gray);
            var one = scene.OpenedMenu(new Point(160, zoom == 80 ? 104 : 130),
                new Frame(400, 200, new byte[400 * 200]), (int)(666 * zoom / 100.0), out _)!;
            string name = kind == "full" ? "草坪" : "县城国营大饭店后院";
            var labels = await PopupReader.Read(scene, one, name, r => reader.Read(scene, r), Unavailable, default);
            Console.WriteLine(PopupSearch.Describe(labels));
            long clock = 0;
            var ready = await PopupSearch.Wait(name, () => Task.FromResult<Candidate[]?>(labels), default, () => clock,
                (ms, _) => { clock += ms; return Task.CompletedTask; });
            Check(ready.Candidates.Length == (kind == "other" ? 0 : 1), $"4K popup pixels to choice {kind} {zoom}%");
            if (kind == "clip")
            {
                var clipped = await PopupReader.Read(scene, one, name, r => reader.Read(scene, r), Unavailable, default,
                (_, _) => name + "_智能");
                Check(References.Rank(name, clipped.Single().Name) == 1, $"visible dots survive clipped browser text {zoom}%");
                var veto = await PopupReader.Read(scene, one, name, r => reader.Read(scene, r), Unavailable, default,
                        (_, _) => name + "_智能修复");
                Check(References.Rank(name, veto.Single().Name) == 0, $"full browser title rejects other suffix {zoom}%");
            }
        }
    var pixels = new byte[320 * 320];
    stream.ReadExactly(pixels);
    var image = new Frame(320, 320, pixels);
    var menu = image.OpenedMenu(new Point(210, 282), new Frame(320, 320, new byte[320 * 320]), 666, out _)!;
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
            var previousNode = frame.SelectedVideo(frame.Editor());
            Check(previousNode == new Rectangle(737, 691, 88, 53) &&
                frame.NextBlank(previousNode.Value, new()) == new Point(865, 691),
                $"recording {t}s same next position before and after thumbnail reflow");
            var markers = frame.LeadingMarkers(frame.Editor()).ToArray();
            Check(markers.Count(m => m.Caret == new Point(557, 1053)) == (t == 16 ? 0 : 1), $"recording {t}s lawn pending vs chip");
            if (t == 0)
            {
                foreach (double scale in new[] { .9, 1, 1.2, 1.25, 1.5 })
                {
                    var zoomed = Resize(frame, scale);
                    var box = zoomed.Editor();
                    var scaled = zoomed.LeadingMarkers(box).ToArray();
                    Check(scaled.Length == 6, $"zoom {scale} locate all six");
                    var names = scaled.Select(m => MarkerResolver.Local(m, box, pad => ocr.Read(zoomed, m.Label, pad))).ToArray();
                    Console.WriteLine(string.Join(" / ", names));
                    Check(names[0] == "上段尾帧" && names[1] == "许曼妮" && names[2] == "心腹佣人" &&
                        names[3] == "林知夏" && names[5] == lawn && (names[4] == "周婶" || names[4] == null),
                        $"zoom {scale} read names or defer difficult short label");
                }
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
        var anchor = new Point(t == 14 ? 555 : 515, t switch { 2 => 957, 6 => 981, 8 => 1005, _ => 1053 });
        var menu = frame.Menu(anchor);
        if (t is 2 or 6 or 8 or 14)
        {
            var prior = new Frame(1424, 1326, File.ReadAllBytes(Path.Combine(args[0], $"test{(t == 2 ? 0 : 4)}.gray")));
            menu = frame.OpenedMenu(anchor, prior, prior.Editor().Width, out var issue);
            Check(menu != null && issue == null, $"recording {t}s isolate new caption and rows");
        }
        if (menu != null)
        {
            string name = t switch { 2 => "许曼妮", 6 => "心腹佣人", 8 => "林知夏", 14 => "庄园海选草坪", _ => throw new Exception() };
            var original = new Frame(1424, 1326, File.ReadAllBytes(Path.Combine(args[0], "test0.gray")));
            var marker = original.LeadingMarkers(original.Editor()).Single(m => m.Caret.Y == anchor.Y);
            var prompt = PromptGlyphs.Capture(original, original.Editor(), new Target(name, marker.Caret));
            var rows = await PopupReader.Read(frame, menu, name, r => ocr.Read(frame, r), (_, _) => Task.FromResult<string?>(null), default, prompt: prompt);
            if (t == 14)
            {
                var misread = await PopupReader.Read(frame, menu, name, _ => new Reading("庄园海选草评", .99),
                    (_, _) => Task.FromResult<string?>(null), default, prompt: prompt);
                Check(PopupSearch.Choice(name, misread, out _) == 0, "recorded pixels confirm lawn despite injected one-character error");
            }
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

static Frame Resize(Frame f, double factor)
{
    int w = (int)(f.Width * factor), h = (int)(f.Height * factor);
    var pixels = new byte[w * h];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double u = x / factor, v = y / factor;
            int l = Math.Min(f.Width - 2, (int)u), t = Math.Min(f.Height - 2, (int)v);
            double Blend(int row) => f.Gray[row * f.Width + l] * (1 - (u - l)) + f.Gray[row * f.Width + l + 1] * (u - l);
            pixels[y * w + x] = (byte)Math.Clamp(Blend(t) * (1 - (v - t)) + Blend(t + 1) * (v - t), 0, 255);
        }
    return new(w, h, pixels);
}

sealed class FakeCanvas(params string[] names) : ICanvas
{
    public List<string> Picked = [];
    public Func<string, Candidate[]>? OverrideMenu;
    public List<int> Opened = [];
    public int Dismissed;
    private int generation;
    private bool obscured;
    private readonly List<string> pending = names.ToList();
    public Task<Target[]> Scan(string[] ignore) =>
        obscured ? Task.FromResult(Array.Empty<Target>()) : Task.FromResult(pending.Select((name, i) => new Target(name, new(i, generation))).ToArray());
    public List<int> Timeouts = [];
    public Task<MenuResult> Open(Target item, int timeoutSeconds)
    {
        Timeouts.Add(timeoutSeconds);
        if (item.Caret.Y != generation) throw new Exception("stale point");
        Opened.Add(item.Caret.X);
        if (OverrideMenu != null) return Task.FromResult(new MenuResult(OverrideMenu(item.Name)));
        if (item.Name == "超时") obscured = true;
        if (item.Name == "超时") return Task.FromResult(new MenuResult([], "未检测到素材弹窗"));
        if (item.Name == "林小姚")
            return Task.FromResult(new MenuResult([new Candidate(item.Name, new(0, 0), VisualReading: "林小桃")]));
        string[] options = item.Name switch
        {
            "白沙湾村口晒谷场与村部办公室" or "白沙湾村口晒谷场与村部食堂" => ["白沙湾村口晒谷场与村部…"],
            "重名" => ["重名", "重名"],
            "缺失" => ["缺失-后缀"],
            "陆沉舟·冬装" => ["陆沉舟冬装"],
            "许清禾·冬装" => ["许清禾-冬装"],
            _ => [item.Name + "-后缀", item.Name]
        };
        return Task.FromResult(new MenuResult(options.Select((name, i) => new Candidate(name, new(i, 0))).ToArray()));
    }
    public Task<bool> Choose(Candidate item)
    {
        if (item.Name == "变动") { obscured = true; return Task.FromResult(false); }
        Picked.Add(item.Name);
        if (item.Name != "未替换") pending.RemoveAt(Opened.Last());
        generation++;
        return Task.FromResult(true);
    }
    public Task Dismiss() { obscured = false; Dismissed++; return Task.CompletedTask; }
}
