using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    /// <summary>
    /// All node kernels. Each kernel calculates the rows [y0, y1) of its outputs.
    /// The code obeys the Burst rules: no managed objects, only pointers and value types.
    /// Row 0 is the top row of the image. All fields wrap, so the textures tile.
    /// </summary>
    public static unsafe partial class TexKernels
    {
        /// <summary>A serial node must calculate all rows in one call.</summary>
        public static bool IsSerial(TexOp op)
        {
            return op == TexOp.KuwaharaBuild;
        }

        public static void Execute(ref NodeData n, int y0, int y1)
        {
            switch (n.op)
            {
                case TexOp.Constant: Constant(ref n, y0, y1); break;
                case TexOp.Ramp: Ramp(ref n, y0, y1); break;
                case TexOp.Noise: Noise(ref n, y0, y1); break;
                case TexOp.Voronoi: Voronoi(ref n, y0, y1); break;
                case TexOp.Stones: Stones(ref n, y0, y1); break;
                case TexOp.Light: Light(ref n, y0, y1); break;
                case TexOp.Blend: Blend(ref n, y0, y1); break;
                case TexOp.Remap: Remap(ref n, y0, y1); break;
                case TexOp.Warp: Warp(ref n, y0, y1); break;
                case TexOp.BlurH: BlurH(ref n, y0, y1); break;
                case TexOp.BlurV: BlurV(ref n, y0, y1); break;
                case TexOp.KuwaharaBuild: KuwaharaBuild(ref n); break;
                case TexOp.KuwaharaApply: KuwaharaApply(ref n, y0, y1); break;
                case TexOp.Paint: Paint(ref n, y0, y1); break;
                case TexOp.Clouds: Clouds(ref n, y0, y1); break;
                case TexOp.Dots: Dots(ref n, y0, y1); break;
                case TexOp.Pack: Pack(ref n, y0, y1); break;
            }
        }

        static void Constant(ref NodeData n, int y0, int y1)
        {
            float v = n.f0.x;
            float* dst = n.out0;
            int end = y1 * n.width;
            for (int i = y0 * n.width; i < end; i++) dst[i] = v;
        }

        // i0 = (cyclesX, cyclesY, triangle). Output = fraction of (u * cyclesX + v * cyclesY), from 0 to 1.
        // With triangle, the output goes from 0 up to 1 and down to 0 in each cycle. Whole cycles tile.
        // in0, in1 = optional warp of the position in UV units. The warp is exact: the jump of the ramp stays sharp.
        static void Ramp(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float* dst = n.out0;
            float stepX = (float)n.i0.x / w, stepY = (float)n.i0.y / h;
            bool triangle = n.i0.z != 0;
            float* warpX = n.in0;
            float* warpY = n.in1;
            float cyclesX = n.i0.x, cyclesY = n.i0.y;
            for (int y = y0; y < y1; y++)
            {
                float rowPart = (y + 0.5f) * stepY;
                float* o = dst + y * w;
                for (int x = 0; x < w; x++)
                {
                    float t = (x + 0.5f) * stepX + rowPart;
                    int i = y * w + x;
                    if (warpX != null) t += warpX[i] * cyclesX;
                    if (warpY != null) t += warpY[i] * cyclesY;
                    t -= math.floor(t);
                    o[x] = triangle ? 1f - math.abs(2f * t - 1f) : t;
                }
            }
        }

        // f0 = (dirX, dirY, strength). Output = dot(gradient in UV units, dir) * strength.
        static void Light(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float* src = n.in0;
            float* dst = n.out0;
            float sx = n.f0.x * n.f0.z * 0.5f * w;
            float sy = n.f0.y * n.f0.z * 0.5f * h;
            for (int y = y0; y < y1; y++)
            {
                float* row = src + y * w;
                float* up = src + (y == 0 ? h - 1 : y - 1) * w;
                float* down = src + (y == h - 1 ? 0 : y + 1) * w;
                float* o = dst + y * w;
                for (int x = 0; x < w; x++)
                {
                    int xl = x == 0 ? w - 1 : x - 1;
                    int xr = x == w - 1 ? 0 : x + 1;
                    o[x] = (row[xr] - row[xl]) * sx + (down[x] - up[x]) * sy;
                }
            }
        }

        // i0.x = mode, f0 = (amount, bias). in0 = a, in1 = b, in2 = optional mask.
        static void Blend(ref NodeData n, int y0, int y1)
        {
            int w = n.width;
            float* a = n.in0;
            float* b = n.in1;
            float* m = n.in2;
            float* dst = n.out0;
            float amount = n.f0.x, bias = n.f0.y;
            int mode = n.i0.x;
            int end = y1 * w;
            for (int i = y0 * w; i < end; i++)
            {
                float t = m != null ? amount * m[i] : amount;
                float av = a[i], bv = b[i];
                float r;
                switch (mode)
                {
                    case 0: r = av + (bv - av) * t; break;
                    case 1: r = av + (bv + bias) * t; break;
                    case 2: r = av * (1f + (bv - 1f) * t); break;
                    case 3: r = av + (min(av, bv) - av) * t; break;
                    default: r = av + (max(av, bv) - av) * t; break;
                }
                dst[i] = r;
            }
        }

        // f0 = (inLo, inHi, outLo, outHi), i0.x = smooth flag.
        static void Remap(ref NodeData n, int y0, int y1)
        {
            int w = n.width;
            float* src = n.in0;
            float* dst = n.out0;
            float inLo = n.f0.x;
            float scale = 1f / (n.f0.y - n.f0.x);
            float outLo = n.f0.z, outRange = n.f0.w - n.f0.z;
            bool smooth = n.i0.x != 0;
            int end = y1 * w;
            for (int i = y0 * w; i < end; i++)
            {
                float t = saturate((src[i] - inLo) * scale);
                if (smooth) t = t * t * (3f - 2f * t);
                dst[i] = outLo + outRange * t;
            }
        }

        static float SampleWrap(float* src, int w, int h, float u, float v)
        {
            float fx = u * w - 0.5f, fy = v * h - 0.5f;
            float flx = floor(fx), fly = floor(fy);
            float tx = fx - flx, ty = fy - fly;
            int x0 = TexHash.Mod((int)flx, w), y0 = TexHash.Mod((int)fly, h);
            int x1 = x0 + 1 == w ? 0 : x0 + 1;
            int y1 = y0 + 1 == h ? 0 : y0 + 1;
            float a = src[y0 * w + x0], b = src[y0 * w + x1];
            float c = src[y1 * w + x0], d = src[y1 * w + x1];
            return lerp(lerp(a, b, tx), lerp(c, d, tx), ty);
        }

        // in0 = source, in1/in2 = offset in UV units, f0.x = amount.
        static void Warp(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float amount = n.f0.x;
            for (int y = y0; y < y1; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float u = (x + 0.5f) / w + n.in1[i] * amount;
                    float v = (y + 0.5f) / h + n.in2[i] * amount;
                    n.out0[i] = SampleWrap(n.in0, w, h, u, v);
                }
            }
        }

        // Writes 8-bit pixels. out0 = byte destination. i0 = (channels 1 or 4, flipY).
        // in0 = red or grey, in1 = green, in2 = blue, in3 = alpha. Absent inputs use grey and alpha 1.
        static void Pack(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            int channels = n.i0.x;
            bool flip = n.i0.y != 0;
            byte* dst = (byte*)n.out0;
            float* r = n.in0;
            float* g = n.in1 != null ? n.in1 : r;
            float* b = n.in2 != null ? n.in2 : r;
            float* a = n.in3;
            for (int y = y0; y < y1; y++)
            {
                int srcRow = y * w;
                byte* o = dst + (flip ? h - 1 - y : y) * w * channels;
                if (channels == 1)
                {
                    for (int x = 0; x < w; x++) o[x] = ToByte(r[srcRow + x]);
                }
                else
                {
                    for (int x = 0; x < w; x++)
                    {
                        int i = srcRow + x;
                        o[x * 4] = ToByte(r[i]);
                        o[x * 4 + 1] = ToByte(g[i]);
                        o[x * 4 + 2] = ToByte(b[i]);
                        o[x * 4 + 3] = a != null ? ToByte(a[i]) : (byte)255;
                    }
                }
            }
        }

        static byte ToByte(float v)
        {
            return (byte)(saturate(v) * 255f + 0.5f);
        }

        /// <summary>Makes the next mip level with a 2x2 box filter.</summary>
        public static void MipDown(byte* src, byte* dst, int srcWidth, int srcHeight, int channels)
        {
            int dw = max(1, srcWidth >> 1), dh = max(1, srcHeight >> 1);
            for (int y = 0; y < dh; y++)
            {
                int ya = min(y * 2, srcHeight - 1), yb = min(y * 2 + 1, srcHeight - 1);
                for (int x = 0; x < dw; x++)
                {
                    int xa = min(x * 2, srcWidth - 1), xb = min(x * 2 + 1, srcWidth - 1);
                    for (int c = 0; c < channels; c++)
                    {
                        int sum = src[(ya * srcWidth + xa) * channels + c] + src[(ya * srcWidth + xb) * channels + c]
                                + src[(yb * srcWidth + xa) * channels + c] + src[(yb * srcWidth + xb) * channels + c];
                        dst[(y * dw + x) * channels + c] = (byte)((sum + 2) >> 2);
                    }
                }
            }
        }
    }
}
