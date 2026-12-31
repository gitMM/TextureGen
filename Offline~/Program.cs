// Offline executor for TextureGen graphs. Usage:
//   dotnet build -c Release Offline~ -p:UnityProject=<full path of the Unity project> -p:RecipesDir=<full path of the recipe folder>
//   dotnet Offline~/bin/Release/net9.0/TextureGenOffline.dll <output folder> [size] [--seed=N] [recipe names...]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using TextureGen;

namespace Unity.Collections.LowLevel.Unsafe
{
    // Unity has this attribute. The offline build needs only the name.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class NativeDisableUnsafePtrRestrictionAttribute : Attribute { }
}

static unsafe class Program
{
    const int RowsPerBand = 16;

    static int Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : ".";
        int size = args.Length > 1 ? int.Parse(args[1]) : 1024;
        var names = new HashSet<string>();
        int seed = 0;
        for (int i = 2; i < args.Length; i++)
        {
            if (args[i].StartsWith("--seed=")) seed = int.Parse(args[i].Substring(7));
            else names.Add(args[i]);
        }
        Directory.CreateDirectory(outDir);

        foreach (var recipe in TexRecipes.All)
        {
            if (names.Count > 0 && !names.Contains(recipe.Name)) continue;
            // The first run includes the JIT compile. The second run gives the time.
            Run(recipe.Build(size, seed), null, null);
            var opTime = new Dictionary<TexOp, double>();
            var watch = Stopwatch.StartNew();
            TexGraph g = recipe.Build(size, seed);
            Run(g, outDir, opTime);
            double total = watch.Elapsed.TotalMilliseconds;
            Console.WriteLine($"{recipe.Name}: {total:F1} ms, {g.Nodes.Count} nodes, {g.BufferFloatCounts.Count} buffers");
            foreach (var kv in opTime) Console.WriteLine($"    {kv.Key,-14} {kv.Value,7:F1} ms");
        }
        return 0;
    }

    static void Run(TexGraph g, string outDir, Dictionary<TexOp, double> opTime)
    {
        g.Compile();
        int bufferCount = g.BufferFloatCounts.Count;
        float** buffers = (float**)NativeMemory.Alloc((nuint)(bufferCount * sizeof(float*)));
        for (int i = 0; i < bufferCount; i++)
            buffers[i] = (float*)NativeMemory.AlignedAlloc((nuint)g.BufferFloatCounts[i] * sizeof(float), 64);

        foreach (TexNode node in g.Nodes)
        {
            NodeData data = TexGraph.Bind(node, buffers);
            byte* pixels = null;
            if (data.op == TexOp.Pack)
            {
                pixels = (byte*)NativeMemory.Alloc((nuint)(g.Width * g.Height * data.i0.x));
                data.out0 = (float*)pixels;
            }
            var watch = Stopwatch.StartNew();
            if (TexKernels.IsSerial(data.op))
            {
                TexKernels.Execute(ref data, 0, g.Height);
            }
            else
            {
                int bands = (g.Height + RowsPerBand - 1) / RowsPerBand;
                Parallel.For(0, bands, band =>
                {
                    NodeData local = data;
                    int y0 = band * RowsPerBand;
                    TexKernels.Execute(ref local, y0, Math.Min(y0 + RowsPerBand, local.height));
                });
            }
            if (opTime != null)
            {
                opTime.TryGetValue(data.op, out double t);
                opTime[data.op] = t + watch.Elapsed.TotalMilliseconds;
            }
            if (pixels != null)
            {
                if (outDir != null)
                    WritePng(Path.Combine(outDir, g.Outputs[node.OutputIndex].Name + ".png"), pixels, g.Width, g.Height, data.i0.x);
                NativeMemory.Free(pixels);
            }
        }

        for (int i = 0; i < bufferCount; i++) NativeMemory.AlignedFree(buffers[i]);
        NativeMemory.Free(buffers);
    }

    static void WritePng(string path, byte* pixels, int width, int height, int channels)
    {
        int stride = width * channels;
        var raw = new byte[(stride + 1) * height];
        for (int y = 0; y < height; y++)
            Marshal.Copy((IntPtr)(pixels + y * stride), raw, y * (stride + 1) + 1, stride);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true)) z.Write(raw, 0, raw.Length);

        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBigEndian(header, 0, width);
        WriteBigEndian(header, 4, height);
        header[8] = 8;
        header[9] = (byte)(channels == 1 ? 0 : 6);
        WriteChunk(file, "IHDR", header);
        WriteChunk(file, "IDAT", compressed.ToArray());
        WriteChunk(file, "IEND", Array.Empty<byte>());
    }

    static void WriteBigEndian(byte[] dst, int offset, int value)
    {
        dst[offset] = (byte)(value >> 24); dst[offset + 1] = (byte)(value >> 16);
        dst[offset + 2] = (byte)(value >> 8); dst[offset + 3] = (byte)value;
    }

    static void WriteChunk(Stream s, string type, byte[] data)
    {
        var buffer = new byte[data.Length + 12];
        WriteBigEndian(buffer, 0, data.Length);
        for (int i = 0; i < 4; i++) buffer[4 + i] = (byte)type[i];
        Array.Copy(data, 0, buffer, 8, data.Length);
        uint crc = 0xffffffff;
        for (int i = 4; i < data.Length + 8; i++)
        {
            crc ^= buffer[i];
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        WriteBigEndian(buffer, data.Length + 8, (int)~crc);
        s.Write(buffer, 0, buffer.Length);
    }
}
