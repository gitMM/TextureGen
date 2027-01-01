using Unity.Mathematics;
using static Unity.Mathematics.math;

namespace TextureGen
{
    public static unsafe partial class TexKernels
    {
        /// <summary>
        /// The period lattice of a noise. With an integer matrix M, the noise coordinates are q = M * uv * period.
        /// A step of one texture in u or v moves q by one lattice vector, so a hash of the reduced
        /// cell coordinates makes the noise tile. The pattern does not repeat in the texture.
        /// </summary>
        struct Lattice
        {
            public int ax, ay, bx, by;
            public double invDet;
            public bool identity;

            public Lattice(int4 m, int periodX, int periodY)
            {
                ax = m.x * periodX; ay = m.z * periodY;
                bx = m.y * periodX; by = m.w * periodY;
                invDet = 1.0 / ((double)ax * by - (double)bx * ay);
                identity = bx == 0 && ay == 0 && ax > 0 && by > 0;
            }

            public Lattice Doubled()
            {
                Lattice l = this;
                l.ax *= 2; l.ay *= 2; l.bx *= 2; l.by *= 2; l.invDet *= 0.25;
                return l;
            }

            public uint Hash(int x, int y, uint seed)
            {
                if (identity)
                {
                    x = TexHash.Mod(x, ax);
                    y = TexHash.Mod(y, by);
                }
                else
                {
                    // Lattice coordinates of the cell. The numerators are integers, so the 0.5 keeps
                    // the floor away from an exact integer result and the rounding is safe.
                    double s = floor(((double)x * by - (double)bx * y + 0.5) * invDet);
                    double t = floor(((double)ax * y - (double)x * ay + 0.5) * invDet);
                    if (invDet < 0) { s = floor(((double)x * by - (double)bx * y - 0.5) * invDet); t = floor(((double)ax * y - (double)x * ay - 0.5) * invDet); }
                    x -= (int)(s * ax + t * bx);
                    y -= (int)(s * ay + t * by);
                }
                return TexHash.Hash(x, y, seed);
            }
        }

        /// <summary>Periodic gradient noise. The result is in approximately [-1, 1].</summary>
        static float GradientNoise(float x, float y, in Lattice lattice, uint seed)
        {
            float flx = floor(x), fly = floor(y);
            float tx = x - flx, ty = y - fly;
            int x0 = (int)flx, y0 = (int)fly;
            float u = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
            float v = ty * ty * ty * (ty * (ty * 6f - 15f) + 10f);
            float a = Corner(lattice.Hash(x0, y0, seed), tx, ty);
            float b = Corner(lattice.Hash(x0 + 1, y0, seed), tx - 1f, ty);
            float c = Corner(lattice.Hash(x0, y0 + 1, seed), tx, ty - 1f);
            float d = Corner(lattice.Hash(x0 + 1, y0 + 1, seed), tx - 1f, ty - 1f);
            return lerp(lerp(a, b, u), lerp(c, d, u), v) * 1.6f;
        }

        static float Corner(uint h, float dx, float dy)
        {
            float gx = (h & 0xffff) * (2f / 65535f) - 1f;
            float gy = (h >> 16) * (2f / 65535f) - 1f;
            return gx * dx + gy * dy;
        }

        // i0 = (seed, periodX, periodY, octaves), i1 = integer matrix (m00, m01, m10, m11),
        // f0 = (gain, mode). The integer matrix lets the noise run at an angle and continue to tile.
        static void Noise(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            uint seed = (uint)n.i0.x;
            int px = n.i0.y, py = n.i0.z, octaves = n.i0.w;
            float gain = n.f0.x;
            int mode = (int)n.f0.y;
            float m00 = n.i1.x, m01 = n.i1.y, m10 = n.i1.z, m11 = n.i1.w;
            float norm = 0f, amp = 1f;
            for (int o = 0; o < octaves; o++) { norm += amp; amp *= gain; }
            float invNorm = 1f / norm;
            var baseLattice = new Lattice(n.i1, px, py);
            if (baseLattice.identity)
            {
                NoiseStraight(ref n, y0, y1, invNorm);
                return;
            }
            for (int y = y0; y < y1; y++)
            {
                float v = (y + 0.5f) / h;
                float* dst = n.out0 + y * w;
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    float fx = (m00 * u + m01 * v) * px;
                    float fy = (m10 * u + m11 * v) * py;
                    Lattice lattice = baseLattice;
                    float sum = 0f;
                    amp = 1f;
                    for (int o = 0; o < octaves; o++)
                    {
                        float g = GradientNoise(fx, fy, lattice, seed + (uint)o * 131u);
                        if (mode == 1) { g = 1f - abs(g); g *= g; }
                        else if (mode == 2) g = abs(g);
                        sum += amp * g;
                        amp *= gain;
                        fx *= 2f; fy *= 2f; lattice = lattice.Doubled();
                    }
                    dst[x] = mode == 0 ? 0.5f + 0.5f * sum * invNorm : sum * invNorm;
                }
            }
        }

        const int MaxOctaves = 12;

        // One octave for four scanlines, one scanline per SIMD lane. All four lanes cross
        // a cell boundary at the same x. Only then do we need to hash the corners again.
        struct NoiseRows
        {
            readonly float4 ty, fadeY;
            readonly uint4 top, bottom;
            int cell;
            GradientColumn left, right;

            public NoiseRows(float4 fy, int period, uint seed)
            {
                float4 fly = floor(fy);
                ty = fy - fly;
                fadeY = ty * ty * ty * (ty * (ty * 6f - 15f) + 10f);
                int4 iy = (int4)fly;
                int4 iy1 = select(iy + 1, 0, iy + 1 == period);
                top = HashRows((uint4)iy * 0x85EBCA77U ^ seed);
                bottom = HashRows((uint4)iy1 * 0x85EBCA77U ^ seed);
                cell = -1;
                left = right = default;
            }

            public float4 Sample(float fx, int period)
            {
                float flx = floor(fx);
                float tx = fx - flx;
                int ix = (int)flx;
                if (cell != ix)
                {
                    int ix1 = ix + 1 == period ? 0 : ix + 1;
                    left = new GradientColumn((uint)ix, top, bottom, ty);
                    right = new GradientColumn((uint)ix1, top, bottom, ty);
                    cell = ix;
                }
                float fadeX = tx * tx * tx * (tx * (tx * 6f - 15f) + 10f);
                float4 a = left.topX * tx + left.topY;
                float4 b = right.topX * (tx - 1f) + right.topY;
                float4 c = left.bottomX * tx + left.bottomY;
                float4 d = right.bottomX * (tx - 1f) + right.bottomY;
                return lerp(lerp(a, b, fadeX), lerp(c, d, fadeX), fadeY) * 1.6f;
            }
        }

        // The vertical part of each dot product is constant across the cell.
        struct GradientColumn
        {
            public float4 topX, topY, bottomX, bottomY;

            public GradientColumn(uint x, uint4 top, uint4 bottom, float4 ty)
            {
                uint hx = x * 0x9E3779B1U;
                uint4 a = HashRows(top ^ hx);
                uint4 b = HashRows(bottom ^ hx);
                topX = (float4)(a & 0xffffu) * (2f / 65535f) - 1f;
                topY = ((float4)(a >> 16) * (2f / 65535f) - 1f) * ty;
                bottomX = (float4)(b & 0xffffu) * (2f / 65535f) - 1f;
                bottomY = ((float4)(b >> 16) * (2f / 65535f) - 1f) * (ty - 1f);
            }
        }

        static uint4 HashRows(uint4 v) =>
            new uint4(TexHash.Hash(v.x), TexHash.Hash(v.y), TexHash.Hash(v.z), TexHash.Hash(v.w));

        static void NoiseStraight(ref NodeData n, int y0, int y1, float invNorm)
        {
            int w = n.width, h = n.height;
            uint seed = (uint)n.i0.x;
            int px = n.i0.y, py = n.i0.z, octaves = min(n.i0.w, MaxOctaves);
            float gain = n.f0.x;
            int mode = (int)n.f0.y;
            NoiseRows* rows = stackalloc NoiseRows[MaxOctaves];
            for (int y = y0; y < y1; y += 4)
            {
                float4 fy = (new float4(y, y + 1, y + 2, y + 3) + 0.5f) / h * py;
                int ppy = py;
                for (int o = 0; o < octaves; o++)
                {
                    rows[o] = new NoiseRows(fy, ppy, seed + (uint)o * 131u);
                    fy *= 2f; ppy *= 2;
                }

                float* dst = n.out0 + y * w;
                for (int x = 0; x < w; x++)
                {
                    float fx = ((x + 0.5f) / w) * px;
                    int ppx = px;
                    float4 sum = 0f;
                    float amp = 1f;
                    for (int o = 0; o < octaves; o++)
                    {
                        float4 g = rows[o].Sample(fx, ppx);
                        if (mode == 1) { g = 1f - abs(g); g *= g; }
                        else if (mode == 2) g = abs(g);
                        sum += amp * g;
                        amp *= gain;
                        fx *= 2f; ppx *= 2;
                    }
                    float4 value = mode == 0 ? 0.5f + 0.5f * sum * invNorm : sum * invNorm;
                    // A job band may end with fewer than four rows. Never write into the next band.
                    dst[x] = value.x;
                    if (y + 1 < y1) dst[w + x] = value.y;
                    if (y + 2 < y1) dst[2 * w + x] = value.z;
                    if (y + 3 < y1) dst[3 * w + x] = value.w;
                }
            }
        }

        static float2 CellPoint(int cx, int cy, in Lattice lattice, uint seed, float jitter, out uint hash)
        {
            hash = lattice.Hash(cx, cy, seed);
            float ox = (hash & 0xffff) * (1f / 65536f);
            float oy = (hash >> 16) * (1f / 65536f);
            return float2(0.5f + (ox - 0.5f) * jitter, 0.5f + (oy - 0.5f) * jitter);
        }

        // i0 = (seed, cellsX, cellsY, search radius in cells), i1 = integer matrix, f0 = (jitter, stretch flag, plane flag).
        // in0/in1 = optional offset in UV units.
        // out0 = distance to the cell border, out1 = random cell value, out2 = distance to the cell point, or a tilted plane for each cell (plane flag).
        // Distances are in UV units.
        static void Voronoi(ref NodeData n, int y0, int y1)
        {
            int w = n.width, h = n.height;
            uint seed = (uint)n.i0.x;
            int cellsX = n.i0.y, cellsY = n.i0.z;
            float jitter = n.f0.x;
            int search = max(n.i0.w, 1);
            float m00 = n.i1.x, m01 = n.i1.y, m10 = n.i1.z, m11 = n.i1.w;
            var lattice = new Lattice(n.i1, cellsX, cellsY);
            // Converts a difference in cell units to UV units: inverse matrix times 1 / cells.
            float invDet = 1f / (m00 * m11 - m01 * m10);
            float2 toU = float2(m11 / cellsX, -m01 / cellsY) * invDet;
            float2 toV = float2(-m10 / cellsX, m00 / cellsY) * invDet;
            if (n.f0.y != 0f)
            {
                // Stretched distance: the cells are regular in cell space, so they are long in the texture
                // if a cell is long. The scale makes distances across the short axis correct in UV units.
                float lenX = length(float2(toU.x, toV.x)), lenY = length(float2(toU.y, toV.y));
                float shortSide = min(lenX, lenY);
                toU = float2(shortSide, 0f);
                toV = float2(0f, shortSide);
            }
            // The cell points around the current cell. They are calculated again only when the pixel
            // moves to a different cell, so most pixels need no hash.
            int reach = n.out0 != null ? 2 * search + 1 : search;
            int side = 2 * reach + 1;
            float2* points = stackalloc float2[side * side];
            uint* hashes = stackalloc uint[side * side];
            for (int y = y0; y < y1; y++)
            {
                int cacheX = int.MinValue, cacheY = int.MinValue;
                for (int x = 0; x < w; x++)
                {
                    int idx = y * w + x;
                    float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                    if (n.in0 != null) u += n.in0[idx];
                    if (n.in1 != null) v += n.in1[idx];
                    float pcx = (m00 * u + m01 * v) * cellsX;
                    float pcy = (m10 * u + m11 * v) * cellsY;
                    float flx = floor(pcx), fly = floor(pcy);
                    int icx = (int)flx, icy = (int)fly;
                    float2 f = float2(pcx - flx, pcy - fly);
                    if (icx != cacheX || icy != cacheY)
                    {
                        cacheX = icx; cacheY = icy;
                        for (int j = -reach; j <= reach; j++)
                            for (int i = -reach; i <= reach; i++)
                            {
                                int slot = (j + reach) * side + i + reach;
                                points[slot] = CellPoint(icx + i, icy + j, lattice, seed, jitter, out hashes[slot]);
                            }
                    }

                    float best = 1e9f;
                    float2 mr = default;
                    int mgx = 0, mgy = 0;
                    uint bestHash = 0;
                    for (int j = -search; j <= search; j++)
                    {
                        for (int i = -search; i <= search; i++)
                        {
                            int slot = (j + reach) * side + i + reach;
                            float2 o = points[slot];
                            uint hash = hashes[slot];
                            float2 c = float2(i, j) + o - f;
                            float2 r = float2(dot(c, toU), dot(c, toV));
                            float d = dot(r, r);
                            if (d < best) { best = d; mr = r; mgx = i; mgy = j; bestHash = hash; }
                        }
                    }

                    if (n.out0 != null)
                    {
                        float edge = 1e9f;
                        for (int j = -search - 1; j <= search + 1; j++)
                        {
                            for (int i = -search - 1; i <= search + 1; i++)
                            {
                                if (i == 0 && j == 0) continue;
                                int gx = mgx + i, gy = mgy + j;
                                float2 o = points[(gy + reach) * side + gx + reach];
                                float2 c = float2(gx, gy) + o - f;
                                float2 r = float2(dot(c, toU), dot(c, toV));
                                float2 diff = r - mr;
                                float len2 = dot(diff, diff);
                                if (len2 > 1e-12f) edge = min(edge, dot(0.5f * (mr + r), diff) * rsqrt(len2));
                            }
                        }
                        n.out0[idx] = edge;
                    }
                    if (n.out1 != null) n.out1[idx] = TexHash.Float01(TexHash.Hash(bestHash));
                    if (n.out2 != null)
                    {
                        if (n.f0.z != 0f)
                        {
                            // A tilted plane through the cell point, with a random slope direction for each cell.
                            uint gh = TexHash.Hash(bestHash ^ 0x68E31DA4U);
                            float gx = (gh & 0xffff) * (2f / 65535f) - 1f;
                            float gy = (gh >> 16) * (2f / 65535f) - 1f;
                            n.out2[idx] = -(gx * mr.x + gy * mr.y);
                        }
                        else
                        {
                            n.out2[idx] = sqrt(best);
                        }
                    }
                }
            }
        }
    }
}
