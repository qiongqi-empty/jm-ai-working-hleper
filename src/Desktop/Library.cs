using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Core;

namespace Assistant;

public record Entry(Workflow Definition, string Key, bool Enabled, bool Automatic)
{
    [JsonIgnore]
    public string TriggerText => Automatic ? "进入画布时" : Key;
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
            if (!Shortcuts.Valid(e.Key)) throw new InvalidDataException("配置中的快捷键无效。");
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
