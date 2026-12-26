using Assistant;
using Assistant.Core;

// Optional local simulation. The script never leaves the machine. Inject
// missing middle dots and competing spellings without logging user text.
static class EpisodeReplay
{
    public static async Task Run(string path)
    {
        var project = StoryProject.Load(path);
        var workflow = Library.BuiltIn();
        var episodes = project.Shots.GroupBy(s => s.Episode).ToArray();
        var results = await Task.WhenAll(episodes.Select(async group =>
        {
            var shots = group.ToArray();
            var canvas = new Canvas(shots, workflow.Ignore);
            var run = new EpisodeRun(workflow, 3, new());
            await run.Run(shots, canvas, _ => { }, canvas.Complete, default);
            if (canvas.Completed != shots.Length || canvas.Next != shots.Length - 1 ||
                canvas.Clicks != shots.Sum(s => s.ReferenceNames(workflow.Ignore).Length))
                throw new Exception("Incorrect final counts");
            return canvas;
        }));
        Console.WriteLine($"Simulated {episodes.Length} episodes, {results.Sum(c => c.Completed)} shots, " +
            $"{results.Sum(c => c.Clicks)} selections, {results.Sum(c => c.Next)} next nodes, {results.Sum(c => c.Scrolls)} scrolls.");
    }

    private sealed class Canvas(Shot[] shots, string[] ignore) : IEpisodeCanvas
    {
        public int Completed, Next, Clicks, Scrolls;
        private Queue<string[]> pages = new();
        private List<string> visible = [];
        private string stage = "menu";
        private void Step(string expected, string next)
        {
            if (stage != expected) throw new Exception($"Expected {expected}, found {stage}");
            stage = next;
        }
        public Task WaitForMenu() { Step("menu", "create"); return Task.CompletedTask; }
        public Task CreateVideo() { Step("create", "paste"); return Task.CompletedTask; }
        public Task PasteAndReturnToTop(string text)
        {
            Step("paste", "top");
            if (shots[Completed].Prompt != text) throw new Exception("Prompt changed");
            pages = new(shots[Completed].ReferenceNames(ignore).Chunk(4));
            visible = pages.Count == 0 ? [] : [..pages.Dequeue()];
            return Task.CompletedTask;
        }
        public Task ScrollReferences()
        {
            Step("top", "top");
            if (visible.Count != 0) throw new Exception("Skipped visible markers");
            visible = [..pages.Dequeue()];
            Scrolls++;
            return Task.CompletedTask;
        }
        public Task<Target[]> Scan(string[] ignored)
        {
            Step("top", "top");
            return Task.FromResult(visible.Select((name,i) =>
                new Target(name.Replace("·", ""), new(50, 40 + i * 24))).ToArray());
        }
        public Task<MenuResult> Open(Target item, int timeoutSeconds)
        {
            Step("top", "popup");
            if (item.Caret.Y != 40 + (visible.Count - 1) * 24 || item.PopupName != visible.Last())
                throw new Exception("Wrong prompt location or option target");
            Candidate original = new(visible.Last(), new(20,30));
            Candidate other = new(item.Name, new(20,60));
            return Task.FromResult(new MenuResult(item.Name == original.Name ? [original] :
                Clicks % 2 == 0 ? [other, original] : [original, other]));
        }
        public Task<bool> Choose(Candidate row)
        {
            Step("popup", "top");
            if (row.Name != visible.Last()) throw new Exception("Wrong choice");
            visible.RemoveAt(visible.Count - 1);
            Clicks++;
            return Task.FromResult(true);
        }
        public Task Dismiss() => throw new Exception("Unexpected dismissal");
        public void Complete(Shot shot)
        {
            Step("top", "next");
            if (shot != shots[Completed] || visible.Count + pages.Count != 0) throw new Exception("Premature completion");
            Completed++;
        }
        public Task DoubleClickNext(NodeOffset offset) { Step("next", "menu"); Next++; return Task.CompletedTask; }
    }
}
