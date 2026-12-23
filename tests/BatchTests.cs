using System.Text.Json;
using Assistant;
using Assistant.Core;

static class BatchTests
{
    public static async Task Run(Workflow workflow, Action<bool, string> check)
    {
        foreach (var zero in new[] { "\u202A", "\u00AD", "\u200B", "\u200C", "\u200D", "\u200E", "\u200F", "\u2060", "\uFEFF", " ", "" })
        {
            check(!References.Parse($"@{zero}：@{zero} 甲：@甲 {zero}：", []).Any() &&
                References.Unique(zero, [zero]) == -1 && PopupSearch.Choice(zero, [new("", default)], out _) == -1,
                $"blank name {JsonSerializer.Serialize(zero)} cannot match an unreadable row");
        }
        foreach (var hidden in new[] { "许清禾_冬…", "许清禾冬...", "许清禾·冬…", "许清禾—冬…" })
            check(PopupSearch.Choice("许清禾·冬装", [new("许清禾-冬装", default), new(hidden, default)], out _) < 0,
                $"a second clipped variant vetoes an otherwise unique divider {hidden}");
        const string raw = "甲\u200B乙";
        check(References.Parse($"前@{raw}：后", []).Single() == (raw, 1) &&
            !References.Parse($"前@{raw}：后", ["甲乙"]).Any(), "raw browser offsets, normalized ignore");
        Marker[] markers = [new(new(10, 10, 15, 15), new(25, 17)), new(new(10, 40, 15, 15), new(25, 47))];
        var first = await MarkerResolver.Combine([new("甲", new(25, 17), 1), new("乙", new(25, 47), 1)], markers,
            _ => throw new Exception("browser range read twice"), []);
        Target[] inline = [new("田", new(26, 18)), new("乙", new(26, 48)), new("丙", new(300, 78)),
            new("丙", new(301, 78)), new("丙", new(400, 78))];
        check(MarkerResolver.MergeInline(first, markers, inline, ["甲"], 760).Select(t => t.Name)
            .SequenceEqual(["乙", "丙", "丙"]), "two leading browser hits do not hide inline targets or restore ignored rows");
        var restored = await MarkerResolver.Combine([new("\u200B", markers[0].Caret)], [markers[0]],
            _ => Task.FromResult<string?>(raw), []);
        check(restored.Single().Name == "甲乙", "empty UIA range does not shadow a readable marker");
        check(MarkerResolver.MergeInline(first, markers, [], ["乙"], 760).Single().Name == "甲",
            "ignore still applies without Windows OCR");

        const string stem = "白沙湾村口晒谷场与村部";
        foreach (string suffix in new[] { "_冬景", "-夏景", "·傍晚", "（晴天）", "/夜景", " 附楼", "办公室二层" })
        foreach (bool reverse in new[] { false, true })
        {
            string[] names = [stem + suffix, stem + "办公室"];
            if (reverse) Array.Reverse(names);
            var canvas = new FakeCanvas(names) { OverrideMenu = _ => [new(stem + "…", default)] };
            await new Runner(workflow, canvas, _ => { }, default).Run();
            check(canvas.Picked.Count == 0 && canvas.Dismissed == 2, $"hidden sibling {suffix}, reverse={reverse}");
        }
        var literal = new FakeCanvas(stem + "_冬景", stem + "办公室");
        literal.OverrideMenu = s => [new(s, default)];
        await new Runner(workflow, literal, _ => { }, default).Run();
        check(literal.Picked.Count == 2, "full titles disambiguate identical clipped prefixes");

        (string target, string ignored, Candidate row)[] conflicts = [
            ("抱娃的渔民娘妇", "抱娃的渔民媳妇", new("抱娃的渔民娘妇", default, VisualReading: "抱娃的渔民媳妇")),
            ("许清禾·冬装", "许清禾-冬装", new("许清禾-冬装", default)),
            (stem + "办公室", stem + "_冬景", new(stem + "…", default)),
            ("甲", "甲_智能超清 4K", new("甲_智能超清 4K", default))
        ];
        foreach (var (target, ignored, row) in conflicts)
        foreach (bool exclude in new[] { false, true })
        {
            var canvas = new FakeCanvas(target) { OverrideMenu = _ => [row] };
            var result = await new Runner(workflow with { Ignore = exclude ? [ignored] : [] }, canvas, _ => { }, default).Run();
            check(exclude ? canvas.Picked.Count == 0 && canvas.Dismissed == 1 && result.Contains("忽略名单") :
                canvas.Picked.Count == 1, $"final ignore veto for {ignored}, exclude={exclude}");
        }

        var repeat = workflow with { Flows = new(workflow.Flows) { ["main"] = [.. workflow.Flows["main"], new("scan")] } };
        Workflow.ValidateDefinition(repeat);
        foreach (bool partial in new[] { false, true })
        {
            var runner = new Runner(repeat, new FakeCanvas(partial ? "缺失" : "甲", "乙"), _ => { }, default);
            string summary = await runner.Run();
            check(runner.AllReplaced == !partial && summary.Contains(partial ? "识别 2 项，已引用 1 项，跳过 1 项" :
                "识别 2 项，已引用 2 项，跳过 0 项"), $"terminal rescan preserves totals, partial={partial}");
        }
        var gate = new ContinuousGate();
        var initial = new Observation(5, "canvas", ["缺失", "乙", "乙"], 0);
        var batch = new Runner(workflow, new FakeCanvas(initial.Names), _ => { }, default);
        await batch.Run();
        var residual = batch.Remaining(5, "canvas")!;
        gate.Record(residual);
        var added = initial with { Names = ["缺失", "乙"] };
        check(residual.Names.SequenceEqual(["缺失"]) && !gate.Observe(residual) && !gate.Observe(residual) &&
            !gate.Observe(added) && gate.Observe(added), "partial success rearms a newly pasted occurrence");
        var stop = new CancellationTokenSource();
        var manual = new Runner(workflow, new FakeCanvas(initial.Names), _ => stop.Cancel(), stop.Token);
        try { await manual.Run(); throw new Exception("manual stop ignored"); }
        catch (OperationCanceledException) { gate.Record(manual.Remaining(5, "canvas")!); }
        check(!gate.Observe(initial) && !gate.Observe(initial) && !gate.Observe(residual) && !gate.Observe(initial) &&
            !gate.Observe(initial), "manual stop survives focus bounce and transient missing text");
        var empty = initial with { Names = [] };
        check(!gate.Observe(empty) && !gate.Observe(empty) && !gate.Observe(initial) && gate.Observe(initial),
            "stable clear and paste after a manual stop");
        gate = new();
        gate.StopBeforeScan(5);
        check(!gate.Observe(initial) && !gate.Observe(initial) && !gate.Observe(initial),
            "stop during first scan holds the next stable batch");
        var other = initial with { Url = "second" };
        check(!gate.Observe(other) && gate.Observe(other), "manual cancellation is scoped to the canvas");

        Step nested = new("report");
        for (int i = 1; i <= 15; i++)
        {
            nested = new("if", When: "found", Body: [nested]);
            if (i < 12) continue;
            var definition = workflow with { Id = "deep", Flows = new() { ["main"] = [nested] } };
            string json = JsonSerializer.Serialize(definition, Workflow.Json);
            if (i == 15)
            {
                try { Workflow.Parse(json); throw new Exception("import depth exceeded"); }
                catch (JsonException) { check(true, "import depth remains capped at 32"); }
                continue;
            }
            var list = new List<Entry> { new(Workflow.Parse(json), "F10", true, false) };
            var saved = JsonSerializer.Serialize(list, Workflow.Json);
            var loaded = JsonSerializer.Deserialize<List<Entry>>(saved, Workflow.Json)!;
            check(loaded.Single().Key == "F10" && JsonSerializer.Serialize(loaded, Workflow.Json) == saved,
                $"import and persist {i} nested conditions");
        }
    }
}
