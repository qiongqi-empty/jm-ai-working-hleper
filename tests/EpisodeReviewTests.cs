using Assistant;
using Assistant.Core;
using System.Drawing;
using System.Text.Json;

static class EpisodeReviewTests
{
    public static async Task Run(Action<bool, string> check)
    {
        Duplicates(check);
        Backups(check);
        await Updates(check);
        await Nodes(check);
    }

    private static void Duplicates(Action<bool, string> check)
    {
        var story = new StoryProject();
        story.Parse("第一集.md", "第1段 甲\n```text\n甲\n```\n第1段 乙\n```text\n乙\n```");
        story.Parse("另一个版本.md", "第1段 甲\n```text\n甲\n```");
        var a = story.Shots[0];
        var b = story.Shots[1];
        story.Done.Add(a.ProgressKey);
        check(story.Warnings.Any(s => s.Contains("文件内重复")) && story.Shots.Count(s => story.Done.Contains(s.ProgressKey)) == 1,
            "#26 duplicate numbers in one file never share progress");
        story.Shots[1] = b with { Prompt = "edited" };
        story.Done.Remove(story.Shots[1].ProgressKey);
        StoryProject Reload() => JsonSerializer.Deserialize<StoryProject>(JsonSerializer.Serialize(story))!;
        var next = Reload();
        check(next.Shots[1].Prompt == "edited" && next.Done.SetEquals([next.Shots[0].ProgressKey]) &&
            !next.Done.Contains(next.Shots[1].ProgressKey) && next.Shots[2].ProgressKey == "另一个版本.md::1-1",
            "#26 editing and restart keep unique progress including a different source");
        story.Shots[0] = a with { Occurrence = 0 };
        story.Shots[1] = b with { Occurrence = 0 };
        story.Done.Clear();
        story.Done.Add(story.Shots[0].ProgressKey);
        story.Done.Add(story.Shots[2].ProgressKey);
        next = Reload();
        check(next.Done.SetEquals([next.Shots[2].ProgressKey]) && next.Shots.Select(s => s.ProgressKey).Distinct().Count() == 3,
            "#26 legacy ambiguous progress requires review without resetting other files");
    }

    private static void Backups(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var store = new PackStore(temp.FullName);
            var bundled = WorkflowPack.Bundled;
            string Json(int n, int minimum = 1) => JsonSerializer.Serialize(bundled with
                { Version = $"1.1.{n}", Build = bundled.Build + n, MinAppBuild = minimum }, Workflow.Json);
            void Install(int n) => store.Install(Json(n), bundled.Build + n, $"1.1.{n}");
            int Restart() => new PackStore(temp.FullName).Read(_ => { }).Build - bundled.Build;
            string primary = Path.Combine(temp.FullName, "official.json");
            string previous = Path.Combine(temp.FullName, "previous.json");
            foreach (string bad in new[] { "bad", Json(2, WorkflowPack.AppBuild + 1) })
            {
                Install(1); Install(2);
                File.WriteAllText(primary, bad);
                check(Restart() == 1, "#25 fallback loaded before update");
                Install(3);
                check(Restart() == 3, "#25 install over invalid primary");
                store.Rollback();
                check(Restart() == 1, "#25 rollback after update restores last usable build on restart");
                store.Rollback();
            }
            File.WriteAllText(primary, "bad");
            File.WriteAllText(previous, "bad");
            Install(3);
            store.Rollback();
            check(Restart() == 0, "#25 two corrupt files recover to bundled workflow");
        }
        finally { temp.Delete(true); }
    }

    private static async Task Updates(Action<bool, string> check)
    {
        var queue = new HubRefresh();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied = new List<string>();
        int calls = 0, active = 0, peak = 0;
        async Task<HubState> Sync(CancellationToken token)
        {
            int id = ++calls;
            peak = Math.Max(peak, ++active);
            if (id == 1) { started.SetResult(); await release.Task.WaitAsync(token); }
            active--;
            return new(id == 1 ? "A" : "B", [], null, null);
        }
        Task Refresh() => queue.Request(Sync, s => applied.Add(s.Id), e => throw e, default);
        var request = Refresh();
        await started.Task;
        var burst = Enumerable.Range(0, 10).Select(_ => Refresh()).ToArray();
        release.SetResult();
        await Task.WhenAll([request, ..burst]);
        check(peak == 1 && calls == 2 && applied.SequenceEqual(["B"]), "#29 concurrent sync burst discards stale A and loads B once");
        var waits = new List<int>();
        calls = 0;
        await queue.Request(_ => ++calls < 3 ? throw new HttpRequestException() : Task.FromResult(new HubState("C", [], null, null)),
            s => applied.Add(s.Id), _ => { }, default, (ms, _) => { waits.Add(ms); return Task.CompletedTask; });
        check(calls == 3 && waits.SequenceEqual([1000, 2000]) && applied.Last() == "C", "#29 bounded retry recovers without a new SSE event");
        using var stop = new CancellationTokenSource();
        calls = 0;
        await queue.Request(_ => { calls++; throw new HttpRequestException(); }, _ => throw new Exception(), _ => { },
            stop.Token, (_, ct) => { stop.Cancel(); return Task.FromCanceled(ct); });
        check(calls == 1, "#29 exit cancels retry");
    }

    private const string Dotted = "青禾·冬装", Plain = "青禾冬装";
    private sealed class Canvas(params string[] rows) : IEpisodeCanvas
    {
        public List<string> Events = [];
        public string[] Markers = [Plain];
        public bool BlockTop, Duplicate, Transient, Residual, BelowFold, Unclear;
        private int afterClick;
        public IReadOnlyList<int> Unreadable { get; private set; } = [];
        private Task Mark(string s) { Events.Add(s); return Task.CompletedTask; }
        public Task WaitForMenu() => Mark("menu");
        public Task CreateVideo() => Mark("video");
        public Task PasteAndReturnToTop(string text)
        {
            Events.Add("paste");
            if (BlockTop) throw new InvalidOperationException("not at top");
            return Mark("top");
        }
        public Task DoubleClickNext(NodeOffset offset) => Mark("next");
        public Task ScrollReferences() { BelowFold = false; return Mark("scroll"); }
        public Task<Target[]> Scan(string[] ignore)
        {
            Unreadable = Unclear ? [1] : [];
            if (Unclear) { Unclear = false; return Task.FromResult<Target[]>([]); }
            if (BelowFold) return Task.FromResult<Target[]>([]);
            if (Events.Contains("click"))
            {
                afterClick++;
                if (Transient && afterClick > 1) return Task.FromResult<Target[]>([new(Plain, default)]);
                if (Residual) return Task.FromResult<Target[]>([new("其他", default)]);
                return Task.FromResult<Target[]>([]);
            }
            return Task.FromResult(Markers.Select((m,i) => new Target(m, new(100, 20 * i))).ToArray());
        }
        public Task<MenuResult> Open(Target item, int timeoutSeconds)
        {
            Events.Add(item.Name + "=>" + item.PopupName);
            return Task.FromResult(new MenuResult(rows.Select((n,i) => new Candidate(n,new(10, i*20))).ToArray()));
        }
        public Task<bool> Choose(Candidate c) { Events.Add("click"); Events.Add(c.Name); return Task.FromResult(true); }
        public Task Dismiss() => Mark("dismiss");
    }

    private static async Task Nodes(Action<bool, string> check)
    {
        var group = new EpisodeRun(Library.BuiltIn(), 3, new());
        var shot = new Shot(1, 1, "", "@青禾·冬装：人物", "");
        async Task Execute(Canvas c) => await group.Run([c.Duplicate ? shot with { Prompt = shot.Prompt + "\n@青禾冬装：另一张" } : shot,
            new(1, 2, "", "没有引用", ""), new(1, 3, "", "第三段", "")], c, _ => {}, s => c.Events.Add(s.Key), default);
        foreach (var rows in new[] { new[]{ Dotted, Plain }, new[]{ Plain, Dotted } })
        {
            var c = new Canvas(rows);
            await Execute(c);
            check(c.Events.SequenceEqual(["menu","video","paste","top",Plain+"=>"+Dotted,"click",Dotted,"1-1",
                "next","menu","video","paste","top","1-2","next","menu","video","paste","top","1-3"]),
                "#28 resolve script original in either order and create three nodes in sequence");
        }
        foreach (var c in new[]{ new Canvas(Dotted){BlockTop=true}, new Canvas(Dotted){Duplicate=true,Markers=[Plain,Plain]},
            new Canvas(Dotted,Dotted), new Canvas(Dotted){Transient=true}, new Canvas(Dotted){Residual=true} })
        {
            try { await Execute(c); throw new Exception("unsafe completion"); }
            catch (InvalidOperationException)
            {
                check(!c.Events.Contains("1-1") && !c.Events.Contains("next") && c.Events.Count(e => e == "paste") == 1 &&
                    c.Events.Count(e => e == "click") == (c.Transient || c.Residual ? 1 : 0),
                    "failed top, conflicting OCR, duplicate option, transient dropout or residual marker blocks next node");
            }
        }
        var sole = new Canvas(Plain);
        await Execute(sole);
        check(sole.Events.Contains(Plain+"=>"+Dotted) && sole.Events.Contains(Plain),
            "#28 script priority preserves a unique separator-only fallback when unbound");
        var below = new Canvas(Dotted) { BelowFold = true };
        await Execute(below);
        check(below.Events.Count(e=>e=="scroll")==1 && below.Events.Last()=="1-3","first reference can be below verified opening prose");
        var repaint = new Canvas(Dotted) { Unclear = true };
        await Execute(repaint);
        check(!repaint.Events.Contains("scroll") && repaint.Events.Last()=="1-3","transient blank scan retries without wheel or duplicate paste");
    }
}
