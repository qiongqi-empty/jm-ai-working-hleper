using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Assistant.Core;

public record RecognitionPolicy(double Minimum, int PollMs, int StableMs, string Dividers, string[] Confusions, double[] ReviewMargins, double[] ConfusionMargins, int ConfirmAttempts, int ConfirmDelayMs)
{
    public static RecognitionPolicy Current => WorkflowPack.Active.Recognition;
}

public record EpisodeGroup(string Name, string Reference, string[] MenuLabels, string[] Placeholder,
    int PanelTimeoutMs, int ScrollTicks, double GapRatio);

public record WorkflowPack(int Schema, string Version, int Build, int MinAppBuild, Workflow[] Definitions,
    RecognitionPolicy Recognition, EpisodeGroup Group)
{
    private static readonly Version Software = typeof(WorkflowPack).Assembly.GetName().Version!;
    public static readonly int AppBuild = checked(Software.Major * 1_000_000 + Software.Minor * 1_000 + Software.Build);
    public const int Limit = 512 * 1024;
    private static readonly Lazy<WorkflowPack> factory = new(() =>
    {
        using var input = typeof(WorkflowPack).Assembly.GetManifestResourceStream("official.json")!;
        using var reader = new StreamReader(input);
        return Parse(reader.ReadToEnd());
    });
    public static WorkflowPack Bundled => factory.Value;
    // Set only at startup or between batches. Never change a running workflow under the mouse.
    private static WorkflowPack? active;
    public static WorkflowPack Active => active ?? Bundled;
    public static void Activate(WorkflowPack pack) => active = pack;
    public static WorkflowPack Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > Limit) throw new InvalidDataException("工作流包过大。");
        var pack = JsonSerializer.Deserialize<WorkflowPack>(json, Workflow.Json)
            ?? throw new InvalidDataException("工作流包为空。");
        var r = pack.Recognition;
        var g = pack.Group;
        static bool Margins(double[] values) => values.Length is >= 2 and <= 6 &&
            values.Distinct().Count() == values.Length && values.All(m => m is >= .1 and <= .75);
        if (!Margins(r.ReviewMargins) || !Margins(r.ConfusionMargins) ||
            r.ConfirmAttempts is < 2 or > 10 || r.ConfirmDelayMs is < 100 or > 1000 ||
            pack.Schema != 1 || pack.Build < 1 || !Regex.IsMatch(pack.Version, @"\A\d+\.\d+\.\d+\z") ||
            pack.MinAppBuild < 1 || pack.MinAppBuild > AppBuild || pack.Definitions.Length is < 1 or > 12 ||
            pack.Definitions.Any(w => w == null || !w.Id.StartsWith("jimeng.", StringComparison.Ordinal)) ||
            pack.Definitions.Select(w => w.Id).Distinct().Count() != pack.Definitions.Length ||
            g.Reference != "jimeng.reference" || !pack.Definitions.Any(w => w.Id == g.Reference) ||
            g.Name.Length is < 1 or > 30 || g.MenuLabels.Distinct().Count() != 4 || g.MenuLabels.Length != 4 || g.MenuLabels[2] != "视频" ||
            g.MenuLabels.Concat(g.Placeholder).Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 20) ||
            g.Placeholder.Distinct().Count() != g.Placeholder.Length || g.Placeholder.Length is < 2 or > 20 || g.PanelTimeoutMs is < 1000 or > 30000 ||
            g.ScrollTicks is < 5 or > 100 || g.GapRatio is < .2 or > 2 ||
            r.Minimum is < .7 or > 1 || r.PollMs is < 80 or > 500 || r.StableMs is < 400 or > 2000 ||
            r.Dividers.Length is < 1 or > 80 || r.Dividers.Any(c => !(char.IsPunctuation(c) || char.IsSymbol(c))) ||
            r.Confusions.Length > 5000 || r.Confusions.Any(x => x == null || x.Length != 2))
            throw new InvalidDataException("工作流包不兼容或参数超出范围，请检查软件版本和工作流配置。");
        foreach (var w in pack.Definitions) Workflow.Parse(JsonSerializer.Serialize(w, Workflow.Json));
        return pack;
    }
}

public sealed class PackStore(string directory)
{
    private string PathOf(string name) => Path.Combine(directory, name + ".json");
    private static WorkflowPack? External(string file, Action<string> log)
    {
        if (!File.Exists(file)) return null;
        try
        {
            if (new FileInfo(file).Length > WorkflowPack.Limit) throw new InvalidDataException("工作流文件过大。");
            var pack = WorkflowPack.Parse(File.ReadAllText(file));
            return pack.Build > WorkflowPack.Bundled.Build ? pack : null;
        }
        catch (Exception ex)
        {
            log($"工作流包读取失败，尝试恢复。{ex.Message}");
            return null;
        }
    }

    public WorkflowPack Read(Action<string> log) =>
        External(PathOf("official"), log) ?? External(PathOf("previous"), log) ?? WorkflowPack.Bundled;

    public WorkflowPack Install(string json, int build, string version)
    {
        var next = WorkflowPack.Parse(json);
        var path = PathOf("official");
        var primary = External(path, _ => { });
        var current = primary ?? External(PathOf("previous"), _ => { }) ?? WorkflowPack.Bundled;
        if (next.Build != build || next.Version != version || build <= current.Build)
            throw new InvalidDataException("工作流版本或构建号不匹配，已保留原版本。");
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, json);
            // When running from previous.json, leave that last good copy untouched.
            if (primary != null) File.Replace(temp, path, PathOf("previous"));
            else File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
        return next;
    }

    public void Rollback()
    {
        var path = PathOf("official");
        var backup = PathOf("previous");
        if (External(backup, _ => { }) != null) File.Move(backup, path, true);
        else
        {
            File.Delete(backup);
            File.Delete(path);
        }
    }
}
