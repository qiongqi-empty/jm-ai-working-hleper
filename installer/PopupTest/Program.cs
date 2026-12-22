using System.IO.Compression;
using System.Runtime.InteropServices;
using Assistant.Core;

// Only this test window receives messages. Never send input to the runner's desktop.
internal sealed class TestMenu : Form
{
    private int selected = -1;
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint hwnd, uint msg, nuint wParam, nint lParam);

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.X >= 40 && e.X < 280 && e.Y >= 54 && e.Y < 262)
            selected = (e.Y - 54) / 52;
    }

    [STAThread]
    static void Main()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "popup.gray.gz"));
        using var stream = new GZipStream(file, CompressionMode.Decompress);
        var pixels = new byte[320 * 320];
        stream.ReadExactly(pixels);
        using var bitmap = new Bitmap(320, 320);
        for (int i = 0; i < pixels.Length; i++)
            bitmap.SetPixel(i % 320, i / 320, Color.FromArgb(pixels[i], pixels[i], pixels[i]));

        using var window = new TestMenu
        {
            ClientSize = new Size(320, 320),
            FormBorderStyle = FormBorderStyle.None,
            BackgroundImage = bitmap,
            BackgroundImageLayout = ImageLayout.None,
            AutoScaleMode = AutoScaleMode.None
        };
        window.Show();
        window.Refresh();
        using var rendered = new Bitmap(320, 320);
        window.DrawToBitmap(rendered, new Rectangle(0, 0, 320, 320));
        for (int i = 0; i < pixels.Length; i++) pixels[i] = rendered.GetPixel(i % 320, i / 320).R;
        var frame = new Frame(320, 320, pixels);
        var popup = frame.Menu(new Point(210, 282)) ?? throw new Exception("Missing popup");
        const string wanted = "林知夏";
        using var ocr = new LocalOcr();
        var result = Task.Run(async () => await PopupSearch.Wait(wanted,
            async () => await PopupReader.Read(frame, popup, wanted, r => ocr.Read(frame, r),
                (_, _) => Task.FromResult<string?>(null), default), default)).GetAwaiter().GetResult();
        Console.WriteLine(PopupSearch.Describe(result.Candidates));
        int row = References.Unique(wanted, result.Candidates.Select(c => c.Name).ToArray());
        if (row != 1) throw new Exception("Expected exact name in second row");
        var point = result.Candidates[row].Center;
        int coords = (point.Y << 16) | point.X;
        SendMessage(window.Handle, 0x201, 1, coords);
        SendMessage(window.Handle, 0x202, 0, coords);
        if (window.selected != 1) throw new Exception($"Incorrect destination: {window.selected}");
        Console.WriteLine($"PASS installed model and Windows message hit row 2 at {point.X},{point.Y}");
    }
}
