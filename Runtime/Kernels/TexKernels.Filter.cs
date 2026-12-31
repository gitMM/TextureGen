using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    public static unsafe partial class TexKernels
    {
        // Box blur along the rows. i0.x = radius in pixels.
        static void BlurH(ref NodeData n, int y0, int y1)
        {
            int w = n.width;
            int r = min(n.i0.x, w / 2 - 1);
            float inv = 1f / (2 * r + 1);
            for (int y = y0; y < y1; y++)
            {
                float* src = n.in0 + y * w;
                float* dst = n.out0 + y * w;
                float sum = 0f;
                for (int d = -r; d <= r; d++) sum += src[TexHash.Mod(d, w)];
                for (int x = 0; x < w; x++)
                {
                    dst[x] = sum * inv;
                    int add = x + r + 1; if (add >= w) add -= w;
                    int sub = x - r; if (sub < 0) sub += w;
                    sum += src[add] - src[sub];
                }
            }
        }

        // Box blur along the columns. i0.x = radius in pixels.
        static void BlurV(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            int r = min(n.i0.x, h / 2 - 1);
            float inv = 1f / (2 * r + 1);
            float* sums = stackalloc float[w];
            for (int x = 0; x < w; x++) sums[x] = 0f;
            for (int d = -r; d <= r; d++)
            {
                float* row = n.in0 + TexHash.Mod(y0 + d, h) * w;
                for (int x = 0; x < w; x++) sums[x] += row[x];
            }
            for (int y = y0; y < y1; y++)
            {
                float* dst = n.out0 + y * w;
                float* add = n.in0 + TexHash.Mod(y + r + 1, h) * w;
                float* sub = n.in0 + TexHash.Mod(y - r, h) * w;
                for (int x = 0; x < w; x++)
                {
                    dst[x] = sums[x] * inv;
                    sums[x] += add[x] - sub[x];
                }
            }
        }

        /// <summary>Number of floats that the summed-area tables of the Kuwahara filter use.</summary>
        public static int KuwaharaScratchFloats(int width, int height, int radius)
        {
            return 4 * (width + 2 * radius + 1) * (height + 2 * radius + 1);
        }

        // Builds summed-area tables of the value and the squared value. The tables have a wrapped border.
        // i0.x = radius. out0 = scratch memory (two tables of doubles).
        static void KuwaharaBuild(ref NodeData n)
        {
            int w = n.width, h = n.height, r = n.i0.x;
            int pw = w + 2 * r, ph = h + 2 * r, stride = pw + 1;
            double* t1 = (double*)n.out0;
            double* t2 = t1 + stride * (ph + 1);
            for (int x = 0; x <= pw; x++) { t1[x] = 0; t2[x] = 0; }
            for (int y = 0; y < ph; y++)
            {
                float* src = n.in0 + TexHash.Mod(y - r, h) * w;
                double* a1 = t1 + y * stride, b1 = a1 + stride;
                double* a2 = t2 + y * stride, b2 = a2 + stride;
                b1[0] = 0; b2[0] = 0;
                double row1 = 0, row2 = 0;
                int sx = TexHash.Mod(-r, w);
                for (int x = 0; x < pw; x++)
                {
                    double v = src[sx];
                    if (++sx == w) sx = 0;
                    row1 += v;
                    row2 += v * v;
                    b1[x + 1] = a1[x + 1] + row1;
                    b2[x + 1] = a2[x + 1] + row2;
                }
            }
        }

        static double RectSum(double* t, int stride, int xa, int xb, int ya, int yb)
        {
            return t[(yb + 1) * stride + xb + 1] - t[(yb + 1) * stride + xa] - t[ya * stride + xb + 1] + t[ya * stride + xa];
        }

        // Kuwahara filter with four quadrants. Each quadrant mean gets a weight from its variance.
        // in0 = tables from KuwaharaBuild. i0.x = radius, f0.x = sharpness.
        static void KuwaharaApply(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height, r = n.i0.x;
            int pw = w + 2 * r, ph = h + 2 * r, stride = pw + 1;
            double* t1 = (double*)n.in0;
            double* t2 = t1 + stride * (ph + 1);
            float sharp = n.f0.x;
            double inv = 1.0 / ((r + 1) * (r + 1));
            for (int y = y0; y < y1; y++)
            {
                int cy = y + r;
                float* dst = n.out0 + y * w;
                for (int x = 0; x < w; x++)
                {
                    int cx = x + r;
                    float4 mean = default, variance = default;
                    for (int q = 0; q < 4; q++)
                    {
                        int xa = (q & 1) == 0 ? cx - r : cx;
                        int ya = (q & 2) == 0 ? cy - r : cy;
                        double m = RectSum(t1, stride, xa, xa + r, ya, ya + r) * inv;
                        double s = RectSum(t2, stride, xa, xa + r, ya, ya + r) * inv;
                        mean[q] = (float)m;
                        variance[q] = (float)max(s - m * m, 0.0);
                    }
                    float minVar = cmin(variance) + 1e-6f;
                    float4 weight = pow(minVar / (variance + 1e-6f), sharp);
                    dst[x] = dot(mean, weight) / csum(weight);
                }
            }
        }
    }
}
