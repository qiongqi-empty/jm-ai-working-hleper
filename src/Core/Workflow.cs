using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Assistant.Core;

public record Step(string Op, string? Flow = null, string? When = null, Step[]? Body = null, Step[]? Else = null);

public record Workflow(int Version, string Id, string Name, string Description,
    string Hotkey, string Trigger, string[] Ignore, Dictionary<string, Step[]> Flows)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        MaxDepth = 32
    };

    public static Workflow Parse(string input)
    {
        if (input.Length > 65536) throw new InvalidDataException("工作流文件过大。");
        var w = JsonSerializer.Deserialize<Workflow>(input, Json) ?? throw new InvalidDataException("空工作流。");
        ValidateDefinition(w);
        return w;
    }

    public static void ValidateDefinition(Workflow w)
    {
        if (w.Version != 1 || !Regex.IsMatch(w.Id, @"\A[a-z][a-z0-9.-]{0,59}\z") ||
            string.IsNullOrWhiteSpace(w.Name) || w.Name.Length > 40 || w.Description.Length > 150 ||
            !Shortcuts.Valid(w.Hotkey) || w.Trigger is not ("hotkey" or "enter") ||
            !w.Flows.ContainsKey("main") || w.Flows.Count > 32 || w.Ignore.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("工作流版本、名称、触发方式、快捷键或入口无效。");

        var path = new HashSet<string>();
        int budget = 2000;
        void Visit(string? flow)
        {
            if (flow == null || !w.Flows.TryGetValue(flow, out var steps) || steps == null || !path.Add(flow))
                throw new InvalidDataException("子流程不存在或存在循环调用。");
            Validate(steps);
            path.Remove(flow);
        }
        void Validate(Step[] steps)
        {
            foreach (var s in steps)
            {
                if (--budget < 0 || s == null) throw new InvalidDataException("步骤过多或为空。");
                bool valid = s.Op switch
                {
                    "each" => s.Body != null && s.Else == null,
                    "if" => s.Body != null && s.When is "found" or "menu" or "selected",
                    "call" => s.Flow != null,
                    "scan" or "open" or "choose" or "report" => true,
                    _ => false
                };
                if (!valid || (s.Op != "call" && s.Flow != null) || (s.Op != "if" && s.When != null) ||
                    (s.Op is not ("each" or "if") && (s.Body != null || s.Else != null)))
                    throw new InvalidDataException("无法识别的步骤或参数。");
                if (s.Flow != null) Visit(s.Flow);
                if (s.Body != null) Validate(s.Body);
                if (s.Else != null) Validate(s.Else);
            }
        }
        foreach (string key in w.Flows.Keys) Visit(key);
    }
}

public static class Shortcuts
{
    public static bool Valid(string value) =>
        Regex.IsMatch(value, @"\A(Ctrl\+)?(Alt\+)?(Shift\+)?F([1-9]|1[0-2])\z") && value != "Alt+F4";
}

public static class References
{
    public static IEnumerable<(string Name, int Offset)> Parse(string text, string[] ignore)
    {
        foreach (Match match in Regex.Matches(text, @"@([^@：:\r\n\uFFFC]{1,80})："))
        {
            string name = match.Groups[1].Value;
            if (name == name.Trim() && !ignore.Contains(name, StringComparer.Ordinal))
                yield return (name, match.Index);
        }
    }

    public static int Unique(string name, IReadOnlyList<string> candidates)
    {
        int result = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (!string.Equals(candidates[i], name, StringComparison.Ordinal)) continue;
            if (result != -1) return -1;
            result = i;
        }
        return result;
    }

    public static bool IsCanvas(string address) =>
        Uri.TryCreate(address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out var u) &&
        u.Scheme == "https" && u.IsDefaultPort && u.UserInfo == "" && u.Host == "jimeng.jianying.com" &&
        (u.AbsolutePath == "/ai-tool/ai-canvas" || u.AbsolutePath.StartsWith("/ai-tool/ai-canvas/", StringComparison.Ordinal));
}
