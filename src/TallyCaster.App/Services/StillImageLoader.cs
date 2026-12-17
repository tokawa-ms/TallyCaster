using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TallyCaster.Core;
using TallyCaster.Media;

namespace TallyCaster.App.Services;

internal static class StillImageLoader
{
    public static ProgramStill Load(string path)
    {
        if (!Path.IsPathFullyQualified(path) || MediaEngine.IsNetworkPath(Path.GetFullPath(path)) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw new InvalidDataException("Expected a local JPEG, PNG or BMP file.");

        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnDemand);
        if (decoder is not (JpegBitmapDecoder or PngBitmapDecoder or BmpBitmapDecoder))
            throw new InvalidDataException("Unsupported image format.");

        BitmapFrame source = decoder.Frames[0];
        const int W = ProgramStill.Width, H = ProgramStill.Height;
        double scale = Math.Min((double)W / source.PixelWidth, (double)H / source.PixelHeight);
        int width = Math.Clamp((int)(source.PixelWidth * scale) & ~1, 2, W);
        int height = Math.Clamp((int)(source.PixelHeight * scale) & ~1, 2, H);
        var resized = new TransformedBitmap(source, new ScaleTransform((double)width / source.PixelWidth, (double)height / source.PixelHeight));
        // Premultiplied components composite transparent pixels against the black program background.
        var bitmap = new FormatConvertedBitmap(resized, PixelFormats.Pbgra32, null, 0);
        int stride = width * 4;
        byte[] rgb = new byte[height * stride];
        bitmap.CopyPixels(rgb, stride, 0);

        byte[] nv12 = new byte[W * H * 3 / 2];
        nv12.AsSpan(0, W * H).Fill(16);
        nv12.AsSpan(W * H).Fill(128);
        int left = ((W - width) / 2) & ~1, top = ((H - height) / 2) & ~1;
        for (int y = 0; y < height; y += 2)
        {
            for (int x = 0; x < width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < 2; dy++)
                {
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int p = (y + dy) * stride + (x + dx) * 4;
                        int red = rgb[p + 2], green = rgb[p + 1], blue = rgb[p];
                        nv12[(top + y + dy) * W + left + x + dx] =
                            (byte)(16 + ((47 * red + 157 * green + 16 * blue + 128) >> 8));
                        r += red;
                        g += green;
                        b += blue;
                    }
                }
                // One interleaved Cb/Cr pair per 2x2 block, in limited-range BT.709.
                int uv = W * H + (top + y) / 2 * W + left + x;
                nv12[uv] = (byte)(128 + ((-26 * r - 86 * g + 112 * b + 512) >> 10));
                nv12[uv + 1] = (byte)(128 + ((112 * r - 102 * g - 10 * b + 512) >> 10));
            }
        }
        return new ProgramStill(nv12);
    }
}
