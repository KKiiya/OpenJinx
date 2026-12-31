using SkiaSharp;
using System;

namespace Ryujinx.Ava.Systems.PostPrinter
{
    public readonly record struct SplatoonCanvasGeometry(
        int FrameWidth,
        int FrameHeight,
        float CanvasX0,
        float CanvasY0,
        float CellW,
        float CellH,
        float ScaleK)
    {
        public (float X, float Y) CellToTouch1280(int row, int col)
        {
            float px = CanvasX0 + (col + 0.5f) * CellW;
            float py = CanvasY0 + (row + 0.5f) * CellH;
            return (px / FrameWidth * 1280f, py / FrameHeight * 720f);
        }

        // Convert a reference 1920x1080 UI coordinate (e.g. Clear / Small Pen / Small Eraser)
        // directly into 1280x720 Switch touch space.
        public static (float X, float Y) UiRefToTouch1280(float refX1920, float refY1080)
        {
            return (refX1920 * (1280f / 1920f), refY1080 * (720f / 1080f));
        }
    }

    public static class CanvasReadback
    {
        // Reference 1920x1080 canvas fraction when fullscreen/raw framebuffer (pure 16:9).
        // Exact fallback if canvas detection ever cannot find bright/ink bounds.
        private const float DefaultSplatoonU0 = 310f / 1920f;
        private const float DefaultSplatoonV0 = 290f / 1080f;
        private const float DefaultSplatoonUSpan = 1300f / 1920f;

        // SMM2 exact normalized canvas bounds inside 16:9 framebuffer (from dibujar_smm2.py)
        private const float Smm2U0 = 0.25f;
        private const float Smm2V0 = 79f / 360f;
        private const float Smm2USpan = 0.5f;
        private const float Smm2VSpan = 0.5f;

        public static SplatoonCanvasGeometry DetectSplatoonCanvas(SKBitmap frame)
        {
            int w = frame.Width;
            int h = frame.Height;
            SKColor[] pixels = frame.Pixels;

            // Search middle region for the white/ink canvas (independent of resolution/scale).
            int xStart = (int)(w * 0.10f);
            int xEnd = (int)(w * 0.90f);
            int yStart = (int)(h * 0.20f);
            int yEnd = (int)(h * 0.82f);

            int[] colHits = new int[xEnd - xStart];
            int[] rowHits = new int[yEnd - yStart];

            for (int y = yStart; y < yEnd; y++)
            {
                int rowBase = y * w;
                int rCount = 0;
                for (int x = xStart; x < xEnd; x++)
                {
                    SKColor c = pixels[rowBase + x];
                    int lum = (c.Red + c.Green + c.Blue) / 3;
                    int maxC = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                    if (lum >= 225 || maxC <= 45)
                    {
                        colHits[x - xStart]++;
                        rCount++;
                    }
                }

                rowHits[y - yStart] = rCount;
            }

            int minColHits = Math.Max(20, (int)(h * 0.12f));
            int minRowHits = Math.Max(60, (int)(w * 0.30f));

            int x0 = -1, x1 = -1;
            for (int i = 0; i < colHits.Length; i++)
            {
                if (colHits[i] >= minColHits)
                {
                    if (x0 < 0) x0 = xStart + i;
                    x1 = xStart + i;
                }
            }

            int y0 = -1, y1 = -1;
            for (int i = 0; i < rowHits.Length; i++)
            {
                if (rowHits[i] >= minRowHits)
                {
                    if (y0 < 0) y0 = yStart + i;
                    y1 = yStart + i;
                }
            }

            float detectedW = x1 - x0 + 1;
            float detectedH = y1 - y0 + 1;

            // Sanity-check: Splatoon 3 canvas is ~67.7% of framebuffer width and ~44.8% of height.
            if (x0 >= 0 && y0 >= 0 &&
                detectedW >= w * 0.55f && detectedW <= w * 0.80f &&
                detectedH >= h * 0.35f && detectedH <= h * 0.55f)
            {
                float cellW = detectedW / PrinterImageProcessor.SplatoonWidth;
                // Canvas pixels are square; using cellW avoids bottom-bezel distortion on row 119.
                float cellH = cellW * ((float)h / (w * 9f / 16f));
                return new SplatoonCanvasGeometry(w, h, x0, y0, cellW, cellH, detectedW / (DefaultSplatoonUSpan * w));
            }

            // Clean fallback using exact normalized 16:9 coordinates.
            float fx0 = DefaultSplatoonU0 * w;
            float fy0 = DefaultSplatoonV0 * h;
            float fCellW = (DefaultSplatoonUSpan * w) / PrinterImageProcessor.SplatoonWidth;
            float fCellH = fCellW * ((float)h / (w * 9f / 16f));
            return new SplatoonCanvasGeometry(w, h, fx0, fy0, fCellW, fCellH, 1f);
        }

        public static bool[,] ReadSplatoonCanvas(SKBitmap frame, SplatoonCanvasGeometry geom, (float X, float Y)? lastTouch1280 = null)
        {
            int fw = frame.Width;
            int fh = frame.Height;
            SKColor[] pixels = frame.Pixels;

            bool[,] actual = new bool[PrinterImageProcessor.SplatoonHeight, PrinterImageProcessor.SplatoonWidth];

            float ringX = -1000f, ringY = -1000f;
            float ringRadiusSq = 0f;
            if (lastTouch1280.HasValue)
            {
                ringX = lastTouch1280.Value.X / 1280f * fw;
                ringY = lastTouch1280.Value.Y / 720f * fh;
                float r = 14f * (fw / 1920f);
                ringRadiusSq = r * r;
            }

            float marginX = Math.Min(geom.CellW * 0.22f, 1.0f);
            float marginY = Math.Min(geom.CellH * 0.22f, 1.0f);

            for (int r = 0; r < PrinterImageProcessor.SplatoonHeight; r++)
            {
                float ya = geom.CanvasY0 + r * geom.CellH;
                float yb = ya + geom.CellH;
                int iy0 = Math.Clamp((int)MathF.Floor(ya + marginY), 0, fh - 1);
                int iy1 = Math.Clamp((int)MathF.Ceiling(yb - marginY), iy0 + 1, fh);

                // Row 119 is partially covered by the bottom bezel; sample its visible top strip.
                if (r == PrinterImageProcessor.SplatoonHeight - 1)
                {
                    iy0 = Math.Clamp((int)MathF.Floor(ya), 0, fh - 1);
                    iy1 = Math.Clamp(iy0 + Math.Max(1, (int)MathF.Round(geom.CellH * 0.45f)), iy0 + 1, fh);
                }

                for (int c = 0; c < PrinterImageProcessor.SplatoonWidth; c++)
                {
                    float xa = geom.CanvasX0 + c * geom.CellW;
                    float xb = xa + geom.CellW;
                    int ix0 = Math.Clamp((int)MathF.Floor(xa + marginX), 0, fw - 1);
                    int ix1 = Math.Clamp((int)MathF.Ceiling(xb - marginX), ix0 + 1, fw);

                    int dark = 0;
                    int total = 0;
                    int darkAll = 0;
                    int totalAll = 0;

                    for (int py = iy0; py < iy1; py++)
                    {
                        int rowBase = py * fw;
                        float dy = py - ringY;
                        for (int px = ix0; px < ix1; px++)
                        {
                            SKColor col = pixels[rowBase + px];
                            int lum = (col.Red + col.Green + col.Blue) / 3;
                            bool isInk = lum < 88;
                            totalAll++;
                            if (isInk) darkAll++;

                            // Skip gray touch-cursor ring pixels near the last touch point.
                            float dx = px - ringX;
                            if (ringRadiusSq > 0f && (dx * dx + dy * dy) <= ringRadiusSq && lum >= 80 && lum <= 205)
                            {
                                continue;
                            }

                            total++;
                            if (isInk) dark++;
                        }
                    }

                    float coverage = total > 0 ? (float)dark / total : (totalAll > 0 ? (float)darkAll / totalAll : 0f);
                    actual[r, c] = coverage > 0.5f;
                }
            }

            return actual;
        }

        public static int[,] ReadSmm2Canvas(SKBitmap frame)
        {
            int fw = frame.Width;
            int fh = frame.Height;
            SKColor[] pixels = frame.Pixels;

            float x0 = Smm2U0 * fw;
            float y0 = Smm2V0 * fh;
            float cellW = (Smm2USpan * fw) / PrinterImageProcessor.Smm2Width;
            float cellH = (Smm2VSpan * fh) / PrinterImageProcessor.Smm2Height;

            int[,] actual = new int[PrinterImageProcessor.Smm2Height, PrinterImageProcessor.Smm2Width];
            const int tolerance = 28;

            for (int r = 0; r < PrinterImageProcessor.Smm2Height; r++)
            {
                int py = Math.Clamp((int)MathF.Floor(y0 + (r + 0.5f) * cellH), 0, fh - 1);
                int rowBase = py * fw;

                for (int c = 0; c < PrinterImageProcessor.Smm2Width; c++)
                {
                    int px = Math.Clamp((int)MathF.Floor(x0 + (c + 0.5f) * cellW), 0, fw - 1);
                    SKColor col = pixels[rowBase + px];

                    int bestIdx = -1;
                    int bestMaxDiff = int.MaxValue;
                    for (int k = 0; k < PrinterImageProcessor.Smm2Palette.Length; k++)
                    {
                        Smm2ColorEntry entry = PrinterImageProcessor.Smm2Palette[k];
                        int diff = Math.Max(
                            Math.Abs(col.Red - entry.R),
                            Math.Max(Math.Abs(col.Green - entry.G), Math.Abs(col.Blue - entry.B)));
                        if (diff < bestMaxDiff)
                        {
                            bestMaxDiff = diff;
                            bestIdx = k;
                        }
                    }

                    actual[r, c] = bestMaxDiff <= tolerance ? bestIdx : -1;
                }
            }

            return actual;
        }
    }
}
