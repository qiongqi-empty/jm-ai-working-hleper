using System.Diagnostics;

namespace Assistant.Core;

public record MenuResult(Candidate[] Candidates, string? Reason = null);

// The first visible popup can contain a spinner, old suggestions or a partially
// loaded list. Keep polling the same click until a readable exact match arrives.
public static class PopupSearch
{
    public const int TimeoutMs = 4000;
    private const int IntervalMs = 120;

    public static async Task<MenuResult> Wait(string name, Func<Task<Candidate[]?>> sample,
        CancellationToken token, Func<long>? milliseconds = null, Func<int, CancellationToken, Task>? delay = null)
    {
        var clock = Stopwatch.StartNew();
        milliseconds ??= () => clock.ElapsedMilliseconds;
        delay ??= Task.Delay;
        Candidate[]? previous = null;
        string reason = "未检测到素材弹窗";
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var rows = await sample();
            token.ThrowIfCancellationRequested();
            long remaining = TimeoutMs - milliseconds();
            if (rows is { Length: > 0 })
            {
                int matches = rows.Count(c => c.Name == name);
                if (matches == 1 && (remaining <= 0 || (previous != null && previous.SequenceEqual(rows))))
                    return new(rows);
                reason = matches > 1 ? "列表中有多个同名候选" : $"已读到 {rows.Length} 个候选，未找到唯一同名项";
            }
            else if (rows != null) reason = "弹窗已出现，但候选名称仍未加载或无法读清";
            if (remaining <= 0) return new([], reason);
            previous = rows;
            await delay((int)Math.Min(remaining, IntervalMs), token);
        }
    }
}
