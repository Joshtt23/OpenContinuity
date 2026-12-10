// Webcam frames: phone JPEG -> rotate (clockwise, as camera.frame's rot says) -> mirror (horizontal flip of the
// upright picture) -> letterbox into the size the app chose -> NV12, BT.709 limited range (Y 16-235, UV 16-240).
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace FoldLink;

static class Nv12
{
    public const long MaxPixels = 64_000_000;

    /// Converts one JPEG. Throws on an undecodable image.
    public static byte[] FromJpeg(byte[] jpeg, int rot, bool mirror, int width, int height)
    {
        using var ms = new MemoryStream(jpeg, writable: false);
        using var src = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false);
        // dimensions come from the header (validateImageData: false decodes no pixels yet): refuse huge images
        if ((long)src.Width * src.Height > MaxPixels) throw new InvalidDataException($"frame {src.Width}x{src.Height} too large");
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.Transform = Transform(src.Width, src.Height, rot, mirror, width, height);
            using var attrs = new ImageAttributes();
            attrs.SetWrapMode(WrapMode.TileFlipXY);              // no dark fringe at the picture's edges
            g.DrawImage(src, new Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
        }
        return FromBitmap(bmp);
    }

    /// Source pixel space -> output: centre, rotate clockwise, mirror, scale to fit (letterbox), centre on the output.
    public static Matrix Transform(int srcW, int srcH, int rot, bool mirror, int outW, int outH)
    {
        rot = ((rot % 360) + 360) % 360;
        bool sideways = rot == 90 || rot == 270;
        float rw = sideways ? srcH : srcW, rh = sideways ? srcW : srcH;
        float s = Math.Min(outW / rw, outH / rh);
        var m = new Matrix();
        m.Translate(-srcW / 2f, -srcH / 2f, MatrixOrder.Append);
        m.Rotate(rot, MatrixOrder.Append);                    // y-down: positive = clockwise on screen
        m.Scale(mirror ? -s : s, s, MatrixOrder.Append);
        m.Translate(outW / 2f, outH / 2f, MatrixOrder.Append);
        return m;
    }

    /// A solid frame (the "no phone" slate).
    public static byte[] Solid(int width, int height, Color c)
    {
        var (y, u, v) = Yuv(c.R, c.G, c.B);
        var f = new byte[width * height * 3 / 2];
        Array.Fill(f, y, 0, width * height);
        for (int i = width * height; i < f.Length; i += 2) { f[i] = u; f[i + 1] = v; }
        return f;
    }

    /// BT.709 limited range, 8-bit fixed point (each chroma row sums to 0, so greys stay at U = V = 128).
    public static (byte y, byte u, byte v) Yuv(int r, int g, int b) =>
        (Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16),
         Clamp(((-26 * r - 86 * g + 112 * b + 128) >> 8) + 128),
         Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128));

    static byte Clamp(int x) => (byte)(x < 0 ? 0 : x > 255 ? 255 : x);

    static unsafe byte[] FromBitmap(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        var outp = new byte[w * h * 3 / 2];
        var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* basePtr = (byte*)d.Scan0; int stride = d.Stride;
            Parallel.For(0, h / 2, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, py =>
            {
                fixed (byte* o = outp)
                {
                    byte* r0 = basePtr + (2 * py) * stride, r1 = r0 + stride;
                    byte* y0 = o + (2 * py) * w, y1 = y0 + w, uv = o + w * h + py * w;
                    for (int x = 0; x < w; x += 2)
                    {
                        int sr = 0, sg = 0, sb = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            byte* p = (k < 2 ? r0 : r1) + (x + (k & 1)) * 4;     // BGRA
                            int b = p[0], g = p[1], r = p[2];
                            sr += r; sg += g; sb += b;
                            byte* yd = (k < 2 ? y0 : y1) + x + (k & 1);
                            *yd = Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);
                        }
                        sr = (sr + 2) >> 2; sg = (sg + 2) >> 2; sb = (sb + 2) >> 2;
                        uv[x] = Clamp(((-26 * sr - 86 * sg + 112 * sb + 128) >> 8) + 128);
                        uv[x + 1] = Clamp(((112 * sr - 102 * sg - 10 * sb + 128) >> 8) + 128);
                    }
                }
            });
        }
        finally { bmp.UnlockBits(d); }
        return outp;
    }
}
