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
        return Grayscale(image);
    }

    internal static IEnumerable<Frame> RenderLabel(string name, int size)
    {
        using var bitmap = new Bitmap(size * (name.Length + 2), size * 3, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        using var format = StringFormat.GenericTypographic;
        foreach (var style in new[] { FontStyle.Regular, FontStyle.Bold })
        {
            using var font = new Font("Microsoft YaHei UI", size, style, GraphicsUnit.Pixel);
            if (!font.Name.Equals("Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase) && font.Name != "微软雅黑 UI")
                yield break;
            foreach (var hint in new[] { System.Drawing.Text.TextRenderingHint.ClearTypeGridFit,
                System.Drawing.Text.TextRenderingHint.AntiAliasGridFit, System.Drawing.Text.TextRenderingHint.AntiAlias })
            {
                graphics.Clear(Color.FromArgb(38, 38, 38));
                graphics.TextRenderingHint = hint;
                graphics.DrawString(name, font, Brushes.White, size, size / 2f, format);
                yield return Grayscale(bitmap);
            }
        }
    }

    private static Frame Grayscale(Bitmap image)
    {
        var region = new Rectangle(Point.Empty, image.Size);
        var data = image.LockBits(new(Point.Empty, region.Size), ImageLockMode.ReadOnly, image.PixelFormat);
        var pixels = new byte[data.Stride * data.Height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        image.UnlockBits(data);
        return Frame.FromBgra(region.Width, region.Height, pixels);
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
                        found.Add(new(MarkerResolver.Clean(name), point, (int)Math.Round(rect.Left) - origin.X));
                }
            }
            if (found.Count != 0) return found.Distinct().OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToList();
        }
        return null;
    }

    private static OcrEngine? Chinese()
    {
        try { return OcrEngine.TryCreateFromLanguage(new Language("zh-Hans")); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or NotSupportedException or ArgumentException) { return null; }
    }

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

    internal static async Task<Target[]> Targets(Frame frame, Point origin, string[] ignore, Action<int> unreadable, Action<string> warning, CancellationToken token)
    {
        var box = frame.Editor();
        List<Target> ranges = [];
        try { ranges = Ranges(frame, box, origin) ?? []; }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException) { }

        var markers = frame.LeadingMarkers(box, region =>
        {
            token.ThrowIfCancellationRequested();
            return ReadLocal(frame, region, warning);
        }).ToArray();
        OcrEngine? engine = null;
        var browserPoints = new HashSet<Point>();
        async Task<string?> ReadMarker(Marker marker)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (LineAt(marker, origin) is { } value)
                {
                    browserPoints.Add(marker.Caret);
                    return value;
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException) { }

            var builtIn = frame.ReadMarkerName(marker, box,
                pad => ReadLocal(frame, marker.Label, warning, pad));
            if (builtIn != null) return builtIn;
            // Tight crop excludes both punctuation marks and the surrounding
            // prompt. White padding in Read prevents clipping edge characters.
            engine ??= Chinese();
            if (engine == null) return null;
            foreach (int factor in new[] { 4, 3 })
            {
                if (marker.Label.Width * factor + 2 * Margin > OcrEngine.MaxImageDimension) continue;
                OcrResult local;
                try { local = await Read(engine, frame, marker.Label, factor); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException) { continue; }
                if (local.Lines.Count != 1) continue;
                string name = string.Concat(local.Lines[0].Words.Select(w => w.Text));
                if (MarkerResolver.Fits(marker, box, name)) return name;
            }
            return null;
        }

        var targets = await MarkerResolver.Combine(ranges, markers, ReadMarker, [], unreadable);
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < targets.Length; i++)
            if (browserPoints.Contains(targets[i].Caret)) targets[i] = targets[i] with { BrowserText = true };
        // A provider may expose only the focused paragraph. Do not
        // treat one accessible hit as proof the entire editor was read.
        List<Target> inline = [];
        Target[] Finish() => MarkerResolver.MergeInline(targets, markers, inline, ignore, box.Width);
        engine ??= Chinese();
        if (engine == null) return Finish();
        // Preserve full-panel OCR for markers that occur mid-sentence.
        int scale = Math.Min(3, ((int)OcrEngine.MaxImageDimension - 2 * Margin) / Math.Max(box.Width, box.Height));
        if (scale < 1) return Finish();
        OcrResult result;
        try { result = await Read(engine, frame, box, scale); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException)
        {
            warning("系统整段识别不可用，保留逐行识别结果。");
            return Finish();
        }
        foreach (var line in result.Lines)
        {
            var text = string.Concat(line.Words.Select(w => w.Text));
            foreach (var (name, offset) in References.Parse(text, []))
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
                    if (frame.BeforeColon(new(x, y), r.Height / scale) is { } point && box.Contains(point))
                        inline.Add(new(name, point));
                    break;
                }
            }
        }
        return Finish();
    }

    private static readonly Lazy<LocalOcr> Model = new(() => new LocalOcr());

    internal static Reading ReadLocal(Frame frame, Rectangle row, Action<string> warning, int? pad = null)
    {
        try { return Model.Value.Read(frame, row, pad); }
        catch (Exception ex) when (ex is TypeInitializationException or DllNotFoundException or
            Microsoft.ML.OnnxRuntime.OnnxRuntimeException or System.IO.IOException or BadImageFormatException)
        {
            warning($"内置识别模型不可用（{ex.GetType().Name}），请检查 x64 VC++ 运行库和模型文件。已改用浏览器文本和 Windows OCR。");
            return new("", 0);
        }
    }

    internal static Task<Candidate[]> Labels(Frame frame, Popup popup, Point origin, string target,
        PromptGlyphs? prompt, Action<string> warning, CancellationToken token, BoundGlyphs? binding = null, bool allowSingleOption = false)
    {
        string? BrowserName(Rectangle row, Point point)
        {
            try
            {
                var screen = new System.Windows.Point(point.X + origin.X, point.Y + origin.Y);
                var element = AutomationElement.FromPoint(screen);
                for (int depth = 0; element != null && depth < 3; depth++, element = TreeWalker.RawViewWalker.GetParent(element))
                {
                    var info = element.Current;
                    var bounds = info.BoundingRectangle;
                    if (bounds.Height > row.Height * 1.5 || !bounds.Contains(screen)) break;
                    if (info.ControlType != ControlType.Text && info.ControlType != ControlType.ListItem &&
                        info.ControlType != ControlType.Button) continue;
                    string name = info.Name;
                    string hint = info.HelpText;
                    if (!string.IsNullOrWhiteSpace(name) && hint != null && hint.Length > name.Length &&
                        hint.StartsWith(name.TrimEnd('…', '.'), StringComparison.Ordinal)) return hint;
                    // Chromium can expose only a highlighted substring as the leaf text.
                    // Keep looking for the full row when that leaf omits visible glyphs.
                    if (info.ControlType == ControlType.Text &&
                        bounds.Width + row.Height * .3 < frame.InkBounds(row).Width) continue;
                    if (!string.IsNullOrWhiteSpace(name)) return name;
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
            {
                // Only this row needs an alternative reader while the browser replaces nodes.
            }
            return null;
        }

        async Task<string?> Alternative(Rectangle row, Point point)
        {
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

        return PopupReader.Read(frame, popup, target, row => ReadLocal(frame, row, warning), Alternative, token, BrowserName, prompt,
            (row, padding) => ReadLocal(frame, row, warning, padding), binding, allowSingleOption);
    }
}
