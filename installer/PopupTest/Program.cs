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
        int index, Rectangle expected, int editorWidth = 666, PromptGlyphs? prompt = null, Reading? firstReading = null,
        bool testNearest = false)
    {
        var popup = after.OpenedMenu(caret, before, editorWidth, out var issue) ?? throw new Exception(issue ?? "Missing popup");
        if (popup.Rows.Length != rows) throw new Exception($"Wrong row count {popup.Rows.Length}");
        var result = Task.Run(async () => await PopupSearch.Wait(wanted,
            async () => await PopupReader.Read(after, popup, wanted,
                r => firstReading != null && r == popup.Rows[0] ? firstReading : ocr.Read(after, r),
                (_, _) => Task.FromResult<string?>(null), default, prompt: prompt, reread: testNearest ? null : (r, pad) => ocr.Read(after, r, pad)), default)).GetAwaiter().GetResult();
        Console.WriteLine(PopupSearch.Describe(result.Candidates));
        int row = PopupSearch.Choice(wanted, result.Candidates, out _);
        if (row != index) throw new Exception($"Wrong candidate index {row}");
        if (testNearest && !result.Candidates[row].Nearest) throw new Exception("Nearest fallback did not run");
        var point = result.Candidates[row].Center;
        VerifyClick(point, expected);
        Console.WriteLine($"PASS installed model and Windows message hit {wanted} row {row + 1}/{rows} at {point.X},{point.Y}");
    }

    private void VerifyClick(Point point, Rectangle expected)
    {
        int coords = (point.Y << 16) | point.X;
        clicked = null;
        SendMessage(Handle, 0x201, 1, coords);
        SendMessage(Handle, 0x202, 0, coords);
        if (clicked is not Point hit || !expected.Contains(hit)) throw new Exception($"Incorrect destination: {clicked}");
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

        var fisher = window.Render(new Frame(320, 240, Fixture("fisher.gray.gz", 320 * 240)));
        var prompt = new Frame(666, 60, new byte[666 * 60]);
        for (int y = 0; y < 32; y++)
            Array.Copy(fisher.Gray, (62 + y) * 320 + 88, prompt.Gray, (12 + y) * 666 + 50, 128);
        const string wanted = "抱娃的渔民媳妇";
        var glyphs = PromptGlyphs.Capture(prompt, prompt.Area, new Target(wanted, new Point(152, 30), 41))
            ?? throw new Exception("Missing prompt crop");
        window.Verify(ocr, new Frame(320, 240, new byte[320 * 240]), fisher, new Point(160, 180),
            wanted, 2, 0, new Rectangle(93, 70, 98, 20), prompt: glyphs);

        // A newly focused gray panel touches half the popup. Its background
        // belongs to the same threshold band as the popup and the hover tint.
        foreach (var (file, person, x) in new[] { ("strong", "大壮", 40), ("aunt", "老孙家婶子", 6), ("xiaoman", "陆小满", 18),
            ("fisherHover", wanted, 28) })
        {
            var scene = new Frame(400, 260, new byte[400 * 260]);
            Array.Fill(scene.Gray, (byte)13);
            var background = window.Render(scene);
            for (int y = 0; y < scene.Height; y++)
                Array.Fill(scene.Gray, (byte)41, y * scene.Width + 170, 230);
            var menu = Fixture(file + ".gray.gz", 300 * 175);
            for (int i = 0; i < menu.Length; i++)
                if (menu[i] != 0) scene.Gray[(32 + i / 300) * scene.Width + x + i % 300] = menu[i];
            window.Verify(ocr, background, window.Render(scene), new Point(x + 150, 229),
                person, 2, 0, new Rectangle(x + 65, 96, person.Length * 18, 25), 833, firstReading: file switch
                {
                    "xiaoman" => new Reading("", 0),
                    "fisherHover" => new Reading("抱娃的渔民娘妇", .999),
                    _ => null
                });
        }

        // With no sibling row and no prompt crop, use both installed-model rereads.
        var single = new Frame(370, 160, new byte[370 * 160]);
        var director = Fixture("director.gray.gz", 300 * 110);
        for (int y = 0; y < 110; y++)
            Array.Copy(director, y * 300, single.Gray, (5 + y) * 370 + 35, 300);
        window.Verify(ocr, new Frame(370, 160, new byte[370 * 160]), window.Render(single),
            new Point(185, 137), "罗主任", 1, 0, new Rectangle(100, 67, 54, 27), 855, firstReading: new Reading("", 0));

        window.Verify(ocr, new Frame(370, 160, new byte[370 * 160]), window.Render(single),
            new Point(185, 137), "罗主任", 1, 0, new Rectangle(100, 67, 54, 27), 855, firstReading: new Reading("罗主住", .99));

        // Simulate an uncertain final character, with no alternate crops.
        window.Verify(ocr, new Frame(370, 160, new byte[370 * 160]), window.Render(single),
            new Point(185, 137), "罗主任", 1, 0, new Rectangle(100, 67, 54, 27), 855,
            firstReading: new Reading("罗主住", .74) { Alternatives = "  任" }, testNearest: true);

        var dotted = Fixture("dotted.gray.gz", 300 * 110);
        for (int y = 0; y < 110; y++)
            Array.Copy(dotted, y * 300, single.Gray, (5 + y) * 370 + 35, 300);
        window.Verify(ocr, new Frame(370, 160, new byte[370 * 160]), window.Render(single),
            new Point(185, 137), "陆沉舟·冬装", 1, 0, new Rectangle(100, 67, 108, 27), 855,
            firstReading: new Reading("陆沉舟冬装", .99));

        var separator = Fixture("separator.gray.gz", 300 * 110);
        for (int y = 0; y < 110; y++)
            Array.Copy(separator, y * 300, single.Gray, (5 + y) * 370 + 35, 300);
        window.Verify(ocr, new Frame(370, 160, new byte[370 * 160]), window.Render(single),
            new Point(185, 137), "许清禾·冬装", 1, 0, new Rectangle(100, 67, 108, 27), 855);

        var band = Fixture("remaining.gray.gz", 70 * 256 * 40);
        var editor = new Frame(855, 100, new byte[855 * 100]);
        for (int y = 0; y < 40; y++)
            Array.Copy(band, (40 * 40 + y) * 256, editor.Gray, (y + 30) * editor.Width, 256);
        var visible = window.Render(editor);
        var marker = visible.LeadingMarkers(visible.Area, r => ocr.Read(visible, r)).Single();
        if (marker.ConfirmedName != "许清禾") throw new Exception("Missing @许清禾");
        window.VerifyClick(marker.Caret, new Rectangle(80, 45, 5, 9));
        Console.WriteLine("PASS installed marker and Windows message hit @许清禾 before colon");

        var costumes = window.Render(new Frame(320, 320, Fixture("costumes.gray.gz", 320 * 320)));
        var empty = new Frame(320, 320, new byte[320 * 320]);
        window.Verify(ocr, empty, costumes, new Point(210, 282),
            "柳如烟", 4, 3, new Rectangle(92, 225, 45, 24));
        window.Verify(ocr, empty, costumes, new Point(160, 282),
            "柳如烟_慈善晚宴高定礼服", 4, 1, new Rectangle(92, 120, 164, 24));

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

        const string village = "白沙湾村口晒谷场与村部";
        var large = new Frame(1008, 500, new byte[1008 * 500]);
        for (int y = 12; y < 477; y++) Array.Fill(large.Gray, (byte)30, y * large.Width + 142, 852);
        var prior = window.Render(large);
        var panel = prior.Editor();
        var caret = new Point(373, 302);
        var anchor = prior.PopupAnchor(new Target(village, caret), panel);
        var label = Fixture("village.gray.gz", 300 * 110);
        for (int i = 0; i < label.Length; i++)
            if (label[i] != 0) large.Gray[(170 + i / 300) * large.Width + 14 + i % 300] = label[i];
        var shown = window.Render(large);
        window.Verify(ocr, prior, shown, anchor, village, 1, 0, new Rectangle(79, 232, 204, 25), panel.Width);

        // Simulate a failed match and let the test form acknowledge the outside click.
        var recovery = new PopupRecovery(prior, panel, anchor, caret);
        var current = shown;
        bool dismissed = recovery.Close(() => current, (_, area) =>
        {
            window.VerifyClick(new Point(area.Left + area.Width / 2, area.Top + area.Height / 2),
                new Rectangle(420, 297, 552, 11));
            current = prior;
            return Task.CompletedTask;
        }, () => throw new Exception("Unexpected Escape"), default, (_, _) => Task.CompletedTask).GetAwaiter().GetResult();
        if (!dismissed) throw new Exception("Missing outside click");
        Console.WriteLine("PASS installed recovery clicked inside the editor outside the popup");
    }
}
