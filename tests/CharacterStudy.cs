using Assistant.Core;
using Microsoft.ML.OnnxRuntime;

// Optional study. Only the bundled dictionary and generated text are used.
static class CharacterStudy
{
    public static void Alphabet(string file)
    {
        using var model = new InferenceSession(Path.Combine(AppContext.BaseDirectory, "Models", "ch_PP-OCRv4_rec_infer.onnx"));
        File.WriteAllLines(file, model.ModelMetadata.CustomMetadataMap["character"].Split('\n')
            .Where(w => w.Length == 1 && w[0] is >= '\u3400' and <= '\u9fff').Distinct());
    }

    public static void Scan(string directory)
    {
        using var ocr = new LocalOcr();
        using var source = File.OpenRead(Path.Combine(directory, "gray"));
        var frame = new Frame(210, 40, new byte[8400]);
        var counts = new Dictionary<string, int>();
        int evaluated = 0, skipped = 0;
        foreach (var line in File.ReadLines(Path.Combine(directory, "lines")))
        {
            source.ReadExactly(frame.Gray);
            string expected = line.Split(' ')[1];
            string actual = ocr.Read(frame, frame.Area).Text.Replace(" ", "");
            // Avoid treating all characters after a deletion as substitutions.
            if (actual.Length != expected.Length) { skipped++; continue; }
            evaluated += expected.Length;
            for (int i = 0; i < expected.Length; i++)
            {
                if (actual[i] == expected[i] || actual[i] is < '\u3400' or > '\u9fff') continue;
                string pair = $"{expected[i]}{actual[i]}";
                counts[pair] = counts.GetValueOrDefault(pair) + 1;
            }
        }
        Console.WriteLine($"Aligned positions {evaluated}, skipped rows {skipped}");
        foreach (var pair in counts.Where(p => p.Value >= 4).OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal))
            Console.WriteLine($"{pair.Key} {pair.Value}");
    }
}
