using System.Drawing;

namespace Assistant.Core;

public record Target(string Name, Point Caret, int? AtX = null)
{
    public bool BrowserText { get; init; } = AtX.HasValue;
    public string? BoundName { get; init; }
    internal string? ScriptName { get; init; }
    public string PopupName => BoundName ?? ScriptName ?? Name;
}
public record Candidate(string Name, Point Center, bool Uncertain = false, string? VisualReading = null)
{
    internal OptionReview? Review { get; init; }
    internal IEnumerable<string> Readings => Review?.Names ?? (VisualReading == null ? [] : [VisualReading]);
    public bool WholeRowConfirmed { get; init; }
    public bool VerifiedBinding { get; init; }
    public bool Nearest { get; init; }
}

public interface ICanvas
{
    IReadOnlyList<int> Unreadable => [];
    Task<Target[]> Scan(string[] ignore);
    Task<MenuResult> Open(Target item, int timeoutSeconds);
    Task<bool> Choose(Candidate candidate);
    Task Dismiss();
}

public sealed class Runner(Workflow workflow, ICanvas canvas, Action<string> progress, CancellationToken token, Observation? expected = null,
    int popupTimeoutSeconds = PopupSearch.DefaultTimeoutSeconds, string[]? scriptNames = null, AssetBindings? bindings = null)
{
    // Reuse the validated ordered scan as the initial page. Locate still
    // re-reads before each click, including the first one.
    internal Target[]? EpisodePage { get; init; }
    internal int ConfirmedCount => successes;
    public bool AllReplaced => successes > 0 && skipped == 0 && pending is { Count: 0 } && scanIssue == null;
    private readonly string[] ignored = workflow.Ignore.Select(MarkerResolver.Clean).ToArray();
    private List<string>? pending;
    private int unreadableAtScan;
    private int Processed => successes + skipped;

    // Keep the scan baseline through cancellation. A single transient OCR
    // dropout must not rearm a failed item, only a confirmed replacement can.
    public Observation? Remaining(nint window, string url) =>
        pending == null ? null : new(window, url, pending.ToArray(), unreadableAtScan);

    private int budget = 1500;
    private Target[] targets = [];
    private Target? current;
    private Candidate[] menu = [];
    private int successes, skipped, occurrence, freshCount;
    private bool trackSeparator;
    private bool selected, batchProcessed;
    private int unreadableBefore;
    private string? scanIssue, lastIssue;

    private void Skip(string reason)
    {
        lastIssue = $"「{current!.Name}」{reason}";
        progress(lastIssue + "，跳过。");
    }

    public async Task<string> Run()
    {
        try { await Execute(workflow.Flows["main"]); }
        catch (InvalidOperationException ex) when (current != null)
        {
            throw new InvalidOperationException($"已引用 {successes} 项，跳过 {skipped} 项，在「{current.Name}」停止。{ex.Message}", ex);
        }
        if (Processed == 0 && targets.Length == 0) return scanIssue ?? "已找到提示词面板，当前可见区域没有待处理的 @名称：。请确认使用中文冒号并露出完整行。";
        string summary = $"识别 {(Processed == 0 ? targets.Length : Processed)} 项，已引用 {successes} 项，跳过 {skipped} 项。";
        if (Processed > 0 && pending is { Count: > 0 } && !batchProcessed)
            summary += $"末次扫描仍有 {pending.Count} 个待引用标记。";
        return summary + scanIssue + (lastIssue == null ? "" : lastIssue + "。");
    }

    private async Task<Target[]> Locate(Target item)
    {
        var scan = await canvas.Scan(workflow.Ignore);
        if (EpisodePage != null && (canvas.Unreadable.Count != 0 || scan.Length < pending!.Count ||
            pending.Where((name, i) => name != scan[i].Name &&
                !(trackSeparator && name == item.Name && !scan[i].BrowserText &&
                  References.SeparatorVariant(name, scan[i].Name))).Any())) return [];
        var matches = scan.Where(t => t.Name == item.Name).ToArray();
        if (matches.Length != 0 || !trackSeparator) return matches;
        // Rerendering after a previous click can change how a tiny mark
        // reads. Do not switch targets if the browser confirms a change.
        var alternatives = scan.Where(t => References.SeparatorVariant(item.Name, t.Name)).ToArray();
        if (alternatives.Length != 1 || alternatives[0].BrowserText) return [];
        return [alternatives[0] with { Name = item.Name }];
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
                    if (EpisodePage != null && pending != null)
                        throw new InvalidOperationException("整集引用中重复扫描会改变本页范围，已暂停。");
                    targets = EpisodePage ?? await canvas.Scan(workflow.Ignore);
                    if (bindings != null)
                        targets = targets.Select(t => t with { BoundName = bindings.Resolve(t) }).ToArray();
                    if (pending == null && expected != null && (canvas.Unreadable.Count != expected.Unreadable ||
                        !targets.Select(t => t.Name).SequenceEqual(expected.Names)))
                        throw new OperationCanceledException();
                    pending = targets.Select(t => t.Name).ToList();
                    unreadableAtScan = canvas.Unreadable.Count;
                    scanIssue = null;
                    selected = batchProcessed = false;
                    progress($"本次扫描识别到 {targets.Length} 个待引用标记。");
                    if (canvas.Unreadable.Count > 0)
                    {
                        string indices = string.Join("、", canvas.Unreadable.Take(6));
                        scanIssue = $"有 {canvas.Unreadable.Count} 个 @ 名称未读清（行首标记从上往下第 {indices} 个）。浏览器文本和本地识别均未能确认完整名称，请检查遮挡或断行。";
                        progress(scanIssue);
                    }
                    if (targets.Length > 100) throw new InvalidOperationException("一次最多处理 100 个可见标记。");
                    break;
                case "report":
                    progress($"发现 {targets.Length} 个待引用标记。");
                    break;
                case "each" when current == null:
                    batchProcessed = true;
                    // Process from the end. Inserting a chip can reflow all later text.
                    for (int i = targets.Length - 1; i >= 0; i--)
                    {
                        token.ThrowIfCancellationRequested();
                        current = targets[i];
                        selected = false;
                        occurrence = targets.Take(i).Count(t => t.Name == current.Name);
                        await Execute(step.Body!);
                        if (menu.Length > 0) { await canvas.Dismiss(); menu = []; }
                        if (!selected) skipped++;
                        current = null;
                        if (EpisodePage != null && !selected) break;
                    }
                    break;
                case "open" when current != null && !selected && menu.Length == 0:
                    if (current.PopupName.Length == 0 || ignored.Contains(current.PopupName))
                    {
                        Skip("绑定已失效、有歧义或在忽略名单中，请核对");
                        break;
                    }
                    trackSeparator = targets.Count(t => t.Name == current.Name ||
                        References.SeparatorVariant(current.Name, t.Name)) == 1;
                    var fresh = await Locate(current);
                    if (fresh.Length <= occurrence)
                    {
                        await Task.Delay(180, token);
                        fresh = await Locate(current);
                    }
                    if (fresh.Length <= occurrence)
                    {
                        Skip("重新扫描两次仍无法定位，请检查滚动位置或录屏遮挡");
                        break;
                    }
                    current = fresh[occurrence] with { BoundName = current.BoundName, ScriptName = current.ScriptName };
                    freshCount = fresh.Length;
                    unreadableBefore = canvas.Unreadable.Count;
                    if (current.Name != current.PopupName)
                        progress($"已定位提示词「{current.Name}」，按{(current.BoundName == null ? "剧本原名" : "绑定素材")}「{current.PopupName}」选择候选。");
                    progress($"正在匹配「{current.PopupName}」，等待候选加载（最多 {popupTimeoutSeconds} 秒）。");
                    token.ThrowIfCancellationRequested();
                    var result = await canvas.Open(current, popupTimeoutSeconds);
                    menu = result.Candidates;
                    if (menu.Length == 0)
                    {
                        Skip($"等待 {popupTimeoutSeconds} 秒，{result.Reason}");
                        // A failed row detector does not mean the overlay is gone.
                        await canvas.Dismiss();
                    }
                    else progress($"「{current.PopupName}」{PopupSearch.Describe(menu)}");
                    break;
                case "choose" when menu.Length > 0 && current != null:
                    int index = PopupSearch.Choice(current.PopupName, menu, out _);
                    token.ThrowIfCancellationRequested();
                    if (index == -1)
                    {
                        Skip("没有唯一可确认的匹配项");
                        await canvas.Dismiss();
                    }
                    else
                    {
                        var candidate = menu[index];
                        if (current.BoundName != null && current.Name != current.PopupName &&
                            (candidate.Name == current.Name || (candidate.Readings.Contains(current.Name) && !candidate.VerifiedBinding)))
                        {
                            Skip("候选仍为提示词原名，未确认绑定素材");
                            await canvas.Dismiss();
                            menu = [];
                            break;
                        }
                        if (ignored.Any(n => References.CouldReferTo(n, candidate.Name) ||
                            candidate.Readings.Any(raw => References.CouldReferTo(n, raw))))
                        {
                            Skip("候选名称或复核前的读数与忽略名单冲突");
                            await canvas.Dismiss();
                            menu = [];
                            break;
                        }
                        int rank = References.Rank(current.PopupName, candidate.Name);
                        if (rank is 1 or 2 or References.SeparatorMatch &&
                            (targets.Any(t => t.PopupName != current.PopupName && References.CouldReferTo(t.PopupName, candidate.Name)) ||
                             scriptNames?.Any(n => n != current.PopupName && References.CouldReferTo(n, candidate.Name)) == true))
                        {
                            Skip(rank switch
                            {
                                References.SeparatorMatch => "分隔符复核后与本批其他名称冲突",
                                2 => "4K 候选与本批其他素材名称相符",
                                _ => "省略名称与本批多个素材相符，无法确认完整名称"
                            });
                            await canvas.Dismiss();
                            menu = [];
                            break;
                        }
                        if (menu[index].VisualReading is { } original)
                        {
                            if (candidate.Readings.Any(raw =>
                                targets.Any(t => t.PopupName != current.PopupName && References.CouldReferTo(t.PopupName, raw)) ||
                                scriptNames?.Any(n => n != current.PopupName && References.CouldReferTo(n, raw)) == true))
                            {
                                Skip("候选读数与本批其他名称相符，无法排除近名素材");
                                await canvas.Dismiss();
                                menu = [];
                                break;
                            }
                            if (candidate.Review is { } review)
                            {
                                string rule = review.Match switch
                                {
                                    OptionMatch.Majority => "多数读数同名",
                                    OptionMatch.OneEdit => "唯一近名项，可能多字、漏字或错字，请复核",
                                    _ => "弹窗仅一项，已放宽匹配，请复核"
                                };
                                progress($"第 {index + 1} 行三次识别（{review.Description}），{rule}。");
                            }
                            else if (candidate.WholeRowConfirmed)
                                progress($"唯一候选初读为「{original}」，两次整行复读均确认「{current.PopupName}」。");
                            else if (candidate.VerifiedBinding)
                                progress($"第 {index + 1} 行读作「{original}」，已按绑定名「{current.PopupName}」核对字形。");
                            else if (menu[index].Nearest)
                                progress(original == current.PopupName
                                    ? $"第 {index + 1} 行为唯一低置信度同名项「{original}」，请复核引用。"
                                    : $"第 {index + 1} 行「{original}」为唯一近名项，备选字吻合「{current.PopupName}」，请复核引用。");
                            else progress($"第 {index + 1} 行读作「{original}」，经本机复核匹配「{current.PopupName}」。");
                        }
                        if (rank == References.SeparatorMatch)
                            progress($"第 {index + 1} 行「{menu[index].Name}」与「{current.PopupName}」仅分隔符不同（如间隔号或连字符），已确认唯一匹配。");
                        if (rank == 1) progress($"仅有一个可见前缀匹配「{menu[index].Name}」，隐藏部分无法核实，请复核引用。");
                        if (!await canvas.Choose(menu[index]))
                        {
                            Skip("候选列表发生变化或点击后未关闭，未确认替换");
                            await canvas.Dismiss();
                            menu = [];
                            break;
                        }
                        progress($"已点击第 {index + 1} 行「{menu[index].Name}」，正在核对引用。");
                        // Slow rendering may leave the old text visible after a
                        // click. Re-read only, never submit the same click twice.
                        int confirmations = 0;
                        for (int attempt = 0; attempt < RecognitionPolicy.Current.ConfirmAttempts; attempt++)
                        {
                            if (attempt > 0) await Task.Delay(RecognitionPolicy.Current.ConfirmDelayMs, token);
                            var remaining = await canvas.Scan(workflow.Ignore);
                            if (canvas.Unreadable.Count > unreadableBefore ||
                                remaining.Count(t => t.Name == current.Name ||
                                    (trackSeparator && References.SeparatorVariant(current.Name, t.Name))) != freshCount - 1)
                            {
                                confirmations = 0;
                                continue;
                            }
                            // A transient repaint cannot finish a shot and create the next node.
                            if (EpisodePage != null && ++confirmations < 2) continue;
                            if (EpisodePage != null) pending!.RemoveAt(pending.Count - 1);
                            else pending!.Remove(current.Name);
                            successes++;
                            selected = true;
                            break;
                        }
                        if (!selected)
                        {
                            Skip("已点击但未确认替换，请核对该行");
                            await canvas.Dismiss();
                        }
                    }
                    menu = [];
                    break;
                default:
                    throw new InvalidOperationException($"当前状态不能执行 {step.Op}。");
            }
        }
    }
}
