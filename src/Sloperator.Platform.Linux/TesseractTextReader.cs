using System.Diagnostics;
using System.Globalization;
using SkiaSharp;
using Sloperator.Core.Platform;

namespace Sloperator.Platform.Linux;

/// <summary>
/// Text recognition for find_text by Tesseract, which Linux has no built-in counterpart of to
/// Windows' own: the picture as a PNG, its words and lines as Tesseract's TSV. Uses the languages
/// installed (packages tesseract-ocr-eng, -rus, ...).
/// </summary>
internal sealed class TesseractTextReader : ITextReader
{
    private IReadOnlyList<string>? _languages;

    public IReadOnlyList<TextLine>? Read(RawImage image)
    {
        var languages = Codes();
        if (languages.Count == 0)
            return null;
        var file = Path.Combine(Path.GetTempPath(), $"sloperator-text-{Guid.NewGuid():N}.png");
        try
        {
            Save(image, file);
            var psi = new ProcessStartInfo("tesseract") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in new[] { file, "-", "-l", string.Join('+', languages), "tsv" })
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process is null)
                return null;
            var tsv = process.StandardOutput.ReadToEnd();
            process.WaitForExit(30_000);
            return Parse(tsv);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Tesseract's TSV: level, page, block, paragraph, line, word, left, top, width, height,
    /// confidence, text; a line is the words with the same block, paragraph and line numbers.
    /// </summary>
    internal static IReadOnlyList<TextLine> Parse(string tsv)
    {
        var lines = new List<TextLine>();
        var words = new List<TextWord>();
        string? key = null;
        void Flush()
        {
            if (words.Count > 0)
                lines.Add(new TextLine(string.Join(' ', words.Select(w => w.Text)), [.. words]));
            words.Clear();
        }
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var f = row.TrimEnd('\r').Split('\t');
            if (f.Length < 12 || f[0] != "5" || string.IsNullOrWhiteSpace(f[11]))
                continue;
            var at = $"{f[2]}/{f[3]}/{f[4]}";
            if (at != key)
            {
                Flush();
                key = at;
            }
            words.Add(new TextWord(f[11].Trim(), D(f[6]), D(f[7]), D(f[8]), D(f[9])));
        }
        Flush();
        return lines;

        static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }

    private static unsafe void Save(RawImage image, string file)
    {
        fixed (byte* p = image.Bgra)
        {
            using var bitmap = new SKBitmap();
            bitmap.InstallPixels(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul), (nint)p, image.Stride);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(file);
            data.SaveTo(stream);
        }
    }

    /// <summary>The installed languages' codes (eng, rus), without osd (script detection, no language).</summary>
    private IReadOnlyList<string> Codes()
    {
        if (_languages is not null)
            return _languages;
        try
        {
            var psi = new ProcessStartInfo("tesseract") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("--list-langs");
            using var process = Process.Start(psi);
            var output = process?.StandardOutput.ReadToEnd() ?? "";
            process?.WaitForExit(10_000);
            return _languages = output.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0 && l != "osd").ToList();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return _languages = [];
        }
    }

    public IReadOnlyList<string> Languages() => Codes().Select(c => CultureName(c)).ToList();

    private static string CultureName(string code)
    {
        try { return CultureInfo.GetCultureInfo(code[..2]).EnglishName; }
        catch (CultureNotFoundException) { return code; }
    }

    /// <summary>Installing takes the package manager and root: Sloperator says how rather than doing it.</summary>
    public Task<TextInstall> InstallAsync(CancellationToken ct) => Task.FromResult(TextInstall.Failed);
}
