namespace Assistant.Core;

// RegisterHotKey modifier bits and Windows virtual key codes. Use the same
// mapping when capturing keys, importing workflows and registering them.
public static class Shortcuts
{
    private static readonly (string Name, uint Bit)[] Modifiers =
        [("Ctrl", 2), ("Alt", 1), ("Shift", 4), ("Win", 8)];

    private static readonly Dictionary<string, uint> Keys = BuildKeys();

    private static Dictionary<string, uint> BuildKeys()
    {
        var keys = new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            ["Space"] = 32,
            ["PageUp"] = 33,
            ["PageDown"] = 34,
            ["End"] = 35,
            ["Home"] = 36,
            ["Left"] = 37,
            ["Up"] = 38,
            ["Right"] = 39,
            ["Down"] = 40,
            ["Insert"] = 45,
            ["Pause"] = 19,
            ["NumMultiply"] = 106,
            ["NumAdd"] = 107,
            ["NumSubtract"] = 109,
            ["NumDecimal"] = 110,
            ["NumDivide"] = 111
        };
        for (uint i = 0; i < 12; i++) keys["F" + (i + 1)] = 112 + i;
        for (uint i = 0; i < 10; i++)
        {
            keys[i.ToString()] = 48 + i;
            keys["Num" + i] = 96 + i;
        }
        for (char c = 'A'; c <= 'Z'; c++) keys[c.ToString()] = c;
        return keys;
    }

    public static string? Format(uint mods, uint code)
    {
        string? key = Keys.FirstOrDefault(k => k.Value == code).Key;
        if (key == null || mods > 15) return null;
        // Do not globally intercept ordinary typing in the prompt.
        if ((mods & ~4u) == 0 && (code == 32 || code is >= 48 and <= 111)) return null;
        string combo = string.Join("+", Modifiers.Where(m => (mods & m.Bit) != 0).Select(m => m.Name).Append(key));
        return combo == "Alt+F4" ? null : combo;
    }

    public static bool TryParse(string key, out uint mods, out uint code)
    {
        mods = 0;
        var parts = key.Split('+');
        if (!Keys.TryGetValue(parts[^1], out code)) return false;
        foreach (var modifier in Modifiers)
            if (parts.Contains(modifier.Name)) mods |= modifier.Bit;
        return Format(mods, code) == key;
    }

    public static bool Valid(string key) => key == "" || TryParse(key, out _, out _);
}
