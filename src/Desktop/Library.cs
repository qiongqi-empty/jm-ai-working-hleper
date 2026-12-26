using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Core;

namespace Assistant;

public record Entry(Workflow Definition, string Key, bool Enabled, bool Automatic, bool Continuous = false, string ToggleKey = "Ctrl+F9")
{
    public bool AllowSingleOption { get; init; } = true;
    public bool PackManaged { get; init; }
    // Keep v1 imports on their original timeout. Old settings lack this field.
    public int PopupTimeoutSeconds
    {
        get => !IsReference ? 4 : PopupSearch.ValidTimeout(field) ? field : PopupSearch.DefaultTimeoutSeconds;
        init;
    }

    public static bool TryPopupTimeout(string input, out int seconds) =>
        int.TryParse(input.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out seconds) && PopupSearch.ValidTimeout(seconds);

    [JsonIgnore]
    public bool IsReference => Definition.Id == "jimeng.reference";
    [JsonIgnore]
    public string Badge => Automatic ? "进入画布时" : Key == "" ? "无快捷键" : Key;
    [JsonIgnore]
    public string ToggleHint => ToggleKey == "" ? "未绑定开关键" : ToggleKey;
    [JsonIgnore]
    public string TriggerText => Continuous ? $"全自动 · {Badge}" : Badge;
}

internal static class Library
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "AIWorkAssistant", "Data");
    private static readonly string FileName = Path.Combine(Folder, "workflows.json");
    public static PackStore Packs { get; } = new(Folder);
    public static Workflow BuiltIn() => WorkflowPack.Active.Definitions.Single(w => w.Id == "jimeng.reference");
    public static List<Entry> Merge(IEnumerable<Entry> existing, WorkflowPack pack)
    {
        var list = existing.Where(e => !e.PackManaged || pack.Definitions.Any(w => w.Id == e.Definition.Id)).ToList();
        foreach (var w in pack.Definitions.Reverse())
        {
            int i = list.FindIndex(e => e.Definition.Id == w.Id);
            if (i < 0) list.Insert(0, new(w, w.Hotkey, false, w.Trigger == "enter") { PackManaged = true });
            else if (list[i].IsReference || list[i].PackManaged ||
                (w.Id == "jimeng.check" && list[i].Definition.Name == w.Name))
                list[i] = list[i] with { Definition = w, PackManaged = true };
            else throw new InvalidDataException($"工作流 ID {w.Id} 与自定义工作流冲突。");
        }
        return list;
    }
    public static List<Entry> Load()
    {

        var list = File.Exists(FileName)
            ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(FileName), Workflow.Json)
              ?? throw new InvalidDataException("配置为空。")
            : new List<Entry>();
        foreach (var e in list)
        {
            Workflow.ValidateDefinition(e.Definition);
            if (e.Continuous && (e.Automatic || e.Definition.Id != "jimeng.reference")) throw new InvalidDataException("全自动模式设置有误。");
            if (!Shortcuts.Valid(e.Key) || !Shortcuts.Valid(e.ToggleKey)) throw new InvalidDataException("配置中的快捷键无效。");
        }
        // Legacy custom workflows may occupy a new optional official ID.
        var active = WorkflowPack.Active;
        var safe = active.Definitions.Where(w => !list.Any(e => e.Definition.Id == w.Id && !e.PackManaged &&
            !e.IsReference && (w.Id != "jimeng.check" || e.Definition.Name != w.Name))).ToArray();
        return Merge(list, active with { Definitions = safe });
    }

    public static void Save(List<Entry> list)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(list, Workflow.Json));
        File.Move(FileName + ".tmp", FileName, true);
    }
}
