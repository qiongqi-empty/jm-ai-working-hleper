using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Core;

namespace Assistant;

public record Entry(Workflow Definition, string Key, bool Enabled, bool Automatic, bool Continuous = false, string ToggleKey = "Ctrl+F9")
{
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
    public static Workflow BuiltIn()
    {
        using var s = typeof(Library).Assembly.GetManifestResourceStream("reference.json")!;
        using var reader = new StreamReader(s);
        return Workflow.Parse(reader.ReadToEnd());
    }

    public static List<Entry> Load()
    {
        var builtin = BuiltIn();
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
        int index = list.FindIndex(e => e.Definition.Id == builtin.Id);
        if (index < 0) list.Insert(0, new(builtin, builtin.Hotkey, false, false));
        else list[index] = list[index] with { Definition = builtin };
        return list;
    }

    public static void Save(List<Entry> list)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(list, Workflow.Json));
        File.Move(FileName + ".tmp", FileName, true);
    }
}
