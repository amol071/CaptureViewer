using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CaptureViewer;

public enum FramePixelFormat { Yuy2, Bgra32 }

/// <summary>Layout of raw frames coming out of the sample grabber.</summary>
public sealed record FrameFormat(int Width, int Height, int Stride, FramePixelFormat PixelFormat, bool BottomUp, double Fps)
{
    public int BytesPerPixel => PixelFormat == FramePixelFormat.Yuy2 ? 2 : 4;
    public int FrameSize => Stride * Height;
    public override string ToString() => $"{Width}x{Height} {PixelFormat}";
}

internal static class FrameTools
{
    /// <summary>Converts a raw frame to a 32bpp bitmap (YUY2 uses BT.709 for HD, BT.601 for SD).</summary>
    public static Bitmap ToBitmap(byte[] data, FrameFormat f)
    {
        var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            int outStride = bd.Stride;
            var row = new byte[f.Width * 4];

            if (f.PixelFormat == FramePixelFormat.Bgra32)
            {
                for (int y = 0; y < f.Height; y++)
                {
                    int srcY = f.BottomUp ? f.Height - 1 - y : y;
                    int src = srcY * f.Stride;
                    if (src + f.Width * 4 > data.Length) break;
                    Marshal.Copy(data, src, bd.Scan0 + y * outStride, f.Width * 4);
                }
            }
            else
            {
                bool hd = f.Height >= 720;
                // Fixed-point coefficients (x256), limited range input
                int cr = hd ? 459 : 409, cbG = hd ? 55 : 100, crG = hd ? 136 : 208, cb = hd ? 541 : 516;

                for (int y = 0; y < f.Height; y++)
                {
                    int src = y * f.Stride;
                    if (src + f.Width * 2 > data.Length) break;
                    int o = 0;
                    for (int x = 0; x + 1 < f.Width; x += 2, src += 4)
                    {
                        int y0 = data[src] - 16, u = data[src + 1] - 128, y1 = data[src + 2] - 16, v = data[src + 3] - 128;
                        int c0 = 298 * y0, c1 = 298 * y1;
                        int rAdd = cr * v + 128, gAdd = -cbG * u - crG * v + 128, bAdd = cb * u + 128;

                        row[o++] = Clamp((c0 + bAdd) >> 8);
                        row[o++] = Clamp((c0 + gAdd) >> 8);
                        row[o++] = Clamp((c0 + rAdd) >> 8);
                        row[o++] = 255;
                        row[o++] = Clamp((c1 + bAdd) >> 8);
                        row[o++] = Clamp((c1 + gAdd) >> 8);
                        row[o++] = Clamp((c1 + rAdd) >> 8);
                        row[o++] = 255;
                    }
                    Marshal.Copy(row, 0, bd.Scan0 + y * outStride, f.Width * 4);
                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        return bmp;
    }

    static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <summary>Saves a bitmap as PNG or JPG and returns the full path.</summary>
    public static string SaveImage(Bitmap bmp, string folder, string format)
    {
        Directory.CreateDirectory(folder);
        bool jpg = format.Equals("JPG", StringComparison.OrdinalIgnoreCase);
        string path = UniquePath(folder, $"CaptureViewer_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}", jpg ? ".jpg" : ".png");

        if (jpg)
        {
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var ps = new EncoderParameters(1);
            ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            bmp.Save(path, codec, ps);
        }
        else bmp.Save(path, ImageFormat.Png);
        return path;
    }

    public static string UniquePath(string folder, string baseName, string ext)
    {
        string path = Path.Combine(folder, baseName + ext);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{baseName}_{i}{ext}");
        return path;
    }
}
