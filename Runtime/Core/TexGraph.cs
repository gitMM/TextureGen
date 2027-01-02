using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace TextureGen
{
    /// <summary>A handle to one float image in a graph. The default value means "no field".</summary>
    public readonly struct Field
    {
        public readonly int Id;
        public Field(int id) { Id = id; }
        public bool IsValid => Id > 0;
    }

    public struct VoronoiResult
    {
        /// <summary>Distance to the cell border.</summary>
        public Field Edge;
        /// <summary>Random value in [0, 1) for each cell.</summary>
        public Field Id;
        /// <summary>Distance to the cell point.</summary>
        public Field Center;
        /// <summary>
        /// A tilted plane for each cell: 0 at the cell point, with a random slope direction and a slope up to 1.
        /// As a height field it gives flat facets with hard creases.
        /// </summary>
        public Field Plane;
    }

    public struct StonesResult
    {
        /// <summary>Signed distance to the nearest stone in UV units. Negative in a stone.</summary>
        public Field Distance;
        /// <summary>Random value in [0, 1) for each stone.</summary>
        public Field Id;
    }

    /// <summary>The unit normal of a height field. X points right, Y points up in the texture, Z points out of it.</summary>
    public struct NormalResult
    {
        public Field X, Y, Z;
        public bool IsValid => X.IsValid && Y.IsValid;
    }

    /// <summary>Settings of the masonry layout. All lengths are in UV units (1 = texture width).</summary>
    public struct StoneSettings
    {
        public int Rows;
        public float RowVariation;
        /// <summary>Mean stone width divided by the row height.</summary>
        public float Aspect;
        public float AspectVariation;
        /// <summary>Chance that a stone divides into smaller stones.</summary>
        public float SplitChance;
        public float Gap;
        public float InsetJitter;
        public float CornerRadius;
        /// <summary>0 = no cut corners, 1 = large cut corners.</summary>
        public float CornerCut;
        /// <summary>The distance output is correct up to this distance from a stone.</summary>
        public float Range;
        /// <summary>Largest offset that the warp fields can contain.</summary>
        public float MaxWarp;
        /// <summary>
        /// Exact number of stones to mark for each tile of the graph, spread apart from each other. The Id output of a marked stone is
        /// its random value plus 1 + k for mark number k (0, 1, 2, ...). "Id above 1" selects all marked
        /// stones (missing tiles); "Id from 1 to 2" selects the first mark, "from 2 to 3" the second.
        /// </summary>
        public int MarkCount;
        /// <summary>
        /// More marked stones, as an exact number for the whole texture. The graph tiles do not multiply
        /// this number: 1 gives one marked stone in the texture, also when the content repeats.
        /// These marks come after the marks of MarkCount in the numbering.
        /// </summary>
        public int MarkTotal;
        public int Seed;
    }

    public struct CloudsResult
    {
        /// <summary>1 in a cloud, 0 in the clear sky, and values between them in thin cloud.</summary>
        public Field Coverage;
        /// <summary>0 at the shaded base of a cloud, 1 at its lit tops. 0 in the clear sky.</summary>
        public Field Light;
    }

    /// <summary>Settings of the clouds node. All lengths are in UV units.</summary>
    public struct CloudSettings
    {
        public int LargeCount, SmallCount;
        public float LargeWidthMin, LargeWidthMax;
        public float SmallWidthMin, SmallWidthMax;
        /// <summary>Mean cloud height divided by the cloud width.</summary>
        public float Height;
        /// <summary>Round puffs in each paint pass of a large cloud. Small clouds use a fifth of them.</summary>
        public int Puffs;
        /// <summary>Edge softness of the puffs in pixels at a width of 1024.</summary>
        public float Softness;
        /// <summary>Largest slope of the cloud base, up or down.</summary>
        public float Slope;
        public int Seed;
    }

    /// <summary>Settings of the brush stroke node. All lengths are in UV units.</summary>
    public struct PaintSettings
    {
        public int Count;
        public float LengthMin, LengthMax;
        public float WidthMin, WidthMax;
        /// <summary>Degrees.</summary>
        public float Angle, AngleSpread;
        public float AlphaMin, AlphaMax;
        /// <summary>1 = the stroke takes the source value at its center, 0 = the stroke uses Value.</summary>
        public float SampleWeight;
        public float Value;
        public float ValueJitter;
        /// <summary>Added to the stroke value.</summary>
        public float ValueBias;
        /// <summary>A stroke is drawn only if MaskMin &lt;= mask at its center &lt;= MaskMax.</summary>
        public float MaskMin, MaskMax;
        /// <summary>Edge softness in pixels at a width of 1024.</summary>
        public float Softness;
        /// <summary>0 = flat stroke, 1 = strong streaks along the stroke.</summary>
        public float Bristle;
        public bool Ellipse;
        public int Seed;

        public static PaintSettings Default => new PaintSettings
        {
            Count = 1000, LengthMin = 0.03f, LengthMax = 0.06f, WidthMin = 0.012f, WidthMax = 0.025f,
            Angle = 0f, AngleSpread = 180f, AlphaMin = 0.2f, AlphaMax = 0.5f, SampleWeight = 1f,
            MaskMin = -1e9f, MaskMax = 1e9f, Softness = 1.5f,
        };
    }

    public enum OutputFormat
    {
        RGBA32 = 4,
        R8 = 1,
    }

    public sealed class TexOutput
    {
        public string Name;
        public OutputFormat Format;
        /// <summary>The bytes are data, not sRGB colors. True for grey textures and for normal maps.</summary>
        public bool Linear;
        public int NodeIndex;
    }

    /// <summary>One node of a graph before the compile step. Field ids replace the pointers.</summary>
    public sealed class TexNode
    {
        public NodeData Data;
        public readonly int[] Inputs = new int[4];
        public readonly int[] Outputs = new int[3];
        /// <summary>Index of the graph output that a Pack node writes, or -1.</summary>
        public int OutputIndex = -1;
        // After Compile: buffer index for each slot, or -1.
        public readonly int[] InputBuffers = { -1, -1, -1, -1 };
        public readonly int[] OutputBuffers = { -1, -1, -1 };
    }

    /// <summary>
    /// A texture recipe. Each method adds one or more nodes and returns the handle of the result.
    /// The graph contains parameters only. An executor (Burst jobs in Unity, or the offline tool) runs it.
    /// </summary>
    public sealed class TexGraph
    {
        public readonly int Width;
        public readonly int Height;
        public readonly List<TexNode> Nodes = new List<TexNode>();
        public readonly List<TexOutput> Outputs = new List<TexOutput>();
        /// <summary>After Compile: the number of floats in each buffer.</summary>
        public readonly List<int> BufferFloatCounts = new List<int>();

        readonly List<int> fieldFloatCounts = new List<int> { 0 };
        readonly uint graphSeed;
        uint seedCounter;
        bool compiled;

        public TexGraph(int size, int seed = 1, int tiles = 1) : this(size, size, seed, tiles) { }

        public TexGraph(int width, int height, int seed, int tiles = 1)
        {
            Width = width;
            Height = height;
            Tiles = Math.Max(1, tiles);
            graphSeed = TexHash.Hash((uint)seed);
            seedCounter = graphSeed;
        }

        /// <summary>
        /// How many times the recipe content repeats in each direction, with different random details in
        /// each repeat. 2 gives a texture that covers four times the surface before it repeats. The nodes
        /// multiply their counts (noise periods, cells, rows, cycles, strokes) with this number. Give all
        /// lengths in units of <see cref="Pixel"/>, and the look of the content stays the same.
        /// </summary>
        public readonly int Tiles;

        /// <summary>One pixel of the content at its tuned width of 1024, in UV units: 1 / (1024 * Tiles).</summary>
        public float Pixel => 1f / (1024f * Tiles);

        /// <summary>Converts pixels at a width of 1024 to UV units.</summary>
        public static float Px(float pixels) => pixels / 1024f;

        int ToPixels(float uv) => Math.Max(1, (int)Math.Round(uv * Width));

        // A node with seed 0 gets the next automatic seed. That seed changes if nodes are added before it.
        // Give an explicit seed to a node that makes the layout, so the layout stays the same.
        int NextSeed(int seed)
        {
            seedCounter = TexHash.Hash(seedCounter + 0x9E3779B9U);
            return seed != 0 ? (int)TexHash.Hash((uint)seed ^ graphSeed) : (int)seedCounter;
        }

        Field NewField(int floatCount = 0)
        {
            fieldFloatCounts.Add(floatCount > 0 ? floatCount : Width * Height);
            return new Field(fieldFloatCounts.Count - 1);
        }

        TexNode Add(TexOp op, Field in0 = default, Field in1 = default, Field in2 = default, Field in3 = default)
        {
            if (compiled) throw new InvalidOperationException("The graph is compiled. Make a new graph.");
            var node = new TexNode();
            node.Data.op = op;
            node.Data.width = Width;
            node.Data.height = Height;
            node.Inputs[0] = in0.Id; node.Inputs[1] = in1.Id; node.Inputs[2] = in2.Id; node.Inputs[3] = in3.Id;
            Nodes.Add(node);
            return node;
        }

        Field Out(TexNode node, int slot = 0, int floatCount = 0)
        {
            Field f = NewField(floatCount);
            node.Outputs[slot] = f.Id;
            return f;
        }

        // ---- Generators ----

        public Field Constant(float value)
        {
            var n = Add(TexOp.Constant);
            n.Data.f0 = new float4(value, 0, 0, 0);
            return Out(n);
        }

        /// <summary>
        /// A ramp from 0 to 1 that repeats: cyclesY = 4 gives four rows down the texture, with 0 at the top
        /// of each row. Use both counts for a diagonal ramp. With triangle, each cycle goes up to 1 and
        /// down to 0, so the field has no jump. Whole counts tile.
        /// The warp fields move the position (UV units), as in Voronoi. The jump of the ramp stays sharp.
        /// </summary>
        public Field Ramp(int cyclesX, int cyclesY, bool triangle = false, Field warpX = default, Field warpY = default)
        {
            var n = Add(TexOp.Ramp, warpX, warpY);
            n.Data.i0 = new int4(cyclesX * Tiles, cyclesY * Tiles, triangle ? 1 : 0, 0);
            return Out(n);
        }

        /// <summary>
        /// Periodic gradient noise. Fbm gives values near [0, 1] with a mean of 0.5.
        /// The optional integer matrix (m00, m01, m10, m11) turns or stretches the noise and keeps it tileable.
        /// </summary>
        public Field Noise(int period, int octaves = 1, float gain = 0.5f, NoiseMode mode = NoiseMode.Fbm,
            int periodY = 0, int4? matrix = null, int seed = 0)
        {
            var n = Add(TexOp.Noise);
            n.Data.i0 = new int4(NextSeed(seed), period * Tiles, (periodY > 0 ? periodY : period) * Tiles, octaves);
            n.Data.i1 = matrix ?? new int4(1, 0, 0, 1);
            n.Data.f0 = new float4(gain, (int)mode, 0, 0);
            return Out(n);
        }

        /// <summary>Noise that is remapped to [-amplitude, amplitude]. Use it as an offset for Warp, Voronoi or Stones.</summary>
        public Field WarpNoise(int period, float amplitude, int octaves = 2, int seed = 0)
        {
            return Remap(Noise(period, octaves, 0.55f, NoiseMode.Fbm, 0, null, seed), 0.2f, 0.8f, -amplitude, amplitude);
        }

        /// <summary>
        /// Voronoi cells on a jittered grid. The optional integer matrix turns or stretches the cells.
        /// With stretch, the distance is measured in cell space: grid cells that are long give long Voronoi cells.
        /// Without stretch the Voronoi cells are always almost round; then use search = 2 for long grid cells.
        /// </summary>
        public VoronoiResult Voronoi(int cellsX, int cellsY, float jitter = 1f, Field warpX = default, Field warpY = default,
            int4? matrix = null, int seed = 0, bool edge = true, bool id = true, bool center = false, int search = 1,
            bool stretch = false, bool plane = false)
        {
            var n = Add(TexOp.Voronoi, warpX, warpY);
            n.Data.i0 = new int4(NextSeed(seed), cellsX * Tiles, cellsY * Tiles, search);
            n.Data.i1 = matrix ?? new int4(1, 0, 0, 1);
            n.Data.f0 = new float4(jitter, stretch ? 1 : 0, plane ? 1 : 0, 0);
            var r = new VoronoiResult();
            if (edge) r.Edge = Out(n, 0);
            if (id) r.Id = Out(n, 1);
            if (plane) r.Plane = Out(n, 2);
            else if (center) r.Center = Out(n, 2);
            return r;
        }

        public StonesResult Stones(StoneSettings s, Field warpX = default, Field warpY = default)
        {
            var n = Add(TexOp.Stones, warpX, warpY);
            n.Data.i0 = new int4(NextSeed(s.Seed), s.Rows * Tiles, s.MarkCount * Tiles * Tiles + s.MarkTotal, 0);
            n.Data.f0 = new float4(s.RowVariation, s.Aspect, s.AspectVariation, s.SplitChance);
            n.Data.f1 = new float4(s.Gap, s.InsetJitter, s.CornerRadius, s.CornerCut);
            n.Data.f2 = new float4(s.Range, s.MaxWarp, 0, 0);
            return new StonesResult { Distance = Out(n, 0), Id = Out(n, 1) };
        }

        /// <summary>
        /// Heaps of round puffs with a level base and lit tops, spread apart from each other.
        /// Mix the sky with cloud colors: Light selects the color, Coverage is the mask.
        /// </summary>
        public CloudsResult Clouds(CloudSettings s)
        {
            var n = Add(TexOp.Clouds);
            int area = Tiles * Tiles;
            n.Data.i0 = new int4(NextSeed(s.Seed), s.LargeCount * area, s.SmallCount * area, s.Puffs);
            n.Data.f0 = new float4(s.LargeWidthMin, s.LargeWidthMax, s.SmallWidthMin, s.SmallWidthMax);
            n.Data.f1 = new float4(s.Height, s.Softness * Width / (1024f * Tiles), s.Slope, 0);
            return new CloudsResult { Coverage = Out(n, 0), Light = Out(n, 1) };
        }

        // ---- Filters ----

        /// <summary>
        /// Slope of a height field in one direction. A ramp from 0 to 1 across <paramref name="rampWidth"/>
        /// gives -1 or +1. The angle is in degrees: 0 = light from the left, 90 = light from the top.
        /// </summary>
        public Field Light(Field height, float angleDegrees, float rampWidth)
        {
            var n = Add(TexOp.Light, height);
            float a = math.radians(angleDegrees);
            n.Data.f0 = new float4(math.cos(a), math.sin(a), rampWidth, 0);
            return Out(n);
        }

        /// <summary>
        /// The normal of a height field, for a normal map. As in <see cref="Light"/>, a ramp from 0 to 1 across
        /// <paramref name="rampWidth"/> is a slope of 45 degrees: a larger width gives a stronger normal.
        /// The slope is the mean slope across 2 * <paramref name="radius"/> (UV units, 0 = one pixel). If only a
        /// small mip level is used, half a pixel of that level removes the details that it cannot show.
        /// </summary>
        public NormalResult Normal(Field height, float rampWidth, float radius = 0f)
        {
            var n = Add(TexOp.Normal, height);
            n.Data.i0 = new int4(ToPixels(radius), 0, 0, 0);
            n.Data.f0 = new float4(rampWidth, 0, 0, 0);
            return new NormalResult { X = Out(n, 0), Y = Out(n, 1), Z = Out(n, 2) };
        }

        public Field Blend(Field a, Field b, BlendMode mode, float amount = 1f, Field mask = default, float bias = 0f)
        {
            var n = Add(TexOp.Blend, a, b, mask);
            n.Data.i0 = new int4((int)mode, 0, 0, 0);
            n.Data.f0 = new float4(amount, bias, 0, 0);
            return Out(n);
        }

        /// <summary>lerp(a, b, amount * mask)</summary>
        public Field Mix(Field a, Field b, Field mask, float amount = 1f) => Blend(a, b, BlendMode.Mix, amount, mask);

        /// <summary>a + (b + bias) * amount * mask</summary>
        public Field Add(Field a, Field b, float amount = 1f, float bias = 0f, Field mask = default) => Blend(a, b, BlendMode.Add, amount, mask, bias);

        public Field Min(Field a, Field b) => Blend(a, b, BlendMode.Min);

        public Field Max(Field a, Field b) => Blend(a, b, BlendMode.Max);

        /// <summary>a * lerp(1, b, amount * mask)</summary>
        public Field Multiply(Field a, Field b, float amount = 1f, Field mask = default) => Blend(a, b, BlendMode.Multiply, amount, mask);

        /// <summary>Maps [inLo, inHi] to [outLo, outHi] and clamps. inLo can be larger than inHi.</summary>
        public Field Remap(Field src, float inLo, float inHi, float outLo = 0f, float outHi = 1f, bool smooth = false)
        {
            var n = Add(TexOp.Remap, src);
            n.Data.f0 = new float4(inLo, inHi, outLo, outHi);
            n.Data.i0 = new int4(smooth ? 1 : 0, 0, 0, 0);
            return Out(n);
        }

        /// <summary>Reads the source at an offset position. The offsets are in UV units.</summary>
        public Field Warp(Field src, Field offsetX, Field offsetY, float amount = 1f)
        {
            var n = Add(TexOp.Warp, src, offsetX, offsetY);
            n.Data.f0 = new float4(amount, 0, 0, 0);
            return Out(n);
        }

        /// <summary>Box blur. Three iterations are almost a Gaussian blur.</summary>
        public Field Blur(Field src, float radius, int iterations = 2)
        {
            int r = ToPixels(radius);
            Field f = src;
            for (int i = 0; i < iterations; i++)
            {
                var h = Add(TexOp.BlurH, f);
                h.Data.i0 = new int4(r, 0, 0, 0);
                var v = Add(TexOp.BlurV, Out(h));
                v.Data.i0 = new int4(r, 0, 0, 0);
                f = Out(v);
            }
            return f;
        }

        /// <summary>Kuwahara filter: flat areas with sharp borders, like paint.</summary>
        public Field Kuwahara(Field src, float radius, float sharpness = 8f)
        {
            int r = ToPixels(radius);
            var build = Add(TexOp.KuwaharaBuild, src);
            build.Data.i0 = new int4(r, 0, 0, 0);
            Field tables = Out(build, 0, TexKernels.KuwaharaScratchFloats(Width, Height, r));
            var apply = Add(TexOp.KuwaharaApply, tables);
            apply.Data.i0 = new int4(r, 0, 0, 0);
            apply.Data.f0 = new float4(sharpness, 0, 0, 0);
            return Out(apply);
        }

        /// <summary>Paints brush strokes on a copy of the canvas.</summary>
        public Field Paint(Field canvas, PaintSettings p, Field source = default, Field mask = default)
        {
            var n = Add(TexOp.Paint, canvas, source, mask);
            // The stroke count is for a square texture; the sizes are relative, so the count does not change with the size.
            n.Data.i0 = new int4(NextSeed(p.Seed), p.Count * Tiles * Tiles, p.Ellipse ? 1 : 0, 0);
            n.Data.f0 = new float4(p.LengthMin, p.LengthMax, p.WidthMin, p.WidthMax);
            n.Data.f1 = new float4(math.radians(p.Angle), math.radians(p.AngleSpread), p.AlphaMin, p.AlphaMax);
            n.Data.f2 = new float4(p.SampleWeight, p.Value, p.ValueJitter, p.MaskMin);
            n.Data.f3 = new float4(p.Softness * Width / (1024f * Tiles), p.Bristle, p.ValueBias, p.MaskMax);
            return Out(n);
        }

        /// <summary>
        /// Draws round dots at given positions on a copy of the canvas. Each dot is (x, y, diameter, value)
        /// in UV units of the whole texture: the graph tiles do not repeat the dots.
        /// Where dots overlap, the largest value stays. The softness is in pixels at a width of 1024.
        /// </summary>
        public Field Dots(Field canvas, IReadOnlyList<float4> dots, float softness = 1.5f)
        {
            Field f = canvas;
            for (int i = 0; i < dots.Count; i += 4)
            {
                var n = Add(TexOp.Dots, f);
                n.Data.i0 = new int4(math.asint(softness * Width / (1024f * Tiles)), 0, 0, 0);
                n.Data.f0 = dots[i];
                n.Data.f1 = i + 1 < dots.Count ? dots[i + 1] : default;
                n.Data.f2 = i + 2 < dots.Count ? dots[i + 2] : default;
                n.Data.f3 = i + 3 < dots.Count ? dots[i + 3] : default;
                f = Out(n);
            }
            return f;
        }

        // ---- Outputs ----

        /// <summary>Adds a texture output. Give one field for a grey texture, or the channels.</summary>
        public void Output(string name, Field red, Field green = default, Field blue = default, Field alpha = default,
            OutputFormat format = OutputFormat.RGBA32)
        {
            var n = Add(TexOp.Pack, red, green, blue, alpha);
            n.Data.i0 = new int4((int)format, 0, 0, 0);
            n.OutputIndex = Outputs.Count;
            Outputs.Add(new TexOutput { Name = name, Format = format, Linear = format == OutputFormat.R8, NodeIndex = Nodes.Count - 1 });
        }

        /// <summary>
        /// Adds a normal map as a separate linear RGBA texture. The channels are normal * 0.5 + 0.5, with Y up.
        /// </summary>
        public void OutputNormal(string name, NormalResult normal)
        {
            Output(name, normal.X, normal.Y, normal.Z);
            Nodes[Nodes.Count - 1].Data.i0.z = (int)PackMode.Normal;
            Outputs[Outputs.Count - 1].Linear = true;
        }

        /// <summary>
        /// Adds a grey sRGB texture that also contains its normal: red is the tone, green and blue are X and Y
        /// of the normal. A shader then reads both with one sample, and both always use the same filter.
        /// After the sRGB decode of the GPU: normal.xy = (sample.gb - <see cref="TexKernels.FlatNormal"/>) * 2.
        /// </summary>
        public void Output(string name, Field tone, NormalResult normal)
        {
            Output(name, tone, normal.X, normal.Y);
            Nodes[Nodes.Count - 1].Data.i0.z = (int)PackMode.ToneAndNormal;
        }

        // ---- Compile ----

        /// <summary>
        /// Gives a buffer to each field. Fields that are not in use at the same time share a buffer.
        /// </summary>
        public void Compile()
        {
            if (compiled) return;
            compiled = true;
            int fieldCount = fieldFloatCounts.Count;
            var lastUse = new int[fieldCount];
            for (int i = 0; i < fieldCount; i++) lastUse[i] = -1;
            for (int i = 0; i < Nodes.Count; i++)
                foreach (int f in Nodes[i].Inputs)
                    if (f > 0) lastUse[f] = i;

            var fieldBuffer = new int[fieldCount];
            var free = new Dictionary<int, Stack<int>>();
            for (int i = 0; i < Nodes.Count; i++)
            {
                TexNode node = Nodes[i];
                for (int s = 0; s < node.Outputs.Length; s++)
                {
                    int f = node.Outputs[s];
                    if (f <= 0) continue;
                    int size = fieldFloatCounts[f];
                    int buffer;
                    if (free.TryGetValue(size, out var stack) && stack.Count > 0) buffer = stack.Pop();
                    else { buffer = BufferFloatCounts.Count; BufferFloatCounts.Add(size); }
                    fieldBuffer[f] = buffer;
                    node.OutputBuffers[s] = buffer;
                }
                for (int s = 0; s < node.Inputs.Length; s++)
                {
                    int f = node.Inputs[s];
                    if (f <= 0) continue;
                    node.InputBuffers[s] = fieldBuffer[f];
                    if (lastUse[f] == i)
                    {
                        lastUse[f] = -2; // Released. The same field can be in two slots.
                        Release(free, fieldFloatCounts[f], fieldBuffer[f]);
                    }
                }
                // An output that no node reads is free immediately.
                foreach (int f in node.Outputs)
                    if (f > 0 && lastUse[f] == -1) Release(free, fieldFloatCounts[f], fieldBuffer[f]);
            }
        }

        static void Release(Dictionary<int, Stack<int>> free, int size, int buffer)
        {
            if (!free.TryGetValue(size, out var stack)) free[size] = stack = new Stack<int>();
            stack.Push(buffer);
        }

        /// <summary>Writes the buffer pointers into a copy of the node data.</summary>
        public static unsafe NodeData Bind(TexNode node, float** buffers)
        {
            NodeData d = node.Data;
            d.in0 = node.InputBuffers[0] >= 0 ? buffers[node.InputBuffers[0]] : null;
            d.in1 = node.InputBuffers[1] >= 0 ? buffers[node.InputBuffers[1]] : null;
            d.in2 = node.InputBuffers[2] >= 0 ? buffers[node.InputBuffers[2]] : null;
            d.in3 = node.InputBuffers[3] >= 0 ? buffers[node.InputBuffers[3]] : null;
            d.out0 = node.OutputBuffers[0] >= 0 ? buffers[node.OutputBuffers[0]] : null;
            d.out1 = node.OutputBuffers[1] >= 0 ? buffers[node.OutputBuffers[1]] : null;
            d.out2 = node.OutputBuffers[2] >= 0 ? buffers[node.OutputBuffers[2]] : null;
            return d;
        }
    }
}
