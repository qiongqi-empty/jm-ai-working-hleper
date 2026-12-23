using Assistant;
using Assistant.Core;
using System.Drawing;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

static class StudioTests
{
    public static async Task Check(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(folder.FullName, "story.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                void Put(string name, string value)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(value);
                }
                Put("分镜词/ep10.md", "# 第十章\n## 段 02｜室内\n```text\n@甲：角色\n# 保留\n```\n## 段 01\n```text\n@乙·冬装：场景\n```");
                Put("第一集.txt", "第一集\n第1段\n@丙：内容\n第2段\n无引用");
                Put("人物/乙-冬装.png", ""); Put("人物/甲-冬装.webp", "");
                Put("道具/丙.jpg", ""); Put("备选/丙.jpg", ""); Put("../甲.jpg", "");
            }
            var story = StoryProject.Load(source);
            check(story.Shots.Select(s => s.Key).SequenceEqual(["1-1", "1-2", "10-1", "10-2"]) &&
                story.Shots.Last().Prompt == "@甲：角色\n# 保留", "mixed ZIP, numeric ordering, plain text and verbatim code block");
            check(story.Match("甲").Paths.Length == 0 && story.Match("乙·冬装").Paths.Length == 1 &&
                story.Match("丙").Paths.Length == 2, "detect missing, duplicate and separator asset variants");
            story.Images.Add("甲_智能超清 4K.png");
            check(story.Match("甲").Paths.Length == 1 && StoryProject.Mentions("@甲：场景 @乙 @丙:人物").SequenceEqual(["甲", "乙", "丙"]), "full export and inline markers");
            var original = story.Shots[0];
            story.Done.Add(original.ProgressKey);
            var resumed = JsonSerializer.Deserialize<StoryProject>(JsonSerializer.Serialize(story))!;
            check(resumed.Done.Contains(original.ProgressKey) && !resumed.Done.Contains((original with { Source = "备选" }).ProgressKey),
                "progress is scoped to the script version and survives restart");
            var store = new PackStore(folder.FullName);
            var initial = WorkflowPack.Bundled;
            var patch = initial with { Build = initial.Build + 1, Version = "1.1.0", Recognition = initial.Recognition with { PollMs = 155 } };
            string Json(WorkflowPack p) => JsonSerializer.Serialize(p, Workflow.Json);
            store.Install(Json(patch), patch.Build, patch.Version);
            var old = new Entry(Library.BuiltIn(), "F10", true, false, true, "Ctrl+F8") { PopupTimeoutSeconds = 8 };
            var updated = Library.Merge([old], store.Read(_ => { }));
            check(updated.Count == 2 && updated.Single(x => x.IsReference) is { Key: "F10", Continuous: true, PopupTimeoutSeconds: 8 } &&
                store.Read(_ => { }).Recognition.PollMs == 155, "independent workflow update retains local settings");
            foreach (var bad in new[] { initial, patch, patch with { Build=patch.Build+1,MinAppBuild=WorkflowPack.AppBuild+1 },
                patch with { Build=patch.Build+1,Group=patch.Group with { GapRatio=99 } } })
            {
                try { store.Install(Json(bad), bad.Build, bad.Version); throw new Exception("invalid pack accepted"); }
                catch (InvalidDataException) { }
            }
            var newer = patch with { Build = patch.Build + 1, Version = "1.1.1" };
            store.Install(Json(newer), newer.Build, newer.Version);
            store.Rollback();
            check(store.Read(_ => { }).Build == patch.Build, "incompatible versions, downgrade prevention and rollback");
            File.WriteAllText(Path.Combine(folder.FullName, "official.json"), "bad");
            check(store.Read(_ => { }).Build == initial.Build, "corrupt external pack falls back to embedded workflows");
        }
        finally { folder.Delete(true); }

        using var compressed = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "nodes.gray.gz")), CompressionMode.Decompress);
        using var model = new LocalOcr();
        foreach (int scale in new[] { 80, 100, 125 })
        {
            var frame = new Frame(1000, 900, new byte[900000]);
            compressed.ReadExactly(frame.Gray);
            var video = frame.VideoRow(r => model.Read(frame, r).Text);
            check(video?.Contains(80 + scale / 2, 40 + (int)(scale * 1.34)) == true && frame.VideoRow(_ => "视频") == null,
                $"locate video via menu context at {scale}%");
            compressed.ReadExactly(frame.Gray);
            string Read(Frame f, Rectangle r) => model.Read(f, r).Text;
            var field = frame.EmptyVideoEditor(Read);
            check(field != null, $"dim empty placeholder via OCR at {scale}%");
            var node = frame.SelectedVideo(frame.Editor())!.Value;
            var next = frame.NextBlank(node, new())!.Value;
            check(next.Y == node.Top && next.X > node.Right + 30 && frame.NextBlank(node, new(8, -2)) == new Point(next.X + 8, next.Y - 2),
                $"same row, relative spacing and XY at {scale}%");
            frame.Gray[next.Y * frame.Width + next.X] = 28;
            check(frame.NextBlank(node, new()) == null && frame.NextBlank(node, new(1200, 0)) == null, "obstructed or offscreen blocks double click");
            Array.Fill(frame.Gray, (byte)240, field!.Value.Y * frame.Width + field.Value.X, 30);
            check(frame.EmptyVideoEditor(Read) == null, "occupied editor does not accept another paste");
        }
        var shots = new[] { new Shot(1, 1, "", "@甲：原文", ""), new Shot(1, 2, "", "第二段", "") };
        var group = new EpisodeRun(Library.BuiltIn(), 3, new());
        var fake = new FakeEpisode();
        await group.Run(shots, fake, _ => { }, s => fake.Events.Add(s.Key), default);
        check(fake.Events.SequenceEqual(["menu", "video", "@甲：原文", "open", "choose", "1-1", "next", "menu", "video", "第二段", "1-2"]),
            "group waits for first menu, creates video, pastes, calls reference, advances only after confirmation");
        fake = new FakeEpisode();
        await group.Run([shots[0] with { Prompt = "@甲：人物\n@乙：场景" }], fake, _ => { }, s => fake.Events.Add(s.Key), default);
        check(fake.Events.Count(e => e == "choose") == 2 && fake.Events.Contains("scroll") && fake.Events.Last() == "1-1",
            "scroll through ordered references before advancing");
        fake = new FakeEpisode();
        try { await group.Run([shots[0] with { Prompt = "@乙：人物" }], fake, _ => { }, _ => { }, default); throw new Exception("wrong name accepted"); }
        catch (InvalidOperationException) { check(!fake.Events.Contains("open"), "script mismatch blocks reference and completion"); }
        fake = new FakeEpisode { Missing = true };
        try { await group.Run(shots, fake, _ => { }, _ => { }, default); throw new Exception("skipped missing"); }
        catch (InvalidOperationException) { check(!fake.Events.Contains("next"), "unconfirmed reference blocks next node"); }
    }

    sealed class FakeEpisode : IEpisodeCanvas
    {
        public bool Missing, Done;
        private string name = "甲";
        public Task ScrollReferences() { Done = false; name = "乙"; return Mark("scroll"); }
        public List<string> Events = [];
        Task Mark(string s) { Events.Add(s); return Task.CompletedTask; }
        public Task WaitForMenu() => Mark("menu");
        public Task CreateVideo() => Mark("video");
        public Task PasteAndReturnToTop(string s) => Mark(s);
        public Task DoubleClickNext(NodeOffset o) => Mark("next");
        public Task<Target[]> Scan(string[] ignore) => Task.FromResult<Target[]>(Done ? [] : [new(name, default)]);
        public Task<MenuResult> Open(Target item, int timeoutSeconds)
        { Events.Add("open"); return Task.FromResult(new MenuResult(Missing ? [] : [new(name, default)])); }
        public Task<bool> Choose(Candidate candidate) { Events.Add("choose"); Done = true; return Task.FromResult(true); }
        public Task Dismiss() => Mark("dismiss");
    }

    public static async Task Hub(Uri server)
    {
        if (!server.IsLoopback) throw new InvalidDataException();
        using var client = new HubClient(server);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int events = 0;
        try
        {
            await client.Subscribe(async () =>
            {
                var state = await client.Sync(stop.Token);
                if (++events == 1) { Console.WriteLine("Subscribed"); return; }
                if (state.News.Length == 0 || state.Release == null || state.Patch == null) return;
                using var data = new MemoryStream();
                await client.Download(state.Patch, true, data, stop.Token);
                var pack = WorkflowPack.Parse(Encoding.UTF8.GetString(data.ToArray()));
                if (pack.Build != state.Patch.Build || pack.Version != state.Patch.Version) throw new InvalidDataException();
                using var application = new MemoryStream();
                await client.Download(state.Release, false, application, stop.Token);
                try { await client.Download(state.Release with { Sha256 = new string('0', 64) }, false, Stream.Null, stop.Token); throw new Exception("hash"); }
                catch (InvalidDataException) { }
                Console.WriteLine("Hub OK"); stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (events < 2) throw new Exception("no sync push");
    }
}
