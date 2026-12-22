using System.IO.Compression;
using System.Runtime.InteropServices;
using Assistant.Core;

// Only this test window receives messages. Never send input to the runner's desktop.
internal sealed class TestMenu : Form
{
    private Point? clicked;
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint hwnd, uint msg, nuint wParam, nint lParam);

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        clicked = e.Location;
    }

    private static byte[] Fixture(string name, int size)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, name));
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var pixels = new byte[size];
        stream.ReadExactly(pixels);
        return pixels;
    }

    private Frame Render(Frame source)
    {
        ClientSize = new Size(source.Width, source.Height);
        using var bitmap = new Bitmap(source.Width, source.Height);
        for (int i = 0; i < source.Gray.Length; i++)
        {
            byte v = source.Gray[i];
            bitmap.SetPixel(i % source.Width, i / source.Width, Color.FromArgb(v, v, v));
        }
        BackgroundImage = bitmap;
        Refresh();
        using var rendered = new Bitmap(source.Width, source.Height);
        DrawToBitmap(rendered, ClientRectangle);
        BackgroundImage = null;
        var pixels = new byte[source.Gray.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = rendered.GetPixel(i % source.Width, i / source.Width).R;
        return new Frame(source.Width, source.Height, pixels);
    }

    private void Verify(LocalOcr ocr, Frame before, Frame after, Point caret, string wanted, int rows,
        int index, Rectangle expected)
    {
        var popup = after.OpenedMenu(caret, before, 666, out var issue) ?? throw new Exception(issue ?? "Missing popup");
        if (popup.Rows.Length != rows) throw new Exception($"Wrong row count {popup.Rows.Length}");
        var result = Task.Run(async () => await PopupSearch.Wait(wanted,
            async () => await PopupReader.Read(after, popup, wanted, r => ocr.Read(after, r),
                (_, _) => Task.FromResult<string?>(null), default), default)).GetAwaiter().GetResult();
        Console.WriteLine(PopupSearch.Describe(result.Candidates));
        int row = PopupSearch.Choice(wanted, result.Candidates, out _);
        if (row != index) throw new Exception($"Wrong candidate index {row}");
        var point = result.Candidates[row].Center;
        int coords = (point.Y << 16) | point.X;
        clicked = null;
        SendMessage(Handle, 0x201, 1, coords);
        SendMessage(Handle, 0x202, 0, coords);
        if (clicked is not Point hit || !expected.Contains(hit)) throw new Exception($"Incorrect destination: {clicked}");
        Console.WriteLine($"PASS installed model and Windows message hit {wanted} row {row + 1}/{rows} at {point.X},{point.Y}");
    }

    [STAThread]
    static void Main()
    {
        using var window = new TestMenu
        {
            FormBorderStyle = FormBorderStyle.None,
            BackgroundImageLayout = ImageLayout.None,
            AutoScaleMode = AutoScaleMode.None
        };
        window.Show();
        using var ocr = new LocalOcr();
        var first = window.Render(new Frame(320, 320, Fixture("popup.gray.gz", 320 * 320)));
        window.Verify(ocr, new Frame(320, 320, new byte[320 * 320]), first, new Point(210, 282),
            "林知夏", 4, 1, new Rectangle(92, 120, 45, 24));

        // Same overlap as the failing layout, cropped to the popup neighborhood.
        const int width = 480, height = 320;
        var canvas = new Frame(width, height, new byte[width * height]);
        Array.Fill(canvas.Gray, (byte)13);
        for (int y = 8; y < 243; y++) Array.Fill(canvas.Gray, (byte)36, y * width + 143, 296);
        var before = window.Render(canvas);
        var tile = Fixture("lawn.gray.gz", 240 * 88);
        for (int i = 0; i < tile.Length; i++)
            if (tile[i] != 0) canvas.Gray[(144 + i / 240) * width + 40 + i % 240] = tile[i];
        window.Verify(ocr, before, window.Render(canvas), new Point(259, 250),
            "庄园海选草坪", 1, 0, new Rectangle(92, 194, 84, 20));
    }
}
