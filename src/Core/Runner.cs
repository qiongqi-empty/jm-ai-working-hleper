using System.Drawing;

namespace Assistant.Core;

public record Target(string Name, Point Caret);
public record Candidate(string Name, Point Center, bool Uncertain = false);

public interface ICanvas
{
    Task<Target[]> Scan(string[] ignore);
    Task<MenuResult> Open(Target item);
    Task Choose(Candidate candidate);
    void Dismiss();
}

public sealed class Runner(Workflow workflow, ICanvas canvas, Action<string> progress, CancellationToken token)
{
    private int budget = 1500;
    private Target[] targets = [];
    private Target? current;
    private Candidate[] menu = [];
    private int successes, skipped, occurrence, freshCount;
    private bool selected;

    public async Task<string> Run()
    {
        await Execute(workflow.Flows["main"]);
        if (targets.Length == 0) return "未识别到标记。若有漏项，请将缩放调至 100% 并显示完整行。";
        return $"发现 {targets.Length} 项，已引用 {successes} 项，跳过 {skipped} 项。";
    }

    private async Task Execute(Step[] steps)
    {
        foreach (var step in steps)
        {
            token.ThrowIfCancellationRequested();
            if (--budget < 0) throw new InvalidOperationException("达到本次运行的步骤上限。");
            switch (step.Op)
            {
                case "call":
                    await Execute(workflow.Flows[step.Flow!]);
                    break;
                case "if":
                    bool test = step.When switch
                    {
                        "found" => targets.Length > 0,
                        "menu" => menu.Length > 0,
                        "selected" => selected,
                        _ => false
                    };
                    await Execute(test ? step.Body! : step.Else ?? []);
                    break;
                case "scan" when current == null:
                    targets = await canvas.Scan(workflow.Ignore);
                    progress($"本次扫描识别到 {targets.Length} 个待引用标记。");
                    if (targets.Length > 100) throw new InvalidOperationException("一次最多处理 100 个可见标记。");
                    break;
                case "report":
                    progress($"发现 {targets.Length} 个待引用标记。");
                    break;
                case "each" when current == null:
                    // Process from the end. Inserting a chip can reflow all later text.
                    for (int i = targets.Length - 1; i >= 0; i--)
                    {
                        token.ThrowIfCancellationRequested();
                        current = targets[i];
                        selected = false;
                        occurrence = targets.Take(i).Count(t => t.Name == current.Name);
                        await Execute(step.Body!);
                        if (menu.Length > 0) { canvas.Dismiss(); menu = []; }
                        if (!selected) skipped++;
                        current = null;
                    }
                    break;
                case "open" when current != null && !selected && menu.Length == 0:
                    var fresh = (await canvas.Scan(workflow.Ignore)).Where(t => t.Name == current.Name).ToArray();
                    if (fresh.Length <= occurrence)
                    {
                        progress($"「{current.Name}」已移出可见区域，跳过。");
                        break;
                    }
                    current = fresh[occurrence];
                    freshCount = fresh.Length;
                    progress($"正在匹配「{current.Name}」，等待候选加载（最多 {PopupSearch.TimeoutMs / 1000} 秒）。");
                    token.ThrowIfCancellationRequested();
                    var result = await canvas.Open(current);
                    menu = result.Candidates;
                    if (menu.Length == 0) progress($"「{current.Name}」等待 {PopupSearch.TimeoutMs / 1000} 秒，{result.Reason}，跳过。");
                    else progress($"「{current.Name}」{PopupSearch.Describe(menu)}");
                    break;
                case "choose" when menu.Length > 0 && current != null:
                    int index = References.Unique(current.Name, menu.Select(c => c.Name).ToList());
                    token.ThrowIfCancellationRequested();
                    if (index == -1)
                    {
                        progress($"「{current.Name}」没有唯一同名项，跳过。");
                        canvas.Dismiss();
                    }
                    else
                    {
                        await canvas.Choose(menu[index]);
                        progress($"已点击第 {index + 1} 行「{current.Name}」，正在核对引用。");
                        var remaining = await canvas.Scan(workflow.Ignore);
                        if (remaining.Count(t => t.Name == current.Name) >= freshCount)
                            throw new InvalidOperationException($"未确认「{current.Name}」已引用，已停止，请检查画布。");
                        successes++;
                        selected = true;
                    }
                    menu = [];
                    break;
                default:
                    throw new InvalidOperationException($"当前状态不能执行 {step.Op}。");
            }
        }
    }
}
