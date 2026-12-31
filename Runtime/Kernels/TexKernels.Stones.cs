using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    public static unsafe partial class TexKernels
    {
        struct Stone
        {
            public float2 center;
            public float2 half;
            public float radius;
            public float id;
            // Four corner cuts: plane normal and plane offset.
            public float4 planeX;
            public float4 planeY;
            public float4 planeOffset;
        }

        const int MaxStones = 2048;
        const int MaxRowStones = 128;

        // Coursed rubble masonry: rows of stones with different heights and widths.
        // i0 = (seed, rows, markCount)
        // f0 = (rowVariation, aspect, aspectVariation, splitChance)
        // f1 = (gap, insetJitter, cornerRadius, cornerCut)
        // f2 = (range, maxWarp)
        // in0/in1 = optional offset in UV units. It makes the outlines irregular.
        // out0 = signed distance to the nearest stone in UV units (negative in a stone, at most range).
        // out1 = random value of the nearest stone, from 0 to 1. Marked stone k has this value plus 1 + k.
        static void Stones(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            float range = n.f2.x, maxWarp = n.f2.y;
            for (int i = y0 * w; i < y1 * w; i++) n.out0[i] = range;
            if (n.out1 != null)
                for (int i = y0 * w; i < y1 * w; i++) n.out1[i] = 0f;

            Stone* stones = stackalloc Stone[MaxStones];
            int count = BuildStones(ref n, stones);

            for (int s = 0; s < count; s++)
            {
                Stone st = stones[s];
                float margin = range + maxWarp;
                int xa = (int)floor((st.center.x - st.half.x - margin) * w);
                int xb = (int)ceil((st.center.x + st.half.x + margin) * w);
                int ya = (int)floor((st.center.y - st.half.y - margin) * h);
                int yb = (int)ceil((st.center.y + st.half.y + margin) * h);
                float smooth = max(st.radius * 0.5f, 1e-5f);
                for (int k = -1; k <= 1; k++)
                {
                    int lo = max(ya + k * h, y0), hi = min(yb + k * h, y1 - 1);
                    for (int y = lo; y <= hi; y++)
                    {
                        float v = (y - k * h + 0.5f) / h;
                        for (int xx = xa; xx <= xb; xx++)
                        {
                            int x = TexHash.Mod(xx, w);
                            int idx = y * w + x;
                            float2 p = float2((xx + 0.5f) / w, v);
                            if (n.in0 != null) p.x += n.in0[idx];
                            if (n.in1 != null) p.y += n.in1[idx];
                            p -= st.center;
                            float2 q = abs(p) - st.half + st.radius;
                            float d = length(max(q, 0f)) + min(max(q.x, q.y), 0f) - st.radius;
                            for (int c = 0; c < 4; c++)
                            {
                                float pd = p.x * st.planeX[c] + p.y * st.planeY[c] - st.planeOffset[c];
                                float t = max(smooth - abs(d - pd), 0f) / smooth;
                                d = max(d, pd) + t * t * smooth * 0.25f;
                            }
                            if (d < n.out0[idx])
                            {
                                n.out0[idx] = d;
                                if (n.out1 != null) n.out1[idx] = st.id;
                            }
                        }
                    }
                }
            }
        }

        static int BuildStones(ref NodeData n, Stone* stones)
        {
            var rng = new TexRng((uint)n.i0.x);
            int rows = clamp(n.i0.y, 1, 64);
            float rowVar = n.f0.x, aspect = n.f0.y, aspectVar = n.f0.z, splitChance = n.f0.w;

            float* rowHeight = stackalloc float[64];
            float* widths = stackalloc float[MaxRowStones];
            float total = 0f;
            for (int i = 0; i < rows; i++)
            {
                rowHeight[i] = 1f + rowVar * rng.Signed();
                total += rowHeight[i];
            }

            int count = 0;
            float y = 0f;
            for (int row = 0; row < rows; row++)
            {
                float hgt = rowHeight[row] / total;
                int m = 0;
                float sum = 0f;
                while (sum < 1f && m < MaxRowStones)
                {
                    float wv = hgt * aspect * (1f + aspectVar * rng.Signed());
                    widths[m++] = wv;
                    sum += wv;
                }
                float x = rng.Next();
                for (int k = 0; k < m; k++)
                {
                    float wv = widths[k] / sum;
                    // Only a row that is higher than the mean row divides, so no stone becomes too thin.
                    if (rng.Next() < splitChance && hgt * rows > 1f)
                    {
                        // Two stones, one on top of the other. A wide part can divide again.
                        float t = rng.Range(0.35f, 0.65f);
                        for (int part = 0; part < 2; part++)
                        {
                            float py = part == 0 ? y : y + hgt * t;
                            float ph = part == 0 ? hgt * t : hgt * (1f - t);
                            if (wv > ph * aspect * 1.7f && rng.Next() < 0.7f)
                            {
                                float s = rng.Range(0.35f, 0.65f);
                                AddStone(ref n, stones, ref count, ref rng, x, py, wv * s, ph);
                                AddStone(ref n, stones, ref count, ref rng, x + wv * s, py, wv * (1f - s), ph);
                            }
                            else
                            {
                                AddStone(ref n, stones, ref count, ref rng, x, py, wv, ph);
                            }
                        }
                    }
                    else
                    {
                        AddStone(ref n, stones, ref count, ref rng, x, y, wv, hgt);
                    }
                    x += wv;
                }
                y += hgt;
            }
            MarkStones(ref n, stones, count);
            return count;
        }

        const int MaxMarks = 256;

        // Marks an exact number of stones and spreads them: each mark is the best of some random
        // candidates, the one that is farthest from the marks before it. The distance wraps at the borders.
        static void MarkStones(ref NodeData n, Stone* stones, int count)
        {
            int marks = min(n.i0.z, min(count, MaxMarks));
            if (marks <= 0) return;

            var pick = new TexRng(TexHash.Hash((uint)n.i0.x ^ 0x51ED270BU));
            int* chosen = stackalloc int[MaxMarks];
            for (int k = 0; k < marks; k++)
            {
                int best = -1;
                float bestDistance = -1f;
                for (int attempt = 0; attempt < 24; attempt++)
                {
                    int candidate = min((int)(pick.Next() * count), count - 1);
                    if (stones[candidate].id >= 1f) continue;
                    float nearest = 1e9f;
                    for (int j = 0; j < k; j++)
                    {
                        float2 d = abs(stones[candidate].center - stones[chosen[j]].center);
                        d = min(d, 1f - d);
                        nearest = min(nearest, length(d));
                    }
                    if (nearest > bestDistance)
                    {
                        bestDistance = nearest;
                        best = candidate;
                    }
                }
                if (best < 0) break;
                chosen[k] = best;
                // Mark k has the value 1 + k plus its random value, so a recipe can tell the marks apart.
                stones[best].id += 1f + k;
            }
        }

        static void AddStone(ref NodeData n, Stone* stones, ref int count, ref TexRng rng, float x, float y, float w, float h)
        {
            float gap = n.f1.x, insetJitter = n.f1.y, radius = n.f1.z, cut = n.f1.w;
            float left = gap * 0.5f + insetJitter * rng.Next();
            float right = gap * 0.5f + insetJitter * rng.Next();
            float top = gap * 0.5f + insetJitter * rng.Next();
            float bottom = gap * 0.5f + insetJitter * rng.Next();
            Stone s = default;
            s.half = float2(max((w - left - right) * 0.5f, gap * 0.25f), max((h - top - bottom) * 0.5f, gap * 0.25f));
            s.center = float2(frac(x + left + s.half.x), y + top + s.half.y);
            float minHalf = min(s.half.x, s.half.y);
            s.radius = min(radius * rng.Range(0.6f, 1.4f), minHalf);
            s.id = rng.Next();
            for (int c = 0; c < 4; c++)
            {
                float sx = (c & 1) == 0 ? -1f : 1f;
                float sy = (c & 2) == 0 ? -1f : 1f;
                float use = rng.Next();
                float amount = rng.Next();
                float2 normal = normalize(float2(sx * rng.Range(0.4f, 1.4f), sy * rng.Range(0.4f, 1.4f)));
                if (use < 0.75f && cut > 0f)
                {
                    float2 corner = float2(sx * s.half.x, sy * s.half.y);
                    s.planeX[c] = normal.x;
                    s.planeY[c] = normal.y;
                    s.planeOffset[c] = dot(corner, normal) - cut * amount * minHalf * 2f;
                }
                else
                {
                    s.planeOffset[c] = 1e9f;
                }
            }
            if (count < MaxStones) stones[count++] = s;
        }
    }
}
