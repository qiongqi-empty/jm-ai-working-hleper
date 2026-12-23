using Assistant;
using Assistant.Core;
using System.Drawing;
using System.Text.Json;

static class BindingTests
{
    const string Original = "青禾·观景室礼装", Chosen = "青禾-观景厅礼服";
    static readonly Point Caret = new(152, 40);

    private sealed class Canvas(string read, params Candidate[] rows) : IEpisodeCanvas
    {
        public readonly List<Target> Opens = [];
        public readonly List<Candidate> Clicks = [];
        public string? Pasted;
        public bool Keep;
        public Task<Target[]> Scan(string[] ignore) => Task.FromResult<Target[]>(Clicks.Count == 0 || Keep ? [new(read, Caret)] : []);
        public Task<MenuResult> Open(Target item, int timeoutSeconds)
        {
            Opens.Add(item);
            return Task.FromResult(new MenuResult(rows));
        }
        public Task<bool> Choose(Candidate candidate) { Clicks.Add(candidate); return Task.FromResult(true); }
        public Task Dismiss() => Task.CompletedTask;
        public Task WaitForMenu() => Task.CompletedTask;
        public Task CreateVideo() => Task.CompletedTask;
        public Task PasteAndReturnToTop(string text) { Pasted = text; return Task.CompletedTask; }
        public Task ScrollReferences() => throw new Exception("unexpected scroll");
        public Task DoubleClickNext(NodeOffset offset) => throw new Exception("unexpected second node");
    }

    public static async Task Check(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(folder.FullName, Chosen + ".png");
            File.WriteAllText(file, "");
            File.WriteAllText(Path.Combine(folder.FullName, "青禾·冬装.jpg"), "");
            File.WriteAllText(Path.Combine(folder.FullName, "第1集.md"),
                $"第1段\n```text\n@{Original}：锁定。\n```\n第2段\n```text\n@{Original}：再次出现。\n```");
            var project = StoryProject.Load(folder.FullName);
            var shot = project.Shots.First();
            var matches = AssetFinder.Search(project.Images, Original, "");
            check(matches.Length == 2 && matches.First().Path == file && !project.Match(Original).Resolved &&
                !project.Choices.Any(), "two-character suggestion is first but never auto-bound");
            check(AssetFinder.Search(project.Images, Original, "冬装").Single().Name == "青禾·冬装" &&
                AssetFinder.Search(project.Images, Original, "不匹配").Length == 0, "filter suggestions by keyword");
            var pack = new StoryProject { Images = ["a/林青.png", "b/林青.png"] };
            check(!pack.Match("林青").Resolved && AssetFinder.Search(pack.Images, "林青", "").Length == 2,
                "keep distinct paths for duplicate archive names");
            pack.Bind("林青", pack.Images[1]);
            check(pack.Match("林青").Resolved && pack.Match("林青").Paths.Single() == pack.Images[1], "explicit archive choice");
            project.Bind(Original, file);
            project.UseFolder(folder.FullName);
            project = JsonSerializer.Deserialize<StoryProject>(JsonSerializer.Serialize(project))!;
            var snapshot = new AssetBindings(project);
            check(project.Shots.Count == 2 && project.Shots.All(s => project.Audit([s], []).Single() is { Resolved:true, Bound:true }) &&
                snapshot.Resolve(Original) == Chosen && snapshot.Resolve("林青") == "林青", "binding restored across shots and runs");
            Candidate old = new(Original, new(30, 40)), selected = new(Chosen, new(30, 85));
            var group = new Canvas(Original.Replace("·", ""), old, selected);
            bool complete = false;
            await new EpisodeRun(Library.BuiltIn(), 3, new(), snapshot).Run([shot], group, _ => {}, _ => complete = true, default);
            check(complete && group.Pasted == shot.Prompt && group.Opens.Single() is { Name: "青禾观景室礼装", PopupName: Chosen } &&
                group.Opens.Single().Caret == Caret && group.Clicks.Single() == selected, "verbatim paste, locate source with OCR divider loss, choose bound row");
            async Task<bool> Run(Canvas canvas, AssetBindings bindings)
            {
                var runner = new Runner(Library.BuiltIn(), canvas, _ => {}, default, bindings: bindings);
                await runner.Run();
                return runner.AllReplaced;
            }
            var single = new Canvas(Original, selected, old);
            check(await Run(single, snapshot) && single.Opens.Single().Name == Original && single.Opens.Single().PopupName == Chosen &&
                single.Clicks.Single() == selected, "standalone reference uses project binding");
            var drift = new Canvas(Original.Replace("·", ""), selected);
            check(await Run(drift, snapshot) && drift.Opens.Single().PopupName == Chosen, "standalone OCR divider loss keeps unique binding");
            project.Shots.Add(shot with { Prompt = shot.Prompt.Replace("·", "") });
            var conflict = new Canvas(Original.Replace("·", ""), selected);
            check(!await Run(conflict, new(project)) && conflict.Opens.Count == 0, "standalone ambiguous source never borrows binding");
            foreach (Candidate[] rows in new Candidate[][] { [old], [selected, selected], [selected with { VisualReading = Original }], [selected, new("", new(), true)] })
            {
                var ambiguous = new Canvas(Original, rows);
                check(!await Run(ambiguous, snapshot) && ambiguous.Clicks.Count == 0, "never fall back to source or ambiguous row");
            }
            var unchanged = new Canvas(Original, selected) { Keep = true };
            check(!await Run(unchanged, snapshot) && unchanged.Clicks.Count == 1, "verify disappearance of original marker after binding");
            File.Delete(file);
            var stale = new Canvas(Original, old);
            check(!project.Match(Original).Resolved && !await Run(stale, new(project)) && stale.Opens.Count == 0, "deleted file safely blocks the run");
            project.Choices.Remove(Original);
            check(!project.Match(Original).Bound && new AssetBindings(project).Resolve(Original) == Original &&
                snapshot.Resolve(Original) == Chosen, "unbind returns to original without changing active snapshot");
        }
        finally { folder.Delete(true); }
    }
}
