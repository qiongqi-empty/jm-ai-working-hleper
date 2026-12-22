using System.Diagnostics;

namespace Assistant.Core;

public record MenuResult(Candidate[] Candidates, string? Reason = null);

// The first visible popup can contain a spinner, old suggestions or a partially
// loaded list. Keep polling the same click until a readable exact match arrives.
public static class PopupSearch
{
    public const int TimeoutMs = 4000;
    private const int IntervalMs = 120;

    public static string Describe(Candidate[] rows)
    {
        string names = string.Join("、", rows.Take(6).Select(c => c.Name.Length == 0 ?
            (c.Uncertain ? "未读清" : "较长项") : c.Name.Length <= 24 ? c.Name : c.Name[..24] + "…"));
        return $"候选 {rows.Length} 行，读出 {rows.Count(c => c.Name.Length != 0)} 行（{names}）。";
    }

    public static async Task<MenuResult> Wait(string name, Func<Task<Candidate[]?>> sample,
        CancellationToken token, Func<long>? milliseconds = null, Func<int, CancellationToken, Task>? delay = null)
    {
        var clock = Stopwatch.StartNew();
        milliseconds ??= () => clock.ElapsedMilliseconds;
        delay ??= Task.Delay;
        Candidate? previous = null;
        string reason = "未检测到素材弹窗";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var rows = await sample();
            token.ThrowIfCancellationRequested();
            long remaining = TimeoutMs - milliseconds();
            Candidate? current = null;
            if (rows is { Length: > 0 })
            {
                var matches = rows.Where(c => c.Name == name).ToArray();
                bool uncertain = rows.Any(c => c.Uncertain);
                if (matches.Length == 1 && !uncertain)
                {
                    current = matches[0];
                    if (remaining <= 0 || previous == current) return new(rows);
                }
                reason = Describe(rows) + (matches.Length > 1 ? "列表中有多个同名候选" :
                    uncertain ? "仍有未读清的候选，无法排除重名" : "未找到唯一同名项");
            }
            else if (rows != null) reason = "弹窗已出现，但候选名称仍未加载或无法读清";
            if (remaining <= 0) return new([], reason);
            previous = current;
            await delay((int)Math.Min(remaining, IntervalMs), token);
        }
    }
}
