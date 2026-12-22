using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Assistant.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Assistant;

internal static class Recognition
{
    private const int Margin = 10;

    public static Frame Capture(Rectangle region)
    {
        using var image = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen(region.Location, Point.Empty, region.Size);
        var data = image.LockBits(new(Point.Empty, region.Size), ImageLockMode.ReadOnly, image.PixelFormat);
        var pixels = new byte[data.Stride * data.Height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        image.UnlockBits(data);
        var gray = new byte[region.Width * region.Height];
        for (int i = 0; i < gray.Length; i++)
            gray[i] = (byte)((pixels[i * 4] + 2 * pixels[i * 4 + 1] + pixels[i * 4 + 2]) / 4);
        return new(region.Width, region.Height, gray);
    }

    // Snap the insertion point to the end of the name, before the full-width
    // colon. Use the browser's text range when it exposes a rich editor.
    private static List<Target>? Ranges(Frame frame, Rectangle box, Point origin)
    {
        var probe = new System.Windows.Point(origin.X + box.X + box.Width / 2, origin.Y + box.Y + box.Height * .65);
        var node = AutomationElement.FromPoint(probe);
        for (int n = 0; node != null && n < 12; n++, node = TreeWalker.RawViewWalker.GetParent(node))
        {
            if (!node.TryGetCurrentPattern(TextPattern.Pattern, out var p)) continue;
            var doc = ((TextPattern)p).DocumentRange;
            var found = new List<Target>();
            var names = References.Parse(doc.GetText(150000), []).Select(m => m.Name).Distinct().Take(101);
            foreach (var name in names)
            {
                var rest = doc.Clone();
                for (int j = 0; j < 101; j++)
                {
                    var hit = rest.FindText("@" + name + "：", false, false);
                    if (hit == null) break;
                    rest.MoveEndpointByRange(TextPatternRangeEndpoint.Start, hit, TextPatternRangeEndpoint.End);
                    if (hit.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, -1) != -1 ||
                        hit.GetText(-1) != "@" + name) continue;
                    var rect = hit.GetBoundingRectangles().LastOrDefault();
                    if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) continue;
                    var point = new Point((int)Math.Round(rect.Right) - origin.X - 1, (int)(rect.Top + rect.Height / 2) - origin.Y);
                    if (box.Contains(point) && frame.HasInk(new(point.X - 10, point.Y - 7, 12, 14)))
                        found.Add(new(MarkerResolver.Clean(name), point));
                }
            }
            if (found.Count != 0) return found.Distinct().OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToList();
        }
        return null;
    }

    private static OcrEngine? Chinese() => OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"));

    // Invert and enlarge the dark editor crop locally. No image leaves memory.
    private static async Task<OcrResult> Read(OcrEngine engine, Frame frame, Rectangle region, int scale)
    {
        int width = region.Width * scale + 2 * Margin, height = region.Height * scale + 2 * Margin;
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < region.Height * scale; y++)
            for (int x = 0; x < region.Width * scale; x++)
            {
                byte ink = frame.Gray[(region.Y + y / scale) * frame.Width + region.X + x / scale];
                pixels[(y + Margin) * width + x + Margin] = (byte)Math.Clamp(340 - ink * 2, 0, 255);
            }
        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Gray8, width, height);
        return await engine.RecognizeAsync(bitmap);
    }

    private static string? LineAt(Marker marker, Point origin)
    {
        var point = new System.Windows.Point(origin.X + marker.Label.Left + marker.Label.Width / 2,
            origin.Y + marker.Caret.Y);
        var node = AutomationElement.FromPoint(point);
        for (int depth = 0; node != null && depth < 10; depth++, node = TreeWalker.RawViewWalker.GetParent(node))
        {
            if (node.Current.ControlType == ControlType.Text &&
                node.Current.BoundingRectangle.Height < marker.Label.Height * 2.5 &&
                MarkerResolver.FromLine(node.Current.Name) is { } name)
                return name;
            if (!node.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) continue;
            var line = ((TextPattern)pattern).RangeFromPoint(point);
            line.ExpandToEnclosingUnit(TextUnit.Line);
            if (line.GetBoundingRectangles().Any(r => r.Contains(point)) &&
                MarkerResolver.FromLine(line.GetText(1024)) is { } match) return match;
        }
        return null;
    }

    internal static async Task<Target[]> Targets(Frame frame, Point origin, string[] ignore)
    {
        var box = frame.Editor();
        List<Target> ranges = [];
        try { ranges = Ranges(frame, box, origin) ?? []; }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException) { }

        var markers = frame.LeadingMarkers(box).ToArray();
        OcrEngine? engine = null;
        async Task<string?> ReadMarker(Marker marker)
        {
            try
            {
                if (LineAt(marker, origin) is { } value) return value;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException) { }

            // Tight crop excludes both punctuation marks and the surrounding
            // prompt. White padding in Read prevents clipping edge characters.
            engine ??= Chinese();
            if (engine == null) return null;
            foreach (int factor in new[] { 4, 3 })
            {
                if (marker.Label.Width * factor + 2 * Margin > OcrEngine.MaxImageDimension) continue;
                var local = await Read(engine, frame, marker.Label, factor);
                if (local.Lines.Count != 1) continue;
                string name = string.Concat(local.Lines[0].Words.Select(w => w.Text));
                if (name.Length == 0) continue;
                // A lost or extra Chinese character should not select a
                // shorter/longer candidate with a similar name.
                if (name.All(c => c is >= '\u3400' and <= '\u9fff') &&
                    Math.Abs(marker.Label.Width / (box.Width / 47.5) - name.Length) > .65) continue;
                return name;
            }
            return null;
        }

        var targets = await MarkerResolver.Combine(ranges, markers, ReadMarker, ignore);
        if (ranges.Count > 0) return targets;
        engine ??= Chinese();
        if (engine == null)
        {
            if (targets.Length > 0) return targets;
            throw new InvalidOperationException("未读到待引用文本。请检查输入框，并在 Windows 语言选项中安装简体中文 OCR。");
        }
        // Preserve full-panel OCR for markers that occur mid-sentence.
        int scale = Math.Min(3, ((int)OcrEngine.MaxImageDimension - 2 * Margin) / Math.Max(box.Width, box.Height));
        if (scale < 1) throw new InvalidOperationException("画面过大，请缩小浏览器窗口。");
        var result = await Read(engine, frame, box, scale);
        var list = targets.ToList();
        foreach (var line in result.Lines)
        {
            var text = string.Concat(line.Words.Select(w => w.Text));
            foreach (var (name, offset) in References.Parse(text, ignore))
            {
                int colon = offset + 1 + name.Length;
                foreach (var word in line.Words)
                {
                    if (colon >= word.Text.Length) { colon -= word.Text.Length; continue; }
                    var r = word.BoundingRect;
                    // A Chinese full-width colon renders its dots at the left of
                    // its cell. If included in a word, use the last glyph edge.
                    int x = (int)Math.Round((r.Left - Margin + r.Width * colon / word.Text.Length) / scale) + box.Left;
                    int y = (int)Math.Round((r.Top - Margin + r.Height / 2) / scale) + box.Top;
                    if (frame.BeforeColon(new(x, y), r.Height / scale) is { } point && box.Contains(point) &&
                        !markers.Any(m => m.Near(new Target(name, point))))
                        list.Add(new(name, point));
                    break;
                }
            }
        }
        return list.OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToArray();
    }

    private static readonly Lazy<LocalOcr> Model = new(() => new LocalOcr());

    internal static Task<Candidate[]> Labels(Frame frame, Popup popup, Point origin, string target,
        Action<string> warning, CancellationToken token)
    {
        Reading ReadLocal(Rectangle row)
        {
            try { return Model.Value.Read(frame, row); }
            catch (Exception ex) when (ex is TypeInitializationException or DllNotFoundException or
                Microsoft.ML.OnnxRuntime.OnnxRuntimeException or System.IO.IOException or BadImageFormatException)
            {
                warning($"内置识别模型不可用（{ex.GetType().Name}），请检查 x64 VC++ 运行库和模型文件。已改用浏览器文本和 Windows OCR。");
                return new("", 0);
            }
        }

        async Task<string?> Alternative(Rectangle row, Point point)
        {
            try
            {
                var element = AutomationElement.FromPoint(new System.Windows.Point(point.X + origin.X, point.Y + origin.Y));
                var bounds = element.Current.BoundingRectangle;
                if (element.Current.ControlType == ControlType.Text && bounds.Width <= row.Width && bounds.Height <= row.Height &&
                    !string.IsNullOrWhiteSpace(element.Current.Name))
                    return element.Current.Name;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
            {
                // Only this row needs an alternative reader while the browser replaces nodes.
            }
            try
            {
                var engine = Chinese();
                if (engine != null)
                {
                    var result = await Read(engine, frame, row, 3);
                    if (result.Lines.Count == 1)
                        return string.Concat(result.Lines[0].Words.Select(w => w.Text));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or NotSupportedException or ArgumentException) { }
            return null;
        }

        return PopupReader.Read(frame, popup, target, ReadLocal, Alternative, token);
    }
}
