using SharpCompress.Archives;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Assistant.Core;

public sealed record Shot(int Episode, int Number, string Title, string Prompt, string Source)
{
    public int Occurrence { get; init; }
    [JsonIgnore] public string ProgressKey => Occurrence == 0 ? $"{Source}::{Key}" : $"{Source}::{Key}#{Occurrence}";
    [JsonIgnore] public string Key => $"{Episode}-{Number}";
    [JsonIgnore] public string Label => $"第 {Number:00} 段  {Title}";
    // Prompt is the imported text block or its edited body. Keep order and duplicates for execution.
    public string[] ReferenceNames(string[] ignore) =>
        References.Parse(Prompt, ignore).Select(m => MarkerResolver.Clean(m.Name)).ToArray();
}

public sealed record AssetMatch(string Name, string[] Paths, string? ManualPath = null)
{
    public bool Resolved => Paths.Length == 1;
    public bool Bound => ManualPath != null;
    public string Status => Bound ? (Resolved ? "已绑定" : "绑定失效") : Paths.Length switch
    {
        0 => "缺图", 1 => "已匹配", _ => "同名待确认"
    };
    public string Detail => Bound ? $"→ {Path.GetFileNameWithoutExtension(ManualPath)}" :
        Paths.Length switch { 0 => "点此查找相近素材", 1 => Paths[0], _ => $"{Paths.Length} 张同名图片，点此选择" };
    public override string ToString() => ManualPath ?? (Paths.Length > 0 ? string.Join("\n", Paths) : Detail);
}

public sealed class StoryProject : IJsonOnDeserialized
{
    public bool TextBlocksOnly { get; init; }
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

    public AssetMatch[] Audit(IEnumerable<Shot> shots, string[] ignore) => shots
        .SelectMany(shot => shot.ReferenceNames(ignore))
        .Distinct(StringComparer.Ordinal).Select(Match).ToArray();

    // Old projects used one key for every duplicate in a file. Its completion
    // cannot be assigned to a particular paragraph, so require a fresh review.
    void IJsonOnDeserialized.OnDeserialized() => SeparateDuplicates(true);

    private void SeparateDuplicates(bool restored = false)
    {
        foreach (var group in Shots.Select((shot, index) => (shot, index))
            .GroupBy(x => (x.shot.Source, x.shot.Key)).Where(g => g.Count() > 1))
        {
            if (group.All(x => x.shot.Occurrence > 0) && group.Select(x => x.shot.Occurrence).Distinct().Count() == group.Count())
                continue;
            int order = 0;
            foreach (var (shot, index) in group)
            {
                Done.Remove(shot.ProgressKey);
                Shots[index] = shot with { Occurrence = ++order };
            }
            Warnings.Add($"{group.Key.Source} 集段 {group.Key.Key} 在文件内重复，请修正段号再导入。" +
                (restored ? "旧进度无法区分，请重新核对。" : ""));
        }
    }

    public void Parse(string source, string text)
    {
        ParseBody(source, text);
        SeparateDuplicates();
    }

    private void ParseBody(string source, string text)
    {
        int episode = Number(Episode.Match(Path.GetFileNameWithoutExtension(source)));
        if (episode == 0) episode = 1;
        int segment = 0, level = 0, blocks = 0;
        string title = "", fence = "";
        bool capturing = false;
        var body = new List<string>();

        void Finish()
        {
            if (segment == 0) return;
            string prompt = string.Join("\n", body).Trim('\r', '\n');
            if (blocks == 0 || string.IsNullOrWhiteSpace(prompt))
                Warnings.Add($"{source} 第 {segment} 段没有完整、非空的 text 代码块，未导入。");
            else
            {
                if (blocks > 1) Warnings.Add($"{source} 第 {segment} 段有多个 text 代码块，仅取第一个。");
                Shots.Add(new(episode, segment, title, prompt, source));
            }
            segment = blocks = 0;
            body.Clear();
        }

        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string trimmed = line.Trim();
            // Track non-prompt fences as well, so examples inside them cannot start a segment.
            if (fence.Length > 0)
            {
                if (trimmed.Length >= fence.Length && trimmed.All(c => c == fence[0]))
                {
                    if (capturing) blocks++;
                    fence = "";
                    capturing = false;
                }
                else if (capturing && trimmed.StartsWith(fence, StringComparison.Ordinal) &&
                    trimmed[fence.Length..].Trim().Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    // A second opener before the closing fence can splice two segments together.
                    capturing = false;
                    body.Clear();
                }
                else if (capturing && blocks == 0) body.Add(line);
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                int width = trimmed.Length - trimmed.TrimStart(trimmed[0]).Length;
                fence = trimmed[..width];
                capturing = segment != 0 && fence[0] == '`' &&
                    trimmed[width..].Trim().Equals("text", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            int heading = trimmed.Length - trimmed.TrimStart('#').Length;
            string key = trimmed[heading..].Trim().Trim('*').Trim();
            if (Segment.Match(key) is { Success: true } part)
            {
                Finish();
                segment = Number(part);
                level = heading;
                title = key[part.Length..].Trim(' ', '｜', '|', ':', '：', '-');
            }
            else if ((heading > 0 || key.StartsWith('第')) && Episode.Match(key) is { Success: true } ep &&
                ep.Value.StartsWith('第') && (heading > 0 || ep.Length == key.Length))
            {
                Finish();
                episode = Number(ep);
            }
            else if (heading > 0 && heading <= level) Finish();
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
        var project = new StoryProject { TextBlocksOnly = true };
        int entries = 0, bytes = 0;
        void Add(string name, Func<Stream> open)
        {
            if (++entries > 30000) throw new InvalidDataException("项目文件过多，请选择单个分镜目录。");
            name = name.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Contains("__MACOSX/") || name.Split('/').Contains("..")) return;
            if (IsImage(name)) project.Images.Add(project.AssetFolder == null ? name : Path.Combine(project.AssetFolder, name));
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
            try { project.ParseBody(name, reader.ReadToEnd()); }
            catch (DecoderFallbackException) { project.Warnings.Add($"{name} 编码无法读取，请转换为 UTF-8。"); }
        }
        if (Directory.Exists(path))
        {
            project.AssetFolder = Path.GetFullPath(path);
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
        if (project.Shots.Count == 0) throw new InvalidDataException("没有可读的提示词。请检查「段 01」或「第1段」标题，以及段内以 ```text 开始、以 ``` 结束的独立行。");
        project.SeparateDuplicates();
        project.Shots.Sort((a, b) => (a.Episode, a.Number, a.Occurrence).CompareTo((b.Episode, b.Number, b.Occurrence)));
        foreach (var group in project.Shots.GroupBy(s => s.Key).Where(g => g.Select(s => s.Source).Distinct().Skip(1).Any()))
            project.Warnings.Add($"集段 {group.Key} 重复，请按文件选择版本。");
        return project;
    }

    public void UseFolder(string path)
    {
        var images = Files(path).Where(IsImage).Take(30001).ToList();
        if (images.Count > 30000) throw new InvalidDataException("图片超过 30000 张，请选择较小的素材目录。");
        ReplaceFolder(path, images);
    }

    public void ReplaceFolder(string path, IEnumerable<string> images)
    {
        if (!string.Equals(AssetFolder, path, StringComparison.OrdinalIgnoreCase)) Choices.Clear();
        Images.Clear();
        Images.AddRange(images);
        AssetFolder = path;
    }

    public bool Available(string path) => IsImage(path) && (Path.IsPathFullyQualified(path)
        ? File.Exists(path) : Images.Contains(path, StringComparer.Ordinal));

    public void Bind(string name, string path)
    {
        if (!Available(path) || !References.Valid(MarkerResolver.Clean(Path.GetFileNameWithoutExtension(path))))
            throw new InvalidDataException("图片已不可用或文件名无效，请重新选择。");
        Choices[name] = path;
    }

    public AssetMatch Match(string name)
    {
        if (Choices.TryGetValue(name, out var file)) return new(name, Available(file) ? [file] : [], file);
        // File names are authoritative. Never guess based on a truncated prefix or similar glyph.
        var ranks = Images.Select(p => (path: p, label: Path.GetFileNameWithoutExtension(p)))
            .Select(x => (x.path, rank: References.Rank(name, x.label)))
            .Where(x => x.rank >= 2 && (!Path.IsPathFullyQualified(x.path) || File.Exists(x.path))).ToList();
        int best = ranks.Count == 0 ? 0 : ranks.Max(x => x.rank);
        return new(name, ranks.Where(x => x.rank == best).Select(x => x.path).ToArray());
    }
}
