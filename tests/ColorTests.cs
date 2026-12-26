using System.Drawing;
using System.IO.Compression;
using Assistant.Core;

static class ColorTests
{
    static (byte, byte, byte) Gray(byte v) => (v, v, v);

    private static void Paint(byte[] pixels, int i, (byte R, byte G, byte B) rgb)
    {
        pixels[4 * i] = rgb.B;
        pixels[4 * i + 1] = rgb.G;
        pixels[4 * i + 2] = rgb.R;
    }

    private static void TouchingEditor(Action<bool, string> check)
    {
        const int width = 1024, height = 480;
        var pixels = new byte[width * height * 4];
        for (int y = 110; y < 370; y++)
            for (int x = 172; x < 852; x++) Paint(pixels, y * width + x, (30, 30, 30));
        var control = Frame.FromBgra(width, height, pixels).Editor();
        foreach (var colour in new (byte, byte, byte)[] { (120, 0, 0), (0, 60, 0), (0, 0, 120) })
        {
            for (int y = 130; y < 340; y++)
                for (int x = 8; x < 172; x++) Paint(pixels, y * width + x, colour);
            var scene = Frame.FromBgra(width, height, pixels);
            var old = new Frame(width, height, scene.Gray).Editor();
            check(old.Width > control.Width * 1.1 && scene.Editor() == control,
                $"touching RGB {colour} editor width {old.Width} -> {control.Width} with unmodified OCR pixels");
        }
    }

    // Vary the surroundings and/or the thumbnail, keeping the label pixels fixed.
    public static async Task Run(LocalOcr reader, Action<bool, string> check)
    {
        TouchingEditor(check);
        const int width = 448, left = 104, top = 52;
        var colors = new (byte R, byte G, byte B)[] {
            (248, 15, 14), (20, 210, 5), (12, 18, 255), (240, 160, 30),
            (15, 208, 245), (255, 245, 242), (104, 16, 16), (43, 12, 85)
        };
        int total = 0, located = 0, unchanged = 0, picked = 0;
        foreach (var (file, count, name) in new[] { (2, 4, "许曼妮"), (6, 1, "心腹佣人"), (8, 4, "林知夏"), (14, 1, "庄园海选草坪") })
        {
            int h = 36 + 52 * count, height = top + h + 60;
            using var data = new GZipStream(File.OpenRead(Path.Combine(
                AppContext.BaseDirectory, "fixtures", $"recorded{file}.gray.gz")), CompressionMode.Decompress);
            byte[] tile = new byte[240 * h];
            data.ReadExactly(tile);
            string[]? control = null;
            foreach (string pattern in new[] { "plain", "colour", "contrast", "thumbnail", "dark", "moving" })
            foreach (int side in new[] { -1, 1 })
            {
                total++;
                var background = new byte[width * height * 4];
                var composite = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int dx = x - left, dy = y - top, offset = y * width + x;
                    bool beside = side == -1 ? dx < 0 : dx >= 240;
                    bool thumb = dx is >= 12 and < 44 && dy >= 44 && dy < h && (dy - 44) % 52 < 32;
                    (byte, byte, byte) Surface(int phase)
                    {
                        int k = (x / 7 + y / 9 + phase) % colors.Length;

                        return pattern switch
                        {
                            "dark" => (128, 10, 4),
                            "contrast" => k % 2 == 0 ? Gray(254) : Gray(2),
                            _ => colors[k]
                        };
                    }
                    bool painted = beside && pattern is not ("plain" or "thumbnail");
                    (byte, byte, byte) colour = painted ? Surface(0) : Gray(13);
                    Paint(background, offset, colour);
                    if (painted && pattern == "moving") colour = Surface(3);
                    if (dx is >= 0 and < 240 && dy >= 0 && dy < h)
                    {
                        byte v = tile[dy * 240 + dx];
                        colour = thumb && pattern == "thumbnail" ? Surface(0) : Gray(v);
                    }
                    Paint(composite, offset, colour);
                }
                var before = Frame.FromBgra(width, height, background);
                var after = Frame.FromBgra(width, height, composite);
                var anchor = new Point(left + 120, top + h + 18);
                var popup = after.OpenedMenu(anchor, before, 666, out var issue);
                if (popup?.Rows.Length != count)
                {
                    Console.WriteLine($"Colour detection {file} {pattern} {side}: {popup?.Bounds} {issue}");
                    continue;
                }
                located++;
                var readings = popup.Rows.Select(r => reader.Read(after, r).Text).ToArray();
                control ??= readings;
                if (readings.SequenceEqual(control)) unchanged++;
                else Console.WriteLine($"Colour text {file} {pattern} {side}: {popup.Bounds} {string.Join(",", readings)}");
                var rows = await PopupReader.Read(after, popup, name, r => reader.Read(after, r),
                    (_, _) => Task.FromResult<string?>(null), default, reread: (r, pad) => reader.Read(after, r, pad),
                    allowSingleOption: true);
                if (PopupSearch.Choice(name, rows, out _) == 0 && popup.Rows[0].Contains(rows[0].Center)) picked++;
            }
        }
        check(total == located && total == unchanged && total == picked,
            $"colour control: {located}/{total} popups, {unchanged} identical raw label sets, {picked} correct choices");
    }
}
