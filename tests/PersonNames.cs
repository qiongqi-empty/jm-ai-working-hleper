using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class PersonNames
{
    private const string Actor = "柳如烟";
    private const string Dress = Actor + "_慈善晚宴高定礼服";
    private const string Export = Actor + "_智能超清 4K";
    private const string Red = Dress + "红色";
    private const string Blue = Dress + "蓝色";

    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        string[] variants = [Dress, Dress + "…", Red, Blue, Actor + "_…", Actor + "_智能…",
            Actor + "_智能机器人造型", Actor + "卧室", Actor + "-慈善晚宴", Actor + "（礼服）", Actor + "2"];
        check(References.Unique(Actor, variants) < 0, "never use an outfit, clipped short stem, number or location as the actor");
        check(References.Unique(Dress, [Actor, Red, Blue, Dress + "…", Dress + "_…", Actor + "_慈善…"]) < 0,
            "never use a shorter actor or longer subvariant as the requested dress");
        check(References.Unique(Red, [Blue, Dress + "…"]) == 1 &&
            References.Unique(Red, [Dress + "…", Dress + "…"]) < 0, "one inferred long outfit vs two identical clips");
        check(References.Unique(Red, [Actor + "_慈善晚宴高端礼服…", Dress + "蓝…", Dress, Dress.Replace('_', '-') + "…"]) < 0,
            "no correction of visible qualifier characters or separators");
        check(References.Unique(Dress, [Actor, Export, Dress + "_智能超清4k"]) == 2,
            "export suffix applies only to the complete requested variant");
        check(References.Unique("超长角色姓名有很多汉字_日常装", ["超长角色姓名有很多汉字…", "超长角色姓名有很多汉字_日…"]) < 0,
            "hidden variant or single qualifier character is insufficient");
        check(References.Unique(Actor, [Actor, Actor, Export]) < 0, "duplicate original cannot fall back to export");
        check(References.Unique(Actor, [Actor + "_智能超清4k", Export]) < 0, "duplicate export spellings");
        // Rotate the real name through all rows with similar alternatives on both sides.
        for (int i = 0; i <= variants.Length; i++)
        {
            var list = variants.Append(Export).ToList();
            list.Insert(i, Actor);
            check(References.Unique(Actor, list) == i, $"actor in mixed list at position {i + 1}");
        }

        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "costumes.gray.gz"));
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var scene = new Frame(320, 320, new byte[320 * 320]);
        stream.ReadExactly(scene.Gray);
        var menu = scene.OpenedMenu(new(210, 282), new Frame(320, 320, new byte[320 * 320]), 666, out _)!;
        Task<Candidate[]> Read(string name, Func<Rectangle, Reading>? recognize = null,
            Func<Rectangle, Point, string?>? accessible = null) =>
            PopupReader.Read(scene, menu, name, recognize ?? (r => reader.Read(scene, r)),
                (_, _) => Task.FromResult<string?>(null), default, accessible);
        var actor = await Read(Actor);
        check(PopupSearch.Choice(Actor, actor, out _) == 3 && actor[0].Name == Dress + "…",
            "pixel OCR keeps clipped dress separate and selects fourth-row original");
        check(PopupSearch.Choice(Actor, actor[..3], out _) == 2, "distinct clipped dress does not hide a full 4K export");
        check(PopupSearch.Choice(Actor, actor[..2], out _) == -1, "outfits alone are not an actor match");
        var dress = await Read(Dress);
        check(PopupSearch.Choice(Dress, dress, out _) == 1 && PopupSearch.Choice(Dress, dress[..1], out _) < 0,
            "second-row full costume beats longer clipped variant");
        var missing = await Read(Actor, _ => new Reading(Actor, .999));
        check(PopupSearch.Choice(Actor, missing, out _) == 3, "pixel width rejects a lost costume suffix");
        var contradicted = await Read(Actor, accessible: (r, _) => r == menu.Rows[3] ? Actor + "B" : null);
        check(PopupSearch.Choice(Actor, [contradicted[3]], out _) < 0, "browser veto even if OCR thought the actor was exact");

        async Task<(Candidate[] Rows, long Elapsed)> Poll(Func<long, Candidate[]> sample)
        {
            long now = 0;
            var result = await PopupSearch.Wait(Actor, () => Task.FromResult<Candidate[]?>(sample(now)),
                default, () => now, (ms, _) => { now += ms; return Task.CompletedTask; });
            return (result.Candidates, now);
        }
        var delayed = await Poll(t => t < 1700 ? actor[..3] : actor);
        check(delayed.Elapsed >= 1700 && PopupSearch.Choice(Actor, delayed.Rows, out _) == 3,
            "original arriving after export still wins");
        var noOriginal = await Poll(_ => actor[..3]);
        check(noOriginal.Elapsed is >= 2000 and < 2600 && PopupSearch.Choice(Actor, noOriginal.Rows, out _) == 2,
            "wait for the original before choosing a stable export");
        var conflict = await Poll(t => t < 1500 ? actor[..3] : [.. actor[..3], actor[2]]);
        check(conflict.Rows.Length == 0 && conflict.Elapsed == 4000, "late duplicate export vetoes click");
    }
}
