using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DriftClock
{
    /// <summary>
    /// Captures the current desktop, downsamples it, applies a Gaussian blur, and returns the result.
    /// The downsample → blur → upsample pipeline keeps blurring a 4K desktop to < 200 ms on a modern CPU.
    /// </summary>
    public static class BlurService
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        /// <summary>
        /// Captures the combined virtual screen (all monitors merged), blurs it, and returns a bitmap.
        /// Returns null if capture fails.
        /// </summary>
        /// <param name="strength">Blur radius 1–30. Higher = smoother, slower. 8 is a good default.</param>
        /// <param name="downsample">Divide width/height by this before blurring. 3–4 is fast and visually identical.</param>
        public static Bitmap CaptureAndBlur(int strength = 8, int downsample = 4)
        {
            try
            {
                Rectangle virtualScreen = SystemInformation.VirtualScreen;
                int vw = virtualScreen.Width;
                int vh = virtualScreen.Height;
                if (vw <= 0 || vh <= 0) return null;

                // Step 1: capture
                var full = new Bitmap(vw, vh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(full))
                {
                    g.CopyFromScreen(virtualScreen.X, virtualScreen.Y, 0, 0, new Size(vw, vh), CopyPixelOperation.SourceCopy);
                }

                // Step 2: downsample
                int sw = Math.Max(1, vw / downsample);
                int sh = Math.Max(1, vh / downsample);
                var small = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.DrawImage(full, 0, 0, sw, sh);
                }
                full.Dispose();

                // Step 3: blur (separable 1D convolution, two passes)
                int effectiveStrength = Math.Max(1, strength / downsample);
                var blurred = BlurGaussian(small, effectiveStrength);
                small.Dispose();

                // Step 4: upsample back to original size
                var result = new Bitmap(vw, vh, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(result))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(blurred, 0, 0, vw, vh);
                }
                blurred.Dispose();
                return result;
            }
            catch
            {
                // Anything can fail here (no GPU access, protected content, etc.).
                return null;
            }
        }

        /// <summary>Separable Gaussian blur: two 1D passes (horizontal then vertical).</summary>
        private static Bitmap BlurGaussian(Bitmap src, int radius)
        {
            if (radius < 1) return (Bitmap)src.Clone();
            int w = src.Width, h = src.Height;
            using (var a = Lock(src))
            {
                using (var bmp2 = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                {
                    using (var b = Lock(bmp2))
                    {
                        // Horizontal
                        BlurPass(a.Data, b.Data, w, h, radius, true);
                        // Vertical
                        using (var bmp3 = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                        {
                            using (var c = Lock(bmp3))
                            {
                                BlurPass(b.Data, c.Data, w, h, radius, false);
                                return (Bitmap)bmp3.Clone();
                            }
                        }
                    }
                }
            }
        }

        /// <summary>Single 1D Gaussian pass. Src and dst are both 32bpp BGRA.</summary>
        private static void BlurPass(BitmapData src, BitmapData dst, int w, int h, int radius, bool horizontal)
        {
            int stride = src.Stride;
            var sbytes = new byte[stride * h];
            var dbytes = new byte[stride * h];
            Marshal.Copy(src.Scan0, sbytes, 0, sbytes.Length);

            // Precompute normalized 1D kernel
            float sigma = radius * 0.4f + 0.6f;
            float[] kernel = BuildKernel(radius, sigma);

            if (horizontal)
            {
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < w; x++)
                    {
                        float r = 0f, g = 0f, b = 0f, a = 0f;
                        for (int k = -radius; k <= radius; k++)
                        {
                            int px = Math.Max(0, Math.Min(w - 1, x + k));
                            int off = row + px * 4;
                            float wgt = kernel[k + radius];
                            b += sbytes[off] * wgt;
                            g += sbytes[off + 1] * wgt;
                            r += sbytes[off + 2] * wgt;
                            a += sbytes[off + 3] * wgt;
                        }
                        int outOff = row + x * 4;
                        dbytes[outOff] = (byte)b;
                        dbytes[outOff + 1] = (byte)g;
                        dbytes[outOff + 2] = (byte)r;
                        dbytes[outOff + 3] = (byte)a;
                    }
                }
            }
            else
            {
                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        float r = 0f, g = 0f, b = 0f, a = 0f;
                        for (int k = -radius; k <= radius; k++)
                        {
                            int py = Math.Max(0, Math.Min(h - 1, y + k));
                            int off = py * stride + x * 4;
                            float wgt = kernel[k + radius];
                            b += sbytes[off] * wgt;
                            g += sbytes[off + 1] * wgt;
                            r += sbytes[off + 2] * wgt;
                            a += sbytes[off + 3] * wgt;
                        }
                        int outOff = y * stride + x * 4;
                        dbytes[outOff] = (byte)b;
                        dbytes[outOff + 1] = (byte)g;
                        dbytes[outOff + 2] = (byte)r;
                        dbytes[outOff + 3] = (byte)a;
                    }
                }
            }
            Marshal.Copy(dbytes, 0, dst.Scan0, dbytes.Length);
        }

        private static float[] BuildKernel(int radius, float sigma)
        {
            int size = radius * 2 + 1;
            var k = new float[size];
            float sum = 0f;
            for (int i = 0; i < size; i++)
            {
                float x = i - radius;
                k[i] = (float)Math.Exp(-(x * x) / (2f * sigma * sigma));
                sum += k[i];
            }
            for (int i = 0; i < size; i++) k[i] /= sum;
            return k;
        }

        /// <summary>Locks a bitmap for fast pixel access (returns an IDisposable wrapper).</summary>
        private static BitmapDataLock Lock(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var bd = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            return new BitmapDataLock(bmp, bd);
        }

        private sealed class BitmapDataLock : IDisposable
        {
            private readonly Bitmap _bmp;
            public readonly BitmapData Data;
            public BitmapDataLock(Bitmap bmp, BitmapData bd) { _bmp = bmp; Data = bd; }
            public void Dispose()
            {
                _bmp.UnlockBits(Data);
            }
        }

        /// <summary>The mini desktop screen occupies this fraction of the panel; the rest stays black.</summary>
        private const float TunnelScale = 0.75f;

        /// <summary>
        /// Draws the blurred desktop as a "distant screen in a tunnel": the whole desktop is scaled
        /// down to <see cref="TunnelScale"/> of the panel and shown in full (aspect preserved, nothing
        /// cropped), floating inside a pure black border. The mini screen roams within that border with
        /// the drift vector, so the picture keeps moving across the panel. The darken overlay dims only
        /// the mini screen: 0% = full desktop brightness, 100% = pure black everywhere.
        /// Shared by SaverForm and PreviewOverlay so both render identically.
        /// </summary>
        public static void DrawBackground(Graphics g, Bitmap bm, Rectangle screenBounds, Rectangle client,
                                          float driftX, float driftY, int darkenPercent)
        {
            if (bm == null || bm.Width <= 0) return;

            int destW = (int)(client.Width * TunnelScale);
            int destH = (int)(client.Height * TunnelScale);
            // Half the border is the roam range: drift -1..1 sweeps the mini screen edge to edge.
            float borderX = (client.Width - destW) / 2f;
            float borderY = (client.Height - destH) / 2f;
            var dest = new Rectangle((int)(borderX + driftX * borderX),
                                     (int)(borderY + driftY * borderY), destW, destH);

            // The portion of the captured desktop this screen shows — same aspect as dest, no distortion.
            Rectangle virtualBounds = SystemInformation.VirtualScreen;
            Rectangle source = Rectangle.Intersect(screenBounds, virtualBounds);
            if (source.IsEmpty) return;
            var srcRel = new Rectangle(source.X - virtualBounds.X, source.Y - virtualBounds.Y,
                                       source.Width, source.Height);

            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(bm, dest, srcRel, GraphicsUnit.Pixel);

            int darken = Math.Max(0, Math.Min(100, darkenPercent));
            if (darken > 0)
            {
                using (var brush = new SolidBrush(Color.FromArgb(darken * 255 / 100, Color.Black)))
                    g.FillRectangle(brush, dest);
            }
        }
    }
}
