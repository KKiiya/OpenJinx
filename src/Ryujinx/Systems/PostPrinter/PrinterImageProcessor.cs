using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Ryujinx.Ava.Systems.PostPrinter
{
    public enum PrinterGamePreset
    {
        Splatoon3,
        Smm2,
    }

    public enum PrinterFitMode
    {
        Contain,
        Cover,
        Stretch,
    }

    public enum PrinterDetectorMode
    {
        // Splatoon 1-bit modes
        SplatoonFloydSteinberg,
        SplatoonAtkinson,
        SplatoonBayer8,
        SplatoonHardThreshold,
        SplatoonSobelEdges,

        // SMM2 17-color modes
        Smm2SolidCielab,
        Smm2FloydSteinberg,
        Smm2Atkinson,
        Smm2Bayer8,
        Smm2RgbNearest,
    }

    public enum PrinterSpeedProfile
    {
        Fast,
        Normal,
        Slow,
    }

    public readonly record struct Smm2ColorEntry(string Name, string DisplayName, byte R, byte G, byte B, float TouchX, float TouchY);

    public readonly record struct PrinterStroke(int Row, int ColStart, int ColEnd);

    public readonly record struct PrinterColorTask(string Label, int? PaletteIndex, bool IsEraser, List<PrinterStroke> Strokes);

    public sealed class PrinterProcessedResult
    {
        public PrinterGamePreset Preset { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public bool[,] SplatoonMask { get; init; }
        public int[,] Smm2Indices { get; init; }
        public byte[] PreviewPng { get; init; }
        public int InkPixelCount { get; init; }
        public int TotalStrokes { get; init; }
        public List<PrinterColorTask> Tasks { get; init; } = [];
    }

    public sealed class PrinterProcessOptions
    {
        public PrinterGamePreset Preset { get; set; } = PrinterGamePreset.Splatoon3;
        public PrinterDetectorMode Detector { get; set; } = PrinterDetectorMode.SplatoonFloydSteinberg;
        public PrinterFitMode Fit { get; set; } = PrinterFitMode.Contain;
        public int Threshold { get; set; } = 128;
        public bool Invert { get; set; }
        public bool PixelArtNearest { get; set; }
        public int Smm2BackgroundIndex { get; set; } = 8; // white
        public bool Smm2LayeredOptimization { get; set; } = true;
    }

    public static class PrinterImageProcessor
    {
        public const int SplatoonWidth = 320;
        public const int SplatoonHeight = 120;

        public const int Smm2Width = 320;
        public const int Smm2Height = 180;
        public const int Smm2WhiteIndex = 8;

        // Exact Switch 1280x720 palette circle centers from dibujar_smm2.py
        public static readonly Smm2ColorEntry[] Smm2Palette =
        [
            new("rojo",         "Red",        255, 0,   0,   316.6f, 606.0f),
            new("crema",        "Cream",      255, 244, 208, 397.6f, 606.0f),
            new("amarillo",     "Yellow",     255, 255, 0,   478.6f, 606.0f),
            new("verde",        "Green",      0,   255, 0,   559.6f, 606.0f),
            new("cian",         "Cyan",       0,   255, 255, 639.6f, 606.0f),
            new("lila",         "Lilac",      188, 99,  255, 720.6f, 606.0f),
            new("rosado",       "Pink",       255, 193, 255, 801.6f, 606.0f),
            new("gris",         "Gray",       188, 188, 188, 882.6f, 606.0f),
            new("blanco",       "White",      255, 255, 255, 962.6f, 606.0f),
            new("rojo_oscuro",  "Dark Red",   188, 0,   0,   356.6f, 658.0f),
            new("cafe",         "Brown",      173, 128, 71,  437.6f, 658.0f),
            new("naranja",      "Orange",     255, 193, 0,   518.6f, 658.0f),
            new("verde_oscuro", "Dark Green", 0,   188, 0,   599.6f, 658.0f),
            new("azul",         "Blue",       0,   0,   255, 679.6f, 658.0f),
            new("morado",       "Purple",     137, 0,   188, 760.6f, 658.0f),
            new("magenta",      "Magenta",    188, 0,   137, 841.6f, 658.0f),
            new("negro",        "Black",      0,   0,   0,   922.6f, 658.0f),
        ];

        // Reference tones per color family from dibujar_smm2.py so skin -> cream, mid blue -> blue, etc.
        private static readonly Dictionary<string, (byte R, byte G, byte B)[]> Smm2References = new()
        {
            ["rojo"]         = [(236, 12, 36), (220, 40, 40), (236, 52, 52), (235, 60, 75), (250, 70, 80)],
            ["rojo_oscuro"]  = [(172, 4, 28), (140, 20, 20), (190, 25, 35), (150, 20, 30), (120, 12, 22), (105, 8, 18)],
            ["crema"]        = [(255, 224, 189), (252, 216, 168), (244, 188, 140), (230, 170, 120), (255, 200, 180)],
            ["cafe"]         = [(160, 110, 60), (148, 68, 28), (120, 80, 40), (135, 90, 55)],
            ["naranja"]      = [(255, 140, 0), (236, 148, 12), (245, 160, 40)],
            ["amarillo"]     = [(250, 230, 60), (244, 212, 4)],
            ["verde"]        = [(40, 220, 60), (120, 230, 80), (170, 225, 90)],
            ["verde_oscuro"] = [(40, 150, 60), (30, 130, 45)],
            ["cian"]         = [(100, 200, 255), (60, 196, 236), (4, 164, 220), (0, 160, 170), (0, 128, 128)],
            ["azul"]         = [(40, 60, 200), (20, 40, 140), (60, 90, 220), (85, 115, 232), (110, 140, 245)],
            ["rosado"]       = [(255, 170, 200), (248, 160, 180), (240, 120, 160)],
            ["magenta"]      = [(200, 40, 140)],
            ["morado"]       = [(120, 40, 160), (100, 35, 145)],
            ["lila"]         = [(180, 120, 220), (160, 105, 225)],
            ["gris"]         = [(128, 128, 128), (200, 200, 200), (150, 150, 150)],
            ["negro"]        = [(30, 30, 30), (45, 45, 50)],
        };

        private static readonly int[,] Bayer8 =
        {
            { 0, 32,  8, 40,  2, 34, 10, 42 },
            { 48, 16, 56, 24, 50, 18, 58, 26 },
            { 12, 44,  4, 36, 14, 46,  6, 38 },
            { 60, 28, 52, 20, 62, 30, 54, 22 },
            {  3, 35, 11, 43,  1, 33,  9, 41 },
            { 51, 19, 59, 27, 49, 17, 57, 25 },
            { 15, 47,  7, 39, 13, 45,  5, 37 },
            { 63, 31, 55, 23, 61, 29, 53, 21 },
        };

        private static readonly (double L, double A, double B, int PaletteIdx)[] _smm2LabPrototypes = BuildSmm2Prototypes();
        private static readonly (double L, double A, double B)[] _smm2PaletteLab = Smm2Palette.Select(p => SrgbToLab(p.R, p.G, p.B)).ToArray();
        private static readonly (double R, double G, double B)[] _smm2PaletteLinear = Smm2Palette.Select(p => (SrgbToLinear(p.R / 255.0), SrgbToLinear(p.G / 255.0), SrgbToLinear(p.B / 255.0))).ToArray();

        private static (double L, double A, double B, int PaletteIdx)[] BuildSmm2Prototypes()
        {
            List<(double, double, double, int)> list = [];
            for (int k = 0; k < Smm2Palette.Length; k++)
            {
                Smm2ColorEntry p = Smm2Palette[k];
                (double l, double a, double b) = SrgbToLab(p.R, p.G, p.B);
                list.Add((l, a, b, k));
                if (Smm2References.TryGetValue(p.Name, out var refs))
                {
                    foreach ((byte r, byte g, byte b2) in refs)
                    {
                        (double rl, double ra, double rb) = SrgbToLab(r, g, b2);
                        list.Add((rl, ra, rb, k));
                    }
                }
            }

            return list.ToArray();
        }

        public static PrinterProcessedResult Process(byte[] sourceImageBytes, PrinterProcessOptions options)
        {
            using SKBitmap decoded = SKBitmap.Decode(sourceImageBytes)
                ?? throw new InvalidOperationException("Could not decode the selected image.");

            return options.Preset == PrinterGamePreset.Splatoon3
                ? ProcessSplatoon(decoded, options)
                : ProcessSmm2(decoded, options);
        }

        private static SKBitmap FitBitmap(SKBitmap source, int targetW, int targetH, PrinterFitMode fit, SKColor bgColor, bool nearest)
        {
            SKBitmap dest = new(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using SKCanvas canvas = new(dest);
            canvas.Clear(bgColor);

            float sw = source.Width;
            float sh = source.Height;
            SKRect dstRect;

            if (fit == PrinterFitMode.Stretch)
            {
                dstRect = new SKRect(0, 0, targetW, targetH);
            }
            else if (fit == PrinterFitMode.Cover)
            {
                float scale = Math.Max(targetW / sw, targetH / sh);
                float dw = sw * scale;
                float dh = sh * scale;
                dstRect = new SKRect((targetW - dw) / 2f, (targetH - dh) / 2f, (targetW + dw) / 2f, (targetH + dh) / 2f);
            }
            else
            {
                float scale = Math.Min(targetW / sw, targetH / sh);
                float dw = sw * scale;
                float dh = sh * scale;
                dstRect = new SKRect((targetW - dw) / 2f, (targetH - dh) / 2f, (targetW + dw) / 2f, (targetH + dh) / 2f);
            }

            SKSamplingOptions sampling = nearest
                ? new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)
                : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

            using SKImage img = SKImage.FromBitmap(source);
            canvas.DrawImage(img, dstRect, sampling);
            return dest;
        }

        private static PrinterProcessedResult ProcessSplatoon(SKBitmap source, PrinterProcessOptions options)
        {
            const int w = SplatoonWidth;
            const int h = SplatoonHeight;

            using SKBitmap fitted = FitBitmap(source, w, h, options.Fit, SKColors.White, options.PixelArtNearest);
            SKColor[] pixels = fitted.Pixels;

            double[,] gray = new double[h, w];
            double[,] lstar = new double[h, w];
            bool allBinary = true;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    SKColor px = pixels[y * w + x];
                    double g = 0.299 * px.Red + 0.587 * px.Green + 0.114 * px.Blue;
                    gray[y, x] = g;
                    if (g > 0.5 && g < 254.5)
                    {
                        allBinary = false;
                    }

                    double linR = SrgbToLinear(px.Red / 255.0);
                    double linG = SrgbToLinear(px.Green / 255.0);
                    double linB = SrgbToLinear(px.Blue / 255.0);
                    double yLum = 0.2126 * linR + 0.7152 * linG + 0.0722 * linB;
                    lstar[y, x] = LinearToLStar(yLum);
                }
            }

            bool[,] mask;
            if (options.Detector == PrinterDetectorMode.SplatoonSobelEdges)
            {
                mask = DetectSobelEdges(lstar, options.Threshold, options.Invert);
            }
            else if (options.Detector == PrinterDetectorMode.SplatoonHardThreshold || allBinary)
            {
                mask = new bool[h, w];
                double thresh = options.Threshold;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        mask[y, x] = options.Invert ? gray[y, x] >= thresh : gray[y, x] < thresh;
                    }
                }
            }
            else
            {
                double[,] sharpened = UnsharpMask3x3(lstar, 0.6);
                double[,] tone = MapToneFromLStar(lstar, sharpened, options.Threshold, options.Invert);

                mask = options.Detector switch
                {
                    PrinterDetectorMode.SplatoonAtkinson => Dither1BitAtkinson(tone),
                    PrinterDetectorMode.SplatoonBayer8 => Dither1BitBayer(tone),
                    _ => Dither1BitFloydSteinberg(tone),
                };
            }

            List<PrinterStroke> strokes = [];
            int inkCount = 0;
            for (int y = 0; y < h; y++)
            {
                int x = 0;
                while (x < w)
                {
                    if (!mask[y, x])
                    {
                        x++;
                        continue;
                    }

                    int x0 = x;
                    while (x < w && mask[y, x])
                    {
                        inkCount++;
                        x++;
                    }

                    strokes.Add(new PrinterStroke(y, x0, x - 1));
                }
            }

            List<PrinterColorTask> tasks = strokes.Count > 0
                ? [new PrinterColorTask("Black Ink", null, IsEraser: false, strokes)]
                : [];

            byte[] preview = RenderSplatoonPreviewPng(mask);

            return new PrinterProcessedResult
            {
                Preset = PrinterGamePreset.Splatoon3,
                Width = w,
                Height = h,
                SplatoonMask = mask,
                PreviewPng = preview,
                InkPixelCount = inkCount,
                TotalStrokes = strokes.Count,
                Tasks = tasks,
            };
        }

        private static PrinterProcessedResult ProcessSmm2(SKBitmap source, PrinterProcessOptions options)
        {
            const int w = Smm2Width;
            const int h = Smm2Height;

            int bgIdx = Math.Clamp(options.Smm2BackgroundIndex, 0, Smm2Palette.Length - 1);
            Smm2ColorEntry bgEntry = Smm2Palette[bgIdx];
            SKColor bgColor = new(bgEntry.R, bgEntry.G, bgEntry.B);

            int[,] indices;
            if (options.Detector == PrinterDetectorMode.Smm2SolidCielab)
            {
                int factor = options.PixelArtNearest ? 1 : 4;
                using SKBitmap hi = FitBitmap(source, w * factor, h * factor, options.Fit, bgColor, options.PixelArtNearest);
                indices = QuantizeSmm2SolidCielab(hi, w, h, factor);
            }
            else
            {
                using SKBitmap fitted = FitBitmap(source, w, h, options.Fit, bgColor, options.PixelArtNearest);
                indices = options.Detector switch
                {
                    PrinterDetectorMode.Smm2FloydSteinberg => DitherSmm2ErrorDiffusion(fitted, atkinson: false),
                    PrinterDetectorMode.Smm2Atkinson => DitherSmm2ErrorDiffusion(fitted, atkinson: true),
                    PrinterDetectorMode.Smm2Bayer8 => DitherSmm2Bayer(fitted),
                    PrinterDetectorMode.Smm2RgbNearest => QuantizeSmm2RgbNearest(fitted),
                    _ => QuantizeSmm2SolidCielab(fitted, w, h, 1),
                };
            }

            // Build layered tasks (largest non-white color area first, crossing over later colors)
            int[] counts = new int[Smm2Palette.Length];
            int nonWhiteCount = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int c = indices[y, x];
                    counts[c]++;
                    if (c != Smm2WhiteIndex)
                    {
                        nonWhiteCount++;
                    }
                }
            }

            List<int> order = Enumerable.Range(0, Smm2Palette.Length)
                .Where(k => k != Smm2WhiteIndex && counts[k] > 0)
                .OrderByDescending(k => counts[k])
                .ToList();

            List<PrinterColorTask> tasks = [];
            int totalStrokes = 0;

            for (int idxPos = 0; idxPos < order.Count; idxPos++)
            {
                int colorIdx = order[idxPos];
                HashSet<int> laterColors = options.Smm2LayeredOptimization
                    ? order.Skip(idxPos + 1).ToHashSet()
                    : [];

                List<PrinterStroke> strokes = BuildSmm2LayerStrokes(indices, colorIdx, laterColors);
                if (strokes.Count > 0)
                {
                    totalStrokes += strokes.Count;
                    tasks.Add(new PrinterColorTask(Smm2Palette[colorIdx].DisplayName, colorIdx, IsEraser: false, strokes));
                }
            }

            byte[] preview = RenderSmm2PreviewPng(indices);

            return new PrinterProcessedResult
            {
                Preset = PrinterGamePreset.Smm2,
                Width = w,
                Height = h,
                Smm2Indices = indices,
                PreviewPng = preview,
                InkPixelCount = nonWhiteCount,
                TotalStrokes = totalStrokes,
                Tasks = tasks,
            };
        }

        private static List<PrinterStroke> BuildSmm2LayerStrokes(int[,] indices, int colorIdx, HashSet<int> laterColors)
        {
            int h = indices.GetLength(0);
            int w = indices.GetLength(1);
            List<PrinterStroke> result = [];

            for (int y = 0; y < h; y++)
            {
                int x = 0;
                while (x < w)
                {
                    if (indices[y, x] != colorIdx)
                    {
                        x++;
                        continue;
                    }

                    int start = x;
                    int lastOwn = x;
                    while (x < w && (indices[y, x] == colorIdx || laterColors.Contains(indices[y, x])))
                    {
                        if (indices[y, x] == colorIdx)
                        {
                            lastOwn = x;
                        }

                        x++;
                    }

                    result.Add(new PrinterStroke(y, start, lastOwn));
                    x = lastOwn + 1;
                }
            }

            return result;
        }

        private static int[,] QuantizeSmm2SolidCielab(SKBitmap hi, int w, int h, int factor)
        {
            SKColor[] px = hi.Pixels;
            int hiW = w * factor;
            int[,] outIdx = new int[h, w];
            int[] votes = new int[Smm2Palette.Length];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (factor == 1)
                    {
                        SKColor c = px[y * hiW + x];
                        outIdx[y, x] = NearestSmm2Prototype(SrgbToLab(c.Red, c.Green, c.Blue));
                        continue;
                    }

                    Array.Clear(votes);
                    double sumR = 0, sumG = 0, sumB = 0;
                    for (int dy = 0; dy < factor; dy++)
                    {
                        int rowOffset = (y * factor + dy) * hiW + x * factor;
                        for (int dx = 0; dx < factor; dx++)
                        {
                            SKColor c = px[rowOffset + dx];
                            sumR += c.Red;
                            sumG += c.Green;
                            sumB += c.Blue;
                            votes[NearestSmm2Prototype(SrgbToLab(c.Red, c.Green, c.Blue))]++;
                        }
                    }

                    int maxVotes = 0;
                    for (int k = 0; k < votes.Length; k++)
                    {
                        if (votes[k] > maxVotes)
                        {
                            maxVotes = votes[k];
                        }
                    }

                    double inv = 1.0 / (factor * factor);
                    (double ml, double ma, double mb) = SrgbToLab(sumR * inv, sumG * inv, sumB * inv);
                    int best = 0;
                    double bestDist = double.PositiveInfinity;
                    for (int k = 0; k < votes.Length; k++)
                    {
                        if (votes[k] != maxVotes)
                        {
                            continue;
                        }

                        var pl = _smm2PaletteLab[k];
                        double d = (ml - pl.L) * (ml - pl.L) + (ma - pl.A) * (ma - pl.A) + (mb - pl.B) * (mb - pl.B);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = k;
                        }
                    }

                    outIdx[y, x] = best;
                }
            }

            return outIdx;
        }

        private static int[,] QuantizeSmm2RgbNearest(SKBitmap fitted)
        {
            int w = fitted.Width;
            int h = fitted.Height;
            SKColor[] px = fitted.Pixels;
            int[,] outIdx = new int[h, w];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    SKColor c = px[y * w + x];
                    int best = 0;
                    int bestDist = int.MaxValue;
                    for (int k = 0; k < Smm2Palette.Length; k++)
                    {
                        Smm2ColorEntry p = Smm2Palette[k];
                        int dr = c.Red - p.R;
                        int dg = c.Green - p.G;
                        int db = c.Blue - p.B;
                        int d = dr * dr + dg * dg + db * db;
                        if (d < bestDist)
                        {
                            bestDist = d;
                            best = k;
                        }
                    }

                    outIdx[y, x] = best;
                }
            }

            return outIdx;
        }

        private static int[,] DitherSmm2ErrorDiffusion(SKBitmap fitted, bool atkinson)
        {
            int w = fitted.Width;
            int h = fitted.Height;
            SKColor[] px = fitted.Pixels;
            double[,,] state = new double[h, w, 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    SKColor c = px[y * w + x];
                    state[y, x, 0] = SrgbToLinear(c.Red / 255.0);
                    state[y, x, 1] = SrgbToLinear(c.Green / 255.0);
                    state[y, x, 2] = SrgbToLinear(c.Blue / 255.0);
                }
            }

            int[,] outIdx = new int[h, w];
            for (int y = 0; y < h; y++)
            {
                bool even = (y & 1) == 0;
                int dx = even ? 1 : -1;
                for (int i = 0; i < w; i++)
                {
                    int x = even ? i : (w - 1 - i);
                    double r = Math.Clamp(state[y, x, 0], 0.0, 1.0);
                    double g = Math.Clamp(state[y, x, 1], 0.0, 1.0);
                    double b = Math.Clamp(state[y, x, 2], 0.0, 1.0);

                    int k = NearestSmm2Prototype(LinearRgbToLab(r, g, b));
                    outIdx[y, x] = k;

                    var chosen = _smm2PaletteLinear[k];
                    double er = r - chosen.R;
                    double eg = g - chosen.G;
                    double eb = b - chosen.B;

                    if (atkinson)
                    {
                        Spread(state, w, h, x + dx, y, er, eg, eb, 1.0 / 8.0);
                        Spread(state, w, h, x + 2 * dx, y, er, eg, eb, 1.0 / 8.0);
                        Spread(state, w, h, x - dx, y + 1, er, eg, eb, 1.0 / 8.0);
                        Spread(state, w, h, x, y + 1, er, eg, eb, 1.0 / 8.0);
                        Spread(state, w, h, x + dx, y + 1, er, eg, eb, 1.0 / 8.0);
                        Spread(state, w, h, x, y + 2, er, eg, eb, 1.0 / 8.0);
                    }
                    else
                    {
                        Spread(state, w, h, x + dx, y, er, eg, eb, 7.0 / 16.0);
                        Spread(state, w, h, x - dx, y + 1, er, eg, eb, 3.0 / 16.0);
                        Spread(state, w, h, x, y + 1, er, eg, eb, 5.0 / 16.0);
                        Spread(state, w, h, x + dx, y + 1, er, eg, eb, 1.0 / 16.0);
                    }
                }
            }

            return outIdx;
        }

        private static void Spread(double[,,] state, int w, int h, int x, int y, double er, double eg, double eb, double weight)
        {
            if (x >= 0 && x < w && y >= 0 && y < h)
            {
                state[y, x, 0] += er * weight;
                state[y, x, 1] += eg * weight;
                state[y, x, 2] += eb * weight;
            }
        }

        private static int[,] DitherSmm2Bayer(SKBitmap fitted)
        {
            int w = fitted.Width;
            int h = fitted.Height;
            SKColor[] px = fitted.Pixels;
            int[,] outIdx = new int[h, w];
            int n = Smm2Palette.Length;

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    SKColor c = px[y * w + x];
                    double vr = SrgbToLinear(c.Red / 255.0);
                    double vg = SrgbToLinear(c.Green / 255.0);
                    double vb = SrgbToLinear(c.Blue / 255.0);
                    double threshold = (Bayer8[y & 7, x & 7] + 0.5) / 64.0;

                    int bestA = 0, bestB = 0;
                    double bestT = 0, bestErr = double.PositiveInfinity;

                    for (int a = 0; a < n; a++)
                    {
                        var pa = _smm2PaletteLinear[a];
                        for (int b = a + 1; b < n; b++)
                        {
                            var pb = _smm2PaletteLinear[b];
                            double abr = pb.R - pa.R;
                            double abg = pb.G - pa.G;
                            double abb = pb.B - pa.B;
                            double den = abr * abr + abg * abg + abb * abb + 1e-12;
                            double t = Math.Clamp(((vr - pa.R) * abr + (vg - pa.G) * abg + (vb - pa.B) * abb) / den, 0.0, 1.0);
                            double pr = pa.R + t * abr;
                            double pg = pa.G + t * abg;
                            double pb2 = pa.B + t * abb;
                            double err = (vr - pr) * (vr - pr) + (vg - pg) * (vg - pg) + (vb - pb2) * (vb - pb2);
                            if (err < bestErr)
                            {
                                bestErr = err;
                                bestA = a;
                                bestB = b;
                                bestT = t;
                            }
                        }
                    }

                    outIdx[y, x] = threshold < bestT ? bestB : bestA;
                }
            }

            return outIdx;
        }

        private static bool[,] DetectSobelEdges(double[,] lstar, int threshold, bool invert)
        {
            int h = lstar.GetLength(0);
            int w = lstar.GetLength(1);
            bool[,] mask = new bool[h, w];
            // Map threshold 0..255 to sensitivity (higher threshold = stronger edges needed)
            double cutoff = Math.Clamp(threshold / 255.0, 0.05, 0.95) * 1.1;

            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    double gx =
                        -lstar[y - 1, x - 1] + lstar[y - 1, x + 1]
                        - 2.0 * lstar[y, x - 1] + 2.0 * lstar[y, x + 1]
                        - lstar[y + 1, x - 1] + lstar[y + 1, x + 1];
                    double gy =
                        -lstar[y - 1, x - 1] - 2.0 * lstar[y - 1, x] - lstar[y - 1, x + 1]
                        + lstar[y + 1, x - 1] + 2.0 * lstar[y + 1, x] + lstar[y + 1, x + 1];

                    double mag = Math.Sqrt(gx * gx + gy * gy);
                    bool edge = mag >= cutoff;
                    mask[y, x] = invert ? !edge : edge;
                }
            }

            return mask;
        }

        private static double[,] UnsharpMask3x3(double[,] src, double amount)
        {
            int h = src.GetLength(0);
            int w = src.GetLength(1);
            double[,] dst = new double[h, w];

            for (int y = 0; y < h; y++)
            {
                int ym = Math.Max(0, y - 1);
                int yp = Math.Min(h - 1, y + 1);
                for (int x = 0; x < w; x++)
                {
                    int xm = Math.Max(0, x - 1);
                    int xp = Math.Min(w - 1, x + 1);
                    double blur = (
                        src[ym, xm] + 2 * src[ym, x] + src[ym, xp] +
                        2 * src[y, xm] + 4 * src[y, x] + 2 * src[y, xp] +
                        src[yp, xm] + 2 * src[yp, x] + src[yp, xp]) / 16.0;
                    double diff = src[y, x] - blur;
                    dst[y, x] = Math.Abs(diff) < (2.0 / 255.0)
                        ? src[y, x]
                        : Math.Clamp(src[y, x] + amount * diff, 0.0, 1.0);
                }
            }

            return dst;
        }

        private static double[,] MapToneFromLStar(double[,] rawL, double[,] sharpL, int threshold, bool invert)
        {
            int h = rawL.GetLength(0);
            int w = rawL.GetLength(1);
            double[,] tone = new double[h, w];
            double t = LinearToLStar(SrgbToLinear(Math.Clamp(threshold, 0, 255) / 255.0));

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    double v;
                    if (t <= 0.0)
                    {
                        v = 1.0;
                    }
                    else if (t >= 1.0)
                    {
                        v = rawL[y, x] > 0.94 ? 1.0 : 0.0;
                    }
                    else
                    {
                        double s = sharpL[y, x];
                        v = s < t ? (0.5 * s / t) : (0.5 + 0.5 * (s - t) / (1.0 - t));
                        v = Math.Clamp(v, 0.0, 1.0);
                        if (rawL[y, x] < 0.06) v = 0.0;
                        else if (rawL[y, x] > 0.94) v = 1.0;
                    }

                    tone[y, x] = invert ? 1.0 - v : v;
                }
            }

            return tone;
        }

        private static bool[,] Dither1BitFloydSteinberg(double[,] tone)
        {
            int h = tone.GetLength(0);
            int w = tone.GetLength(1);
            double[,] buf = (double[,])tone.Clone();
            bool[,] ink = new bool[h, w];

            for (int y = 0; y < h; y++)
            {
                bool ltr = (y & 1) == 0;
                int d = ltr ? 1 : -1;
                for (int i = 0; i < w; i++)
                {
                    int x = ltr ? i : (w - 1 - i);
                    double v = Math.Clamp(buf[y, x], 0.0, 1.0);
                    bool white = v >= 0.5;
                    ink[y, x] = !white;
                    double err = v - (white ? 1.0 : 0.0);

                    int xd = x + d;
                    if (xd >= 0 && xd < w) buf[y, xd] += err * (7.0 / 16.0);
                    if (y + 1 < h)
                    {
                        if (x - d >= 0 && x - d < w) buf[y + 1, x - d] += err * (3.0 / 16.0);
                        buf[y + 1, x] += err * (5.0 / 16.0);
                        if (xd >= 0 && xd < w) buf[y + 1, xd] += err * (1.0 / 16.0);
                    }
                }
            }

            return ink;
        }

        private static bool[,] Dither1BitAtkinson(double[,] tone)
        {
            int h = tone.GetLength(0);
            int w = tone.GetLength(1);
            double[,] buf = (double[,])tone.Clone();
            bool[,] ink = new bool[h, w];
            ReadOnlySpan<(int Dy, int Dx)> offsets = [(0, 1), (0, 2), (1, -1), (1, 0), (1, 1), (2, 0)];

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    double v = Math.Clamp(buf[y, x], 0.0, 1.0);
                    bool white = v >= 0.5;
                    ink[y, x] = !white;
                    double err = (v - (white ? 1.0 : 0.0)) / 8.0;

                    foreach ((int dy, int dx) in offsets)
                    {
                        int yy = y + dy;
                        int xx = x + dx;
                        if (yy >= 0 && yy < h && xx >= 0 && xx < w)
                        {
                            buf[yy, xx] += err;
                        }
                    }
                }
            }

            return ink;
        }

        private static bool[,] Dither1BitBayer(double[,] tone)
        {
            int h = tone.GetLength(0);
            int w = tone.GetLength(1);
            bool[,] ink = new bool[h, w];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    double thresh = (Bayer8[y & 7, x & 7] + 0.5) / 64.0;
                    ink[y, x] = tone[y, x] < thresh;
                }
            }

            return ink;
        }

        private static byte[] RenderSplatoonPreviewPng(bool[,] mask)
        {
            int h = mask.GetLength(0);
            int w = mask.GetLength(1);
            using SKBitmap bmp = new(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
            SKColor[] px = new SKColor[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    px[y * w + x] = mask[y, x] ? SKColors.Black : SKColors.White;
                }
            }

            bmp.Pixels = px;
            using SKImage img = SKImage.FromBitmap(bmp);
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static byte[] RenderSmm2PreviewPng(int[,] indices)
        {
            int h = indices.GetLength(0);
            int w = indices.GetLength(1);
            using SKBitmap bmp = new(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
            SKColor[] px = new SKColor[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Smm2ColorEntry c = Smm2Palette[indices[y, x]];
                    px[y * w + x] = new SKColor(c.R, c.G, c.B);
                }
            }

            bmp.Pixels = px;
            using SKImage img = SKImage.FromBitmap(bmp);
            using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static double SrgbToLinear(double c)
        {
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private static double LinearToLStar(double y)
        {
            double f = y > 0.008856 ? Math.Cbrt(y) : (7.787 * y + 16.0 / 116.0);
            return Math.Clamp((116.0 * f - 16.0) / 100.0, 0.0, 1.0);
        }

        private static (double L, double A, double B) SrgbToLab(double r, double g, double b)
        {
            return LinearRgbToLab(SrgbToLinear(r / 255.0), SrgbToLinear(g / 255.0), SrgbToLinear(b / 255.0));
        }

        private static (double L, double A, double B) LinearRgbToLab(double lr, double lg, double lb)
        {
            double x = (0.4124564 * lr + 0.3575761 * lg + 0.1804375 * lb) / 0.95047;
            double y = (0.2126729 * lr + 0.7151522 * lg + 0.0721750 * lb) / 1.00000;
            double z = (0.0193339 * lr + 0.1191920 * lg + 0.9503041 * lb) / 1.08883;

            static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t + 16.0 / 116.0);

            double fx = F(x);
            double fy = F(y);
            double fz = F(z);
            return (116.0 * fy - 16.0, 500.0 * (fx - fy), 200.0 * (fy - fz));
        }

        private static int NearestSmm2Prototype((double L, double A, double B) lab)
        {
            int best = 0;
            double bestDist = double.PositiveInfinity;
            var protos = _smm2LabPrototypes;

            for (int i = 0; i < protos.Length; i++)
            {
                double dl = lab.L - protos[i].L;
                double da = lab.A - protos[i].A;
                double db = lab.B - protos[i].B;
                double d = dl * dl + da * da + db * db;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = protos[i].PaletteIdx;
                }
            }

            return best;
        }
    }
}
