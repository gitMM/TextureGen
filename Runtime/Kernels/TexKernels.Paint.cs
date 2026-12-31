using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    public static unsafe partial class TexKernels
    {
        // Draws up to four round dots at given positions. Where dots overlap, the largest value stays.
        // in0 = canvas. f0 to f3 = (x, y, diameter, value) of each dot in UV units. A diameter of 0 = no dot.
        // i0.x = the bits of the edge softness in pixels.
        static void Dots(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float* dst = n.out0;
            for (int i = y0 * w; i < y1 * w; i++) dst[i] = n.in0[i];
            float soft = max(asfloat(n.i0.x), 0.5f);
            float4x4 dots = float4x4(n.f0, n.f1, n.f2, n.f3);
            for (int k = 0; k < 4; k++)
            {
                float4 dot = dots[k];
                if (dot.z <= 0f) continue;
                float cx = dot.x * w, cy = dot.y * h, radius = dot.z * w * 0.5f;
                int reach = (int)ceil(radius + soft);
                for (int dy = -reach; dy <= reach; dy++)
                {
                    int py = (int)floor(cy) + dy, y = TexHash.Mod(py, h);
                    if (y < y0 || y >= y1) continue;
                    for (int dx = -reach; dx <= reach; dx++)
                    {
                        int px = (int)floor(cx) + dx;
                        float d = length(float2(px + 0.5f - cx, py + 0.5f - cy)) - radius;
                        float v = dot.w * saturate(0.5f - d / soft);
                        int i = y * w + TexHash.Mod(px, w);
                        dst[i] = max(dst[i], v);
                    }
                }
            }
        }

        // Paints brush strokes on a copy of the canvas. Each stroke is a rectangle or an ellipse
        // with one flat value. The value comes from the source field at the stroke center.
        // in0 = canvas, in1 = optional value source (default: canvas), in2 = optional mask.
        // i0 = (seed, count, shape: 0 rectangle / 1 ellipse)
        // f0 = (lengthMin, lengthMax, widthMin, widthMax) in UV units
        // f1 = (angle, angleSpread, alphaMin, alphaMax), angles in radians
        // f2 = (sampleWeight, constantValue, valueJitter, maskThreshold)
        // f3 = (edgeSoftness in pixels, bristle, valueBias, maskHigh)
        // A stroke is drawn only if maskThreshold <= mask at the center <= maskHigh.
        // The stroke order is the same for each row band, so the result does not depend on the bands.
        static void Paint(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float* canvas = n.in0;
            float* source = n.in1 != null ? n.in1 : n.in0;
            float* mask = n.in2;
            float* dst = n.out0;
            for (int i = y0 * w; i < y1 * w; i++) dst[i] = canvas[i];

            var rng = new TexRng((uint)n.i0.x);
            int count = n.i0.y;
            bool ellipse = n.i0.z == 1;
            float soft = max(n.f3.x, 0.5f);
            float invSoft = 1f / soft;
            float bristle = n.f3.y;
            for (int s = 0; s < count; s++)
            {
                float cx = rng.Next() * w, cy = rng.Next() * h;
                float halfLen = rng.Range(n.f0.x, n.f0.y) * w * 0.5f;
                float halfWid = rng.Range(n.f0.z, n.f0.w) * w * 0.5f;
                float angle = n.f1.x + n.f1.y * rng.Signed();
                float alpha = rng.Range(n.f1.z, n.f1.w);
                float jitter = n.f2.z * rng.Signed();
                uint strokeSeed = rng.NextUInt();

                float radius = (ellipse ? max(halfLen, halfWid) : sqrt(halfLen * halfLen + halfWid * halfWid)) + soft;
                int ya = (int)floor(cy - radius), yb = (int)ceil(cy + radius);
                // Fast exit: no row of the stroke is in this band.
                bool touches = false;
                for (int k = -1; k <= 1; k++)
                    if (max(ya + k * h, y0) <= min(yb + k * h, y1 - 1)) touches = true;
                if (!touches) continue;

                int ci = TexHash.Mod((int)cy, h) * w + TexHash.Mod((int)cx, w);
                if (mask != null && (mask[ci] < n.f2.w || mask[ci] > n.f3.w)) continue;
                float value = lerp(n.f2.y, source[ci], n.f2.x) + jitter + n.f3.z;

                sincos(angle, out float sn, out float cs);
                int xa = (int)floor(cx - radius), xb = (int)ceil(cx + radius);
                for (int k = -1; k <= 1; k++)
                {
                    int lo = max(ya + k * h, y0), hi = min(yb + k * h, y1 - 1);
                    for (int y = lo; y <= hi; y++)
                    {
                        float dy = (y - k * h + 0.5f) - cy;
                        float* row = dst + y * w;
                        for (int xx = xa; xx <= xb; xx++)
                        {
                            float dx = (xx + 0.5f) - cx;
                            float lx = dx * cs + dy * sn;
                            float ly = -dx * sn + dy * cs;
                            float d;
                            if (ellipse)
                            {
                                float e = sqrt(lx * lx / (halfLen * halfLen) + ly * ly / (halfWid * halfWid));
                                d = (e - 1f) * min(halfLen, halfWid);
                            }
                            else
                            {
                                d = max(abs(lx) - halfLen, abs(ly) - halfWid);
                            }
                            float coverage = saturate(0.5f - d * invSoft);
                            if (coverage <= 0f) continue;
                            float a = alpha * coverage;
                            if (bristle > 0f)
                            {
                                // Streaks along the stroke, like the hairs of a brush.
                                float t = ly * 0.5f;
                                float fl = floor(t);
                                float b0 = TexHash.Float01(TexHash.Hash((uint)(int)fl * 0x9E3779B1U ^ strokeSeed));
                                float b1 = TexHash.Float01(TexHash.Hash((uint)((int)fl + 1) * 0x9E3779B1U ^ strokeSeed));
                                a *= 1f - bristle * lerp(b0, b1, t - fl);
                            }
                            int x = xx < 0 ? xx + w : (xx >= w ? xx - w : xx);
                            if (x < 0 || x >= w) x = TexHash.Mod(xx, w);
                            row[x] += (value - row[x]) * a;
                        }
                    }
                }
            }
        }
    }
}
