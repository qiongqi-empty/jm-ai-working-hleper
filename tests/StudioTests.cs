using Assistant;
using Assistant.Core;
using System.Drawing;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

static class StudioTests
{
    private static void PromptAudit(Action<bool, string> check)
    {
        var story = new StoryProject();
        var ignore = Library.BuiltIn().Ignore;
        story.Parse("第七集.md", """
            ## 素材清单与固定声明
            | 编号 | `@注册人名` | @清单道具：样例 |
            ```text
            @清单样例：参考
            ```
            ## 段 01｜开场
            @段前说明：无关
            ```json
            {"example":"@示例：说明"}
            ```
            ```
            @无标签：无关
            ```
            ```text
            @注册人名：模板
            @上段尾帧：参考
            @青禾·冬装：服装
            前景@借书卡：参考，另见@借书卡：复用
            @借书卡翻到最后一页，@青禾抬起头。
            @借书卡落地，旁白：门开了。
            @青禾站起。镜头：远景。
            | `@注册人名` | 备注：模板 |
            @没有冒号
            @英文:说明
            ＠全角：说明
            ```
            @段后备注：无关
            ## 段 02
            @纯说明：没有正文
            ## 素材清单
            ```text
            @表格：不归入上一段
            ```
            ## 段 03
              ``` TEXT
            @青禾：人物
              ```
            ```text
            @第二块：同段不重复导入
            ```
            ## 段 04
            ```text
            @未闭合：不要导入
            """.ReplaceLineEndings("\r\n"));
        check(story.Shots.Select(s => s.Key).SequenceEqual(["7-1", "7-3"]) && story.Warnings.Count == 3,
            "import only complete text blocks attached to a segment");
        var shot = story.Shots[0];
        check(shot.Prompt.Contains("@借书卡翻到最后一页") && !shot.Prompt.Contains("无关") &&
            shot.ReferenceNames(ignore).SequenceEqual(["青禾·冬装", "借书卡", "借书卡"]),
            "preserve action prose but ignore bare at signs, templates and non-workflow markers");
        story.Images.Add("人物/青禾-冬装.png");
        story.Images.Add("道具/借书卡.jpg");
        var audit = story.Audit(story.Shots, ignore);
        check(audit.Length == 3 && audit.Where(x => x.Paths.Length == 0).Select(x => x.Name).SequenceEqual(["青禾"]),
            "only real missing assets remain, deduplicate only for audit");
        var edited = shot with { Prompt = "@注\u200b册人名：模板\n@含 空格：道具\n@甲：图 @甲：图\n@甲从车里走出" };
        check(story.Audit([edited], [.. ignore, "含 空格"]).Single().Name == "甲" &&
            edited.ReferenceNames(ignore).SequenceEqual(["含 空格", "甲", "甲"]),
            "edited prompt and normalized workflow exclusions use the same parser");
        var notes = new StoryProject();
        notes.Parse("清单.txt", "第1段\n@清单：备注\n第2段\n```text\n  \n```\n第3段\n```markdown\n@示例：备注\n```");
        check(notes.Shots.Count == 0 && notes.Warnings.Count == 3, "no raw fallback for missing, empty or non-text blocks");
        var malformed = new StoryProject();
        malformed.Parse("缺尾.md", "## 段 1\n```text\n@坏段：未闭合\n## 段 2\n```text\n@乙：人物\n```\n## 段 3\n```text\n@丙：人物\n```");
        check(malformed.Shots.Single().Number == 3 && malformed.Warnings.Count == 1,
            "a missing fence never joins two prompts, subsequent segments still load");
        var wrapper = new StoryProject();
        wrapper.Parse("示例.md", "````markdown\n## 段 1\n```text\n@示例：\n```\n````");
        check(wrapper.Shots.Count == 0, "nested sample blocks cannot create segments");
    }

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
                Put("第一集.txt", "第一集\n第1段\n```text\n@丙：内容\n```\n第2段\n```text\n无引用\n```");
                Put("人物/乙-冬装.png", ""); Put("人物/甲-冬装.webp", "");
                Put("道具/丙.jpg", ""); Put("备选/丙.jpg", ""); Put("../甲.jpg", "");
            }
            var story = StoryProject.Load(source);
            check(story.Shots.Select(s => s.Key).SequenceEqual(["1-1", "1-2", "10-1", "10-2"]) &&
                story.Shots.Last().Prompt == "@甲：角色\n# 保留", "mixed ZIP, numeric ordering and verbatim text blocks");
            check(story.Match("甲").Paths.Length == 0 && story.Match("乙·冬装").Paths.Length == 1 &&
                story.Match("丙").Paths.Length == 2, "detect missing, duplicate and separator asset variants");
            story.Images.Add("甲_智能超清 4K.png");
            check(story.Match("甲").Paths.Length == 1, "full export matches a base name");
            PromptAudit(check);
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
            frame.Gray[next.Y * frame.Width + next.X] = 13;
            // Switch from the layout with a palette to a compact portrait
            // node. A bright inline @ alone used to veto the whole line.
            var edit = frame.Editor();
            void Paint(Rectangle part, byte value)
            {
                for (int y = part.Top; y < part.Bottom; y++)
                    Array.Fill(frame.Gray, value, y * frame.Width + part.Left, part.Width);
            }
            Paint(node, 13);
            var portrait = new Rectangle(484, edit.Top - edit.Width * 4 / 100 - 58, 32, 58);
            Paint(portrait, 28);
            Paint(new(portrait.Left, portrait.Top - 6, 10, 6), 32);
            Paint(new(portrait.Right, portrait.Top + 26, 6, 6), 32);
            var current = frame.SelectedVideo(edit);
            check(current is { } compact && Math.Abs(compact.Top - portrait.Top) <= 1 &&
                Math.Abs(compact.Width - portrait.Width) <= 1 && frame.NextBlank(compact, new())?.Y == compact.Top, $"compact portrait without palette at {scale}%");
            var line = field!.Value;
            int baseline = line.Top + line.Height / 2;
            Paint(new(line.Left + edit.Width * 37 / 100, baseline - 4, 8, 8), 165);
            check(frame.HasInk(line, 18) && frame.EmptyVideoEditor(Read) == line && !frame.HasVideoText(edit),
                $"inline @ permits focus without confirming paste at {scale}%");
            check(frame.EmptyVideoEditor((_, _) => "最多") == null, "icon and just one keyword cannot authorize paste");
            Paint(new(line.Left + 2, line.Top, 2, line.Height), 240);
            check(frame.EmptyVideoEditor(Read) == line && !frame.HasVideoText(edit),
                $"focused caret is not pasted text at {scale}%");
            Paint(new(line.Left + 20, baseline - 2, 20, 4), 160);
            check(frame.EmptyVideoEditor((_, _) => "最多参考") == null, "dim text outside @ still blocks paste");
            Paint(new(line.Left + 20, baseline - 2, 20, 4), 30);
            Paint(new(line.Right + 10, line.Bottom + 1, 30, 9), 240);
            check(frame.EmptyVideoEditor((_, _) => "最多参考") == null && frame.HasVideoText(edit),
                $"late body render outside the OCR crop blocks another paste at {scale}%");
            Paint(new(line.Right + 10, line.Bottom + 1, 30, 9), 30);
            Array.Fill(frame.Gray, (byte)240, line.Y * frame.Width + line.X, 30);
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
        bool verified = false;
        string missing = "订阅或后续同步通知";
        try
        {
            await client.Subscribe(async () =>
            {
                var state = await client.Sync(stop.Token);
                if (++events == 1) { Console.WriteLine("Subscribed"); return; }
                missing = string.Join("、", new[] { state.News.Length == 0 ? "公告" : null,
                    state.Release == null ? "软件" : null, state.Patch == null ? "工作流" : null }.OfType<string>());
                if (state.News.Length == 0 || state.Release == null || state.Patch == null) return;
                missing = "工作流下载和解析";
                using var data = new MemoryStream();
                await client.Download(state.Patch, true, data, stop.Token);
                var pack = WorkflowPack.Parse(Encoding.UTF8.GetString(data.ToArray()));
                if (pack.Build != state.Patch.Build || pack.Version != state.Patch.Version) throw new InvalidDataException();
                missing = "软件下载和校验";
                using var application = new MemoryStream();
                await client.Download(state.Release, false, application, stop.Token);
                missing = "错误摘要拒绝检查";
                try { await client.Download(state.Release with { Sha256 = new string('0', 64) }, false, Stream.Null, stop.Token); throw new Exception("hash"); }
                catch (InvalidDataException) { }
                stop.Token.ThrowIfCancellationRequested();
                verified = true;
                Console.WriteLine("Hub OK"); stop.Cancel();
            }, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (!verified) throw new InvalidDataException("后台联调未完成，缺少或未验证 " + missing);
    }
}
