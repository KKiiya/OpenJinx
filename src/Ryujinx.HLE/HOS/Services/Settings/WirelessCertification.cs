using SkiaSharp;
using System;

namespace Ryujinx.HLE.HOS.Services.Settings
{
    /// <summary>
    /// The picture of the "Wireless E-Label" page of the HOME Menu settings. A console has it in its factory
    /// partition; here it says that there is none. The HOME Menu stops when it isn't a PNG.
    /// </summary>
    static class WirelessCertification
    {
        private const int Width = 1120;
        private const int Height = 480;

        private static readonly Lazy<byte[]> _file = new(Draw);

        public static byte[] File => _file.Value;

        private static byte[] Draw()
        {
            using SKBitmap bitmap = new(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            using SKCanvas canvas = new(bitmap);
            using SKFont font = new(SKTypeface.Default, 28);
            using SKPaint paint = new() { Color = new SKColor(0x2D, 0x2D, 0x2D), IsAntialias = true };

            canvas.Clear(SKColors.White);
            canvas.DrawText("No wireless certification: this console is emulated.", Width / 2f, Height / 2f, SKTextAlign.Center, font, paint);
            canvas.Flush();

            using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);

            return data.ToArray();
        }
    }
}
