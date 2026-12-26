using System.Diagnostics;

namespace Assistant.Core;

public record MenuResult(Candidate[] Candidates, string? Reason = null);

// The first visible popup can contain a spinner, old suggestions or a partially
// loaded list. Keep polling the same click until a readable exact match arrives.
public static class PopupSearch
{
    public const int DefaultTimeoutSeconds = 3;
    public const int MaxTimeoutSeconds = 60;
    public static bool ValidTimeout(int seconds) => seconds is >= 1 and <= MaxTimeoutSeconds;
    private static int IntervalMs => RecognitionPolicy.Current.PollMs;

    public static string Describe(Candidate[] rows)
    {
        string names = string.Join("、", rows.Take(6).Select(c => c.Name.Length == 0 ?
            (c.Uncertain ? "未读清" : "较长项") : c.Name.Length <= 24 ? c.Name : c.Name[..24] + "…"));
        string retry = rows.FirstOrDefault(r => r.Review?.Match == OptionMatch.Inconclusive)?.Review is { } review
            ? $"未确认行三次识别（{review.Description}）。" : "";
        return $"候选 {rows.Length} 行，读出 {rows.Count(c => c.Name.Length != 0)} 行（{names}）。{retry}";
    }

    public static int Choice(string name, Candidate[] rows, out bool uncertain)
    {
        int index = References.Unique(name, rows.Select(c => c.Name).ToArray());
        // Width can exclude an exact match but not another 4K export.
        uncertain = rows.Any(c => c.Uncertain) ||
            (index >= 0 && rows[index].Name != name && rows.Any(c => c.Name.Length == 0));
        if (rows.Length != 1 && rows.Any(c => c.Review?.Match == OptionMatch.Sole))
            uncertain = true;
        if (index >= 0 && References.SeparatorVariant(name, rows[index].Name))
        {
            // Another truncated row can hide the literal name. A visible
            // different outfit, however, does not make this row ambiguous.
            if (rows.Any(r => References.VisiblePrefix(r.Name) is { } stem &&
                References.SharesPrefix(name, stem)))
                uncertain = true;
        }
        if (index >= 0 && References.Rank(name, rows[index].Name) == 1)
        {
            string visible = References.VisiblePrefix(rows[index].Name)!;
            if (rows.Where((_, i) => i != index).Any(r =>
                References.SharesPrefix(r.Name, visible) ||
                (References.VisiblePrefix(r.Name) is { } other && References.SharesPrefix(visible, other))))
                uncertain = true;
        }
        return uncertain ? -1 : index;
    }

    private static string Difference(string target, Candidate[] rows)
    {
        for (int i = 0; i < rows.Length; i++)
        {
            string value = rows[i].Name;
            int missing = PromptGlyphs.MissingIndex(target, value);
            if (missing >= 0 && value.Length > 0)
                return $"第 {i + 1} 行比提示词少第 {missing + 1} 字「{target[missing]}」，无法确认同名";
            if (value.Length != target.Length || value == target || value.Any(char.IsSurrogate) || target.Any(char.IsSurrogate)) continue;
            int j = 0;
            while (value[j] == target[j]) j++;
            if (value.AsSpan(j + 1).SequenceEqual(target.AsSpan(j + 1)))
                return $"第 {i + 1} 行第 {j + 1} 字不同，提示词「{target[j]}」，候选「{value[j]}」，无法确认同名";
        }
        return "未找到唯一同名项";
    }

    public static async Task<MenuResult> Wait(string name, Func<Task<Candidate[]?>> sample,
        CancellationToken token, Func<long>? milliseconds = null, Func<int, CancellationToken, Task>? delay = null,
        int timeoutSeconds = DefaultTimeoutSeconds)
    {
        if (!ValidTimeout(timeoutSeconds)) throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
        int timeoutMs = timeoutSeconds * 1000;
        var clock = Stopwatch.StartNew();
        milliseconds ??= () => clock.ElapsedMilliseconds;
        delay ??= Task.Delay;
        Candidate? previous = null;
        long unchangedSince = 0;
        Candidate[]? previousRows = null;
        string reason = "未检测到素材弹窗";
        bool sawMultiple = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var rows = await sample();
            token.ThrowIfCancellationRequested();
            long remaining = timeoutMs - milliseconds();
            Candidate? current = null;
            if (rows is { Length: > 0 })
            {
                sawMultiple |= rows.Length > 1;
                int index = Choice(name, rows, out bool uncertain);
                if (sawMultiple && rows is [{ Review.Match: OptionMatch.Sole or OptionMatch.OneEdit }])
                {
                    index = -1;
                    uncertain = true;
                }
                if (index >= 0)
                {
                    current = rows[index];
                    if (current.Name != name || current.VisualReading != null)
                    {
                        // Let the exact original or a second variant load first.
                        // A changed list invalidates the earlier fallback decision.
                        long elapsed = milliseconds();
                        if (previous != current || previousRows == null || !previousRows.SequenceEqual(rows))
                            unchangedSince = elapsed;
                        else if (timeoutMs >= 2000 && elapsed >= 2000 && elapsed - unchangedSince >= RecognitionPolicy.Current.StableMs &&
                            (remaining <= 0 || (!current.Nearest && current.Review?.Match is not (OptionMatch.OneEdit or OptionMatch.Sole) &&
                                !References.SeparatorVariant(name, current.Name)))) return new(rows);
                    }
                    else if (remaining <= 0 || previous == current) return new(rows);
                }
                reason = Describe(rows) + (current != null && timeoutMs < 2000 ? "备选项需要至少 2 秒复核，请调高素材弹窗最长等待" :
                    current != null ? "备选列表尚未稳定，未确认唯一匹配" :
                    index < 0 && rows.Count(c => References.SeparatorVariant(name, c.Name)) > 1 ? "仅分隔符不同的候选有多项，无法唯一确认" :
                    !uncertain && index < 0 && rows.Any(c => References.Rank(name, c.Name) > 0) ? "列表中有多个同名候选" :
                    uncertain && !rows.Any(c => c.Uncertain && c.Name.Length > 0)
                        ? "存在未读清或同前缀候选，无法排除重名" : Difference(name, rows));
            }
            else if (rows != null) reason = "弹窗已出现，但候选名称仍未加载或无法读清";
            if (remaining <= 0) return new([], reason);
            previous = current;
            previousRows = rows;
            await delay((int)Math.Min(remaining, IntervalMs), token);
        }
    }
}
