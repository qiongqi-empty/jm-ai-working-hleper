using System.Drawing;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Assistant.Core;

public record Reading(string Text, double Confidence)
{
    // At the same CTC step as each emitted character. A space means
    // that the model had no plausible second Han reading at that position.
    public string Alternatives { get; init; } = "";
}

// Single-line Chinese recognition. Both the model and dictionary are local.
// Share the read-only session, since native graph initialization is expensive.
public sealed class LocalOcr : IDisposable
{
    private readonly InferenceSession session;
    private readonly string[] alphabet;
    private readonly string input;
    private const int Height = 48;

    public LocalOcr()
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        string path = Path.Combine(AppContext.BaseDirectory, "Models", "ch_PP-OCRv4_rec_infer.onnx");
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        session = new InferenceSession(path, options);
        input = session.InputMetadata.Keys.Single();
        alphabet = ["", .. session.ModelMetadata.CustomMetadataMap["character"].Split('\n'), " "];
    }

    public Reading Read(Frame frame, Rectangle region, int? padding = null)
    {
        var ink = frame.InkBounds(region);
        int top = ink.Top, bottom = ink.Bottom - 1, left = ink.Left, right = ink.Right - 1;
        if (ink.Height < 5 || ink.Width < 4) return new("", 0);
        int pad = padding ?? Math.Max(1, (bottom - top + 1) / 7);
        double factor = (double)Height / (bottom - top + 1 + 2 * pad);
        int width = (int)Math.Round((right - left + 1 + 2 * pad) * factor);
        if (width < 8 || width > 2048) return new("", 0);

        // Invert dark UI text and map the gray channel to [-1,1].
        var tensor = new DenseTensor<float>(new[] { 1, 3, Height, width });
        float Sample(int x, int y)
        {
            if (x < left || x > right || y < top || y > bottom) return 1;
            return Math.Clamp((135 - frame.Gray[y * frame.Width + x]) / 100f, -1, 1);
        }
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < width; x++)
            {
                double u = left - pad + (x + .5) / factor - .5, v = top - pad + (y + .5) / factor - .5;
                int px = (int)Math.Floor(u), py = (int)Math.Floor(v);
                float ax = (float)(u - px), ay = (float)(v - py);
                float value =
                    (1 - ay) * ((1 - ax) * Sample(px, py) + ax * Sample(px + 1, py)) +
                    ay * ((1 - ax) * Sample(px, py + 1) + ax * Sample(px + 1, py + 1));
                tensor[0, 0, y, x] = tensor[0, 1, y, x] = tensor[0, 2, y, x] = value;
            }
        using var output = session.Run([NamedOnnxValue.CreateFromTensor(input, tensor)]);
        var scores = output.Single().AsTensor<float>().ToDenseTensor();
        var dims = scores.Dimensions;
        if (dims.Length != 3 || dims[2] != alphabet.Length)
            throw new InvalidDataException("本地识别模型的字符表不匹配。");
        var text = new StringBuilder();
        var alternatives = new StringBuilder();
        int last = 0, chars = 0;
        double confidence = 0;
        for (int t = 0; t < dims[1]; t++)
        {
            var row = scores.Buffer.Span.Slice(t * dims[2], dims[2]);
            int best = 0;
            for (int k = 1; k < row.Length; k++) if (row[k] > row[best]) best = k;
            if (best != 0 && best != last)
            {
                text.Append(alphabet[best]); chars++;
                confidence += row[best];
                int second = 0;
                if (row[best] <= .95f)
                    for (int k = 1; k < row.Length; k++)
                        if (k != best && row[k] > row[second]) second = k;
                if (second != 0 && row[second] >= .05f && alphabet[second].Length == 1 &&
                    alphabet[second][0] is >= '\u3400' and <= '\u9fff' && alphabet[best].Length == 1)
                    alternatives.Append(alphabet[second]);
                else alternatives.Append(' ', alphabet[best].Length);
            }
            last = best;
        }
        return new(text.ToString(), chars == 0 ? 0 : confidence / chars) { Alternatives = alternatives.ToString() };
    }

    public void Dispose() => session.Dispose();
}
