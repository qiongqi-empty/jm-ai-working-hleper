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

public static class References
{
    public static IEnumerable<(string Name, int Offset)> Parse(string text, string[] ignore)
    {
        foreach (Match match in Regex.Matches(text, @"@([^@：:\r\n\uFFFC]{1,80})："))
        {
            string name = match.Groups[1].Value;
            // Inline Markdown such as `@` followed by a heading and a colon
            // documents the symbol; the heading is not a material name.
            if (match.Index > 0 && text[match.Index - 1] == '`' && name[0] == '`') continue;
            if (name == name.Trim() && !ignore.Contains(name, StringComparer.Ordinal))
                yield return (name, match.Index);
        }
    }

    // Count full-width characters as two units. Do not promote a short
    // prefix or an unmarked substring to a match.
    internal static int DisplayUnits(string value) => value.Sum(c => c >= '\u2e80' ? 2 : 1);

    public static string? VisiblePrefix(string text) =>
        text.EndsWith('…') || text.EndsWith("...", StringComparison.Ordinal)
            ? text.TrimEnd('…', '.') : null;

    // A middle dot can disappear from either OCR crop. Ignore at most
    // one internal dot. Other separators, numbers and outfit names still matter.
    private static bool MissingDot(string longer, string shorter)
    {
        if (longer.Length != shorter.Length + 1) return false;
        int dot = longer.IndexOf('·');
        return dot > 0 && dot < longer.Length - 1 && !shorter.Contains('·') &&
            char.IsLetterOrDigit(longer[dot - 1]) && char.IsLetterOrDigit(longer[dot + 1]) &&
            longer.AsSpan(0, dot).SequenceEqual(shorter.AsSpan(0, dot)) &&
            longer.AsSpan(dot + 1).SequenceEqual(shorter.AsSpan(dot));
    }

    public const int DotMatch = 3;
    public static int Rank(string name, string candidate)
    {
        if (candidate == name) return 4;
        if ((MissingDot(name, candidate) || MissingDot(candidate, name)) &&
            VisiblePrefix(candidate) == null && VisiblePrefix(name) == null) return DotMatch;
        if (candidate.StartsWith(name + "_智能", StringComparison.Ordinal) &&
            Regex.IsMatch(candidate[name.Length..], @"\A_智能超清 *4[kK]\z")) return 2;

        string? visible = VisiblePrefix(candidate);
        if (visible == null) return 0;
        // A short name and the full 4K suffix fit the list. Do not turn
        // 柳如烟_智能… (e.g. a different costume) into an export by guessing.
        if (DisplayUnits(name) < 14) return 0;
        if (visible.StartsWith(name + "_智能", StringComparison.Ordinal) &&
            Regex.IsMatch(visible[name.Length..], @"\A_智能(?:超(?:清(?: *4)?)?)?\z")) return 1;

        if (DisplayUnits(name) < 18) return 0;
        int split = name.LastIndexOfAny(['_', '-', '－', '—', '·', '（', '(', '/', ' ']);
        if (visible == name + "_" || visible == name + "_智") return split < 0 ? 1 : 0;

        // A clipped original must be a strict prefix. If its entire name
        // is already visible, the dots hide a different extension.
        if (visible.Length >= name.Length || DisplayUnits(visible) < 18 ||
            !name.StartsWith(visible, StringComparison.Ordinal)) return 0;
        // Never infer across a hidden separator or from the actor alone.
        if (split >= 0 && (visible.Length <= split + 1 || DisplayUnits(visible[(split + 1)..]) < 6)) return 0;
        return 1;
    }

    public static int Unique(string name, IReadOnlyList<string> candidates)
    {
        int result = -1, best = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            int rank = Rank(name, candidates[i]);
            if (rank == 0 || rank < best) continue;
            result = rank == best ? -1 : i;
            best = rank;
        }
        return result;
    }

    public static bool IsCanvas(string address) =>
        Uri.TryCreate(address.Contains("://") ? address : "https://" + address, UriKind.Absolute, out var u) &&
        u.Scheme == "https" && u.IsDefaultPort && u.UserInfo == "" && u.Host == "jimeng.jianying.com" &&
        (u.AbsolutePath == "/ai-tool/ai-canvas" || u.AbsolutePath.StartsWith("/ai-tool/ai-canvas/", StringComparison.Ordinal));
}
