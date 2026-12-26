namespace Assistant.Core;

public sealed record AssetSuggestion(string Path)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

// Fuzzy ordering is confined to the manual picker. It never authorizes a canvas click.
public static class AssetFinder
{
    private static string Key(string value) => new(MarkerResolver.Clean(value).Where(c =>
        !char.IsWhiteSpace(c) && !References.Separators.Contains(c)).Select(char.ToUpperInvariant).ToArray());

    public static AssetSuggestion[] Search(IEnumerable<string> images, string original, string query,
        CancellationToken cancellation = default)
    {
        string name = Key(original), filter = Key(query);
        var rows = new List<(AssetSuggestion Image, double Score)>();
        foreach (string path in images.Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!StoryProject.IsImage(path)) continue;
            var image = new AssetSuggestion(path);
            string label = Key(image.Name);
            if (label.Length == 0 || (filter.Length > 0 && !label.Contains(filter, StringComparison.Ordinal))) continue;
            double score = label == name ? 2 : Similarity(name, label);
            if (filter.Length > 0)
                score += label == filter ? 4 : label.StartsWith(filter, StringComparison.Ordinal) ? 1 : 0;
            rows.Add((image, score));
        }
        return rows.OrderByDescending(r => r.Score).ThenBy(r => r.Image.Path, StringComparer.Ordinal)
            .Take(40).Select(r => r.Image).ToArray();
    }

    private static double Similarity(string a, string b)
    {
        // Normalized edit distance plus a small bonus for a shared person or scene prefix.
        if (a.Length == 0 || a.Length > 80 || b.Length > 255) return 0;
        Span<int> costs = stackalloc int[a.Length + 1];
        for (int i = 0; i <= a.Length; i++) costs[i] = i;
        for (int j = 1; j <= b.Length; j++)
        {
            int diagonal = costs[0];
            costs[0] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int old = costs[i];
                costs[i] = Math.Min(Math.Min(costs[i - 1], old) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = old;
            }
        }
        int prefix = 0;
        while (prefix < Math.Min(a.Length, b.Length) && a[prefix] == b[prefix]) prefix++;
        return 1 - (double)costs[a.Length] / Math.Max(a.Length, b.Length) + .04 * Math.Min(4, prefix);
    }
}

// Snapshot once per run. An unavailable explicit choice must not silently fall back to the prompt.
public sealed class AssetBindings
{
    private readonly Dictionary<string, string> names = new(StringComparer.Ordinal);
    private readonly HashSet<string> originals = new(StringComparer.Ordinal);
    public static AssetBindings Empty { get; } = new();

    private AssetBindings() { }

    public AssetBindings(StoryProject project)
    {
        if (project.Choices.Count == 0) return;
        originals.UnionWith(project.Shots.SelectMany(s => s.ReferenceNames([])));
        originals.UnionWith(project.Choices.Keys);
        foreach (var (original, path) in project.Choices)
            names[original] = project.Available(path) ? MarkerResolver.Clean(Path.GetFileNameWithoutExtension(path)) : "";
    }

    public string Resolve(string name) => names.GetValueOrDefault(name, name);

    internal string Resolve(Target item)
    {
        if (item.BrowserText || originals.Count == 0) return Resolve(item.Name);
        // F9 has no script position. OCR can omit a divider, but a second
        // possible source with a different binding must block that inference.
        var possible = originals.Where(n => n == item.Name || References.SeparatorVariant(n, item.Name)).ToArray();
        if (!possible.Any(names.ContainsKey)) return item.Name;
        var choices = possible.Select(Resolve).Distinct().ToArray();
        return choices.Length == 1 ? choices[0] : "";
    }

    // Script order lets us recover a binding when OCR dropped a separator in the prompt.
    internal Target[] ForPage(string[] script, int offset, Target[] observed)
    {
        var page = new Target[observed.Length];
        var destinations = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < observed.Length; i++)
        {
            string read = observed[i].Name;
            string expected = script[offset + i];
            string desired = Resolve(expected);
            if (destinations.TryGetValue(read, out string? other) && other != desired)
                throw new InvalidOperationException("同一屏的标记读数相同但目标素材不同，请核对分隔符。");
            destinations[read] = desired;
            page[i] = observed[i] with { ScriptName = expected, BoundName = names.GetValueOrDefault(expected) };
        }
        return page;
    }
}
