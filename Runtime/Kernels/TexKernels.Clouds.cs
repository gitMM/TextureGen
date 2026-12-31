using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    public static unsafe partial class TexKernels
    {
        const int CloudLobes = 6;

        // Paints heaps of round puffs. Each cloud has a level base and a top outline of some domes.
        // out0 = coverage from 0 to 1, out1 = light on the cloud: 0 at the shaded base, 1 at the lit tops.
        // i0 = (seed, large count, small count, puffs for each large cloud)
        // f0 = (large widthMin, large widthMax, small widthMin, small widthMax) in UV units
        // f1 = (height / width, edge softness in pixels, slope)
        // The cloud order is the same for each row band, so the result does not depend on the bands.
        static void Clouds(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            for (int i = y0 * w; i < y1 * w; i++) { n.out0[i] = 0f; n.out1[i] = 0f; }

            var rng = new TexRng((uint)n.i0.x);
            int large = n.i0.y, count = n.i0.y + n.i0.z;
            float soft = max(n.f1.y, 0.5f);
            float* placed = stackalloc float[count * 3];
            float* lobes = stackalloc float[CloudLobes * 3];
            for (int c = 0; c < count; c++)
            {
                bool big = c < large;
                float width = big ? rng.Range(n.f0.x, n.f0.y) : rng.Range(n.f0.z, n.f0.w);

                // The best of some random positions: the position with the widest gap to the other clouds.
                float bestX = 0f, bestY = 0f, bestGap = -1e9f;
                for (int t = 0; t < 40; t++)
                {
                    float px = rng.Next(), py = rng.Next(), gap = 1e9f;
                    for (int o = 0; o < c; o++)
                    {
                        float dx = abs(px - placed[o * 3]), dy = abs(py - placed[o * 3 + 1]);
                        dx = min(dx, 1f - dx);
                        dy = min(dy, 1f - dy) * 1.7f; // Clouds are wider than high.
                        gap = min(gap, sqrt(dx * dx + dy * dy) - 0.5f * (width + placed[o * 3 + 2]));
                    }
                    if (gap > bestGap) { bestGap = gap; bestX = px; bestY = py; }
                }
                placed[c * 3] = bestX; placed[c * 3 + 1] = bestY; placed[c * 3 + 2] = width;

                float half = width * 0.5f * w;
                float height = width * n.f1.x * rng.Range(0.8f, 1.2f) * w;
                float slope = rng.Signed() * n.f1.z;
                float cx = bestX * w, baseY = bestY * h + height * 0.5f;

                // Some small clouds are thin and less bright.
                float strength = big ? 1f : rng.Range(0.6f, 1f);
                // The middle of the base hangs lower than its ends.
                float sag = rng.Range(0.05f, 0.25f);

                // Domes: one high dome near the middle and lower domes at the sides.
                for (int l = 0; l < CloudLobes; l++)
                {
                    float x = l == 0 ? rng.Range(-0.3f, 0.3f) : rng.Range(-0.8f, 0.8f);
                    lobes[l * 3] = x;
                    lobes[l * 3 + 1] = l == 0 ? 1f : rng.Range(0.45f, 0.95f) * (1f - 0.55f * x * x);
                    lobes[l * 3 + 2] = l == 0 ? rng.Range(0.3f, 0.5f) : rng.Range(0.18f, 0.42f);
                }

                int puffs = big ? n.i0.w : max(6, n.i0.w / 4);
                // Three passes: a thin veil, the shaded body, then the lit puffs from the base up to the tops.
                for (int pass = 0; pass < 3; pass++)
                {
                    int passPuffs = pass == 0 ? puffs / 2 : puffs;
                    for (int p = 0; p < passPuffs; p++)
                    {
                        float x = clamp(rng.Signed() * 0.62f + rng.Signed() * 0.38f, -0.95f, 0.95f);
                        float top = 0.2f * (1f - x * x);
                        for (int l = 0; l < CloudLobes; l++)
                        {
                            float d = (x - lobes[l * 3]) / lobes[l * 3 + 2];
                            top = max(top, lobes[l * 3 + 1] * (1f - d * d));
                        }
                        float level = rng.Next();
                        float size = rng.Range(0.09f, 0.21f) * (0.45f + 0.55f * top);
                        float alpha, light;
                        if (pass == 0) { size *= 1.35f; alpha = rng.Range(0.2f, 0.4f); light = 0.15f; }
                        else if (pass == 1) { level *= 0.75f; alpha = rng.Range(0.6f, 0.95f); light = 0.1f + 0.5f * level * top + 0.12f * rng.Next(); }
                        else
                        {
                            // The puffs go up with their number, so each dome covers the puffs behind it.
                            if (top < 0.3f) continue;
                            level = lerp(0.4f, 1f, (p + rng.Next()) / passPuffs);
                            alpha = rng.Range(0.75f, 1f);
                            light = 0.12f + 0.86f * level * sqrt(top);
                        }
                        light = (light + 0.1f * rng.Signed()) * strength;
                        alpha *= strength;

                        float ry = size * half * (big ? 1f : 1.75f), rx = ry * rng.Range(1.05f, 1.45f);
                        float px = cx + x * (half - rx * 0.6f);
                        float py = baseY + slope * x * half - max(ry * 0.6f, level * top * height - ry * 0.5f)
                            + (pass == 2 ? 0f : sag * height * (1f - 1.6f * abs(x - lobes[0])) + 0.1f * height * rng.Signed());
                        Puff(ref n, y0, y1, px, py, rx, ry, alpha, light, soft);
                    }
                }
            }
        }

        static void Puff(ref NodeData n, int y0, int y1, float cx, float cy, float rx, float ry, float alpha, float light, float soft)
        {
            int w = n.width, h = n.height;
            int xa = (int)floor(cx - rx - soft), xb = (int)ceil(cx + rx + soft);
            int ya = (int)floor(cy - ry - soft), yb = (int)ceil(cy + ry + soft);
            float invSoft = 1f / soft, small = min(rx, ry);
            for (int k = -1; k <= 1; k++)
            {
                int lo = max(ya + k * h, y0), hi = min(yb + k * h, y1 - 1);
                for (int y = lo; y <= hi; y++)
                {
                    float dy = (y - k * h + 0.5f - cy) / ry;
                    // The lower edge of a puff is much softer than the upper edge, so it melts into the body.
                    float fade = 1f - 0.75f * saturate(dy);
                    for (int xx = xa; xx <= xb; xx++)
                    {
                        float dx = (xx + 0.5f - cx) / rx;
                        float coverage = saturate(0.5f - (sqrt(dx * dx + dy * dy) - 1f) * small * invSoft);
                        if (coverage <= 0f) continue;
                        int i = y * w + TexHash.Mod(xx, w);
                        float a = alpha * coverage;
                        float under = n.out0[i];
                        n.out0[i] = under + (1f - under) * a;
                        // Where no cloud is below, the puff gives the full light value.
                        float mix = lerp(1f, a * fade, under);
                        n.out1[i] += (saturate(light - 0.13f * dy) - n.out1[i]) * mix;
                    }
                }
            }
        }
    }
}
