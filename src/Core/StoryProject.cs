using SharpCompress.Archives;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Assistant.Core;

public sealed record Shot(int Episode, int Number, string Title, string Prompt, string Source)
{
    [JsonIgnore] public string ProgressKey => $"{Source}::{Key}";
    [JsonIgnore] public string Key => $"{Episode}-{Number}";
    [JsonIgnore] public string Label => $"第 {Number:00} 段  {Title}";
    [JsonIgnore] public string[] Mentions => StoryProject.Mentions(Prompt);
}

public sealed record AssetMatch(string Name, string[] Paths)
{
    public string Status => Paths.Length switch { 0 => "缺图", 1 => "已匹配", _ => "同名待确认" };
    public override string ToString() => $"{Status}    {Name}    {string.Join("  /  ", Paths)}";
}

public sealed class StoryProject
{
    public List<Shot> Shots { get; init; } = [];
    public List<string> Images { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public Dictionary<string, string> Choices { get; init; } = [];
    public HashSet<string> Done { get; init; } = [];
    public string? AssetFolder { get; set; }
    private const string Numerals = "[0-9零〇一二两三四五六七八九十百千]+";
    private static readonly Regex Episode = new($@"第\s*({Numerals})\s*[集章话]|^\s*(?:ep\s*)?(\d+)(?=[_.\s-]|$)", RegexOptions.IgnoreCase);
    private static readonly Regex Segment = new($@"^(?:段\s*({Numerals})|第\s*({Numerals})\s*段)(?=$|[\s：:｜|、.·\-])");
    private static int Number(Match match)
    {
        string s = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        if (int.TryParse(s, out int value)) return value;
        int sum = 0, n = 0;
        foreach (char c in s)
        {
            int unit = c switch { '十' => 10, '百' => 100, '千' => 1000, _ => 0 };
            if (unit == 0) n = n * 10 + "零一二三四五六七八九".IndexOf(c switch { '两' => '二', '〇' => '零', _ => c });
            else { sum += Math.Max(1, n) * unit; n = 0; }
        }
        return sum + n;
    }

    public static string[] Mentions(string prompt)
    {
        // Preserve names with spaces when a colon explicitly delimits a reference.
        var names = new List<string>();
        foreach (Match m in Regex.Matches(prompt, @"(?<![a-zA-Z0-9])[@＠](?:([^@＠\r\n：:，,。；;]{1,80})[：:]|([^\s@＠：:，,。；;、=＝()（）【】]+))"))
        {
            string name = MarkerResolver.Clean(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            if (name.Length != 0) names.Add(name);
        }
        return names.ToArray();
    }

    public void Parse(string source, string text)
    {
        var file = Path.GetFileNameWithoutExtension(source);
        int episode = Number(Episode.Match(file)), segment = 0, blocks = 0;
        if (episode == 0) episode = 1;
        string title = "";
        bool fenced = false;
        var raw = new List<string>();
        var body = new List<string>();
        void Finish()
        {
            if (segment == 0) return;
            string prompt = string.Join("\n", blocks > 0 ? body : raw).Trim('\r', '\n');
            if (fenced || string.IsNullOrWhiteSpace(prompt))
                Warnings.Add($"{source} 第 {segment} 段缺少正文或代码块未闭合，未导入。");
            else
            {
                if (blocks > 1) Warnings.Add($"{source} 第 {segment} 段有多个代码块，仅取第一个。");
                Shots.Add(new(episode, segment, title, prompt, source));
            }
            segment = blocks = 0;
            raw.Clear(); body.Clear();
        }
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string key = line.Trim().TrimStart('#').Trim().Trim('*').Trim();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                if (fenced && segment != 0) blocks++;
                continue;
            }
            if (fenced) { if (blocks == 1) body.Add(line); continue; }
            bool heading = line.TrimStart().StartsWith('#');
            if (Segment.Match(key) is { Success: true } part)
            {
                Finish();
                segment = Number(part);
                title = key[part.Length..].Trim(' ', '｜', '|', ':', '：', '-');
            }
            else if ((heading || key.StartsWith('第')) && Episode.Match(key) is { Success: true } ep &&
                ep.Value.StartsWith('第') && (heading || ep.Length == key.Length))
            {
                Finish(); episode = Number(ep);
            }
            else if (segment != 0)
            {
                if (line.TrimStart().StartsWith("## ") && blocks > 0) Finish();
                else raw.Add(line);
            }
        }
        Finish();
    }

    public static bool IsImage(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".avif" or ".heic" or ".tif" or ".tiff";
    private static bool Script(string name) => Path.GetExtension(name).ToLowerInvariant() is ".md" or ".markdown" or ".txt";
    private static IEnumerable<string> Files(string folder) => Directory.EnumerateFiles(folder, "*",
        new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 15 });

    public static StoryProject Load(string path)
    {
        var project = new StoryProject();
        int entries = 0, bytes = 0;
        void Add(string name, Func<Stream> open)
        {
            if (++entries > 30000) throw new InvalidDataException("项目文件过多，请选择单个分镜目录。");
            name = name.Replace('\\', '/');
            if (name.Contains("__MACOSX/") || name.Split('/').Contains("..")) return;
            if (IsImage(name)) project.Images.Add(name);
            if (!Script(name)) return;
            using var stream = open();
            using var data = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = stream.Read(buffer)) > 0)
            {
                bytes += count;
                if (data.Length + count > 4 * 1024 * 1024 || bytes > 48 * 1024 * 1024)
                    throw new InvalidDataException("单个剧本上限 4 MB，全部正文上限 48 MB。");
                data.Write(buffer, 0, count);
            }
            data.Position = 0;
            using var reader = new StreamReader(data, new UTF8Encoding(false, true), true);
            try { project.Parse(name, reader.ReadToEnd()); }
            catch (DecoderFallbackException) { project.Warnings.Add($"{name} 编码无法读取，请转换为 UTF-8。"); }
        }
        if (Directory.Exists(path))
        {
            foreach (string f in Files(path)) Add(Path.GetRelativePath(path, f), () => File.OpenRead(f));
        }
        else if (Script(path)) Add(Path.GetFileName(path), () => File.OpenRead(path));
        else
        {
            using var archive = ArchiveFactory.OpenArchive(path);
            foreach (var item in archive.Entries)
                if (!item.IsDirectory && !item.IsEncrypted && item.Key != null)
                    Add(item.Key, () => item.OpenEntryStream());
        }
        if (project.Shots.Count == 0) throw new InvalidDataException("没有可读的段落。请检查集数和「段 01」或「第1段」标题，或将压缩包解压后选择分镜目录。");
        project.Shots.Sort((a, b) => (a.Episode, a.Number).CompareTo((b.Episode, b.Number)));
        foreach (var group in project.Shots.GroupBy(s => s.Key).Where(g => g.Count() > 1))
            project.Warnings.Add($"集段 {group.Key} 重复，请按文件选择版本。");
        return project;
    }

    public void UseFolder(string path)
    {
        var images = Files(path).Where(IsImage).Take(30001).ToList();
        if (images.Count > 30000) throw new InvalidDataException("图片超过 30000 张，请选择较小的素材目录。");
        Images.Clear(); Images.AddRange(images); Choices.Clear(); AssetFolder = path;
    }

    public AssetMatch Match(string name)
    {
        if (Choices.TryGetValue(name, out var file) && File.Exists(file)) return new(name, [file]);
        // File names are authoritative. Never guess based on a truncated prefix or similar glyph.
        var ranks = Images.Select(p => (path: p, label: Path.GetFileNameWithoutExtension(p)))
            .Select(x => (x.path, rank: References.Rank(name, x.label)))
            .Where(x => x.rank >= 2).ToList();
        int best = ranks.Count == 0 ? 0 : ranks.Max(x => x.rank);
        return new(name, ranks.Where(x => x.rank == best).Select(x => x.path).ToArray());
    }
}
