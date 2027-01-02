using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace TextureGen
{
    [BurstCompile]
    struct NodeBandJob : IJobParallelFor
    {
        public NodeData Node;
        public int RowsPerBand;

        public void Execute(int index)
        {
            int y0 = index * RowsPerBand;
            TexKernels.Execute(ref Node, y0, math.min(y0 + RowsPerBand, Node.height));
        }
    }

    [BurstCompile]
    struct NodeJob : IJob
    {
        public NodeData Node;

        public void Execute()
        {
            TexKernels.Execute(ref Node, 0, Node.height);
        }
    }

    [BurstCompile]
    unsafe struct MipJob : IJob
    {
        [NativeDisableUnsafePtrRestriction] public byte* Source;
        [NativeDisableUnsafePtrRestriction] public byte* Destination;
        public int SourceWidth;
        public int SourceHeight;
        public int Channels;
        public bool Normals;

        public void Execute()
        {
            TexKernels.MipDown(Source, Destination, SourceWidth, SourceHeight, Channels, Normals);
        }
    }

    /// <summary>
    /// A set of textures that the worker threads calculate. Call <see cref="Complete"/> before you use a texture.
    /// The caller owns the textures. Dispose releases only the work memory.
    /// </summary>
    public sealed unsafe class TextureGenJob : IDisposable
    {
        internal JobHandle Handle;
        internal readonly List<IntPtr> Buffers = new List<IntPtr>();
        internal bool KeepReadable;
        readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        bool finished;

        public IReadOnlyDictionary<string, Texture2D> Textures => textures;

        /// <summary>True when the jobs are done. Complete then returns immediately.</summary>
        public bool IsCompleted => finished || Handle.IsCompleted;

        internal void AddTexture(string name, Texture2D texture)
        {
            textures[name] = texture;
        }

        /// <summary>Waits for the jobs, sends the pixels to the GPU and releases the work memory.</summary>
        public void Complete()
        {
            if (finished) return;
            finished = true;
            Handle.Complete();
            foreach (Texture2D texture in textures.Values) texture.Apply(false, !KeepReadable);
            foreach (IntPtr buffer in Buffers) UnsafeUtility.Free((void*)buffer, Allocator.Persistent);
            Buffers.Clear();
        }

        public Texture2D Get(string name)
        {
            Complete();
            return textures[name];
        }

        public void Dispose()
        {
            Complete();
        }
    }

    /// <summary>Runs texture graphs with Burst jobs. Call these functions from the main thread.</summary>
    public static unsafe class TextureGenerator
    {
        const int RowsPerBand = 16;

        /// <summary>Generates one graph and waits for the result. Returns the first output.</summary>
        public static Texture2D Generate(TexGraph graph, bool mipmaps = true, bool keepReadable = false)
        {
            using (TextureGenJob job = Schedule(new[] { graph }, mipmaps, keepReadable))
            {
                return job.Get(graph.Outputs[0].Name);
            }
        }

        /// <summary>
        /// Schedules all nodes of all graphs and returns immediately. Independent nodes run at the same time.
        /// </summary>
        public static TextureGenJob Schedule(IReadOnlyList<TexGraph> graphs, bool mipmaps = true, bool keepReadable = false)
        {
            var result = new TextureGenJob { KeepReadable = keepReadable };
            JobHandle all = default;
            foreach (TexGraph graph in graphs) all = JobHandle.CombineDependencies(all, ScheduleGraph(graph, result, mipmaps));
            result.Handle = all;
            JobHandle.ScheduleBatchedJobs();
            return result;
        }

        /// <summary>
        /// Runs one graph node by node and measures the time of each node type in milliseconds.
        /// The array index is the TexOp value. Use this only to find slow nodes: it is slower than Schedule.
        /// The caller owns the textures of the returned job.
        /// </summary>
        public static TextureGenJob Profile(TexGraph graph, out double[] opMilliseconds, bool mipmaps = true)
        {
            opMilliseconds = new double[Enum.GetValues(typeof(TexOp)).Length];
            var result = new TextureGenJob();
            result.Handle = ScheduleGraph(graph, result, mipmaps, opMilliseconds);
            result.Complete();
            return result;
        }

        static JobHandle ScheduleGraph(TexGraph graph, TextureGenJob result, bool mipmaps, double[] opMilliseconds = null)
        {
            graph.Compile();
            int bufferCount = graph.BufferFloatCounts.Count;
            float** buffers = stackalloc float*[bufferCount];
            for (int i = 0; i < bufferCount; i++)
            {
                buffers[i] = (float*)UnsafeUtility.Malloc((long)graph.BufferFloatCounts[i] * sizeof(float), 64, Allocator.Persistent);
                result.Buffers.Add((IntPtr)buffers[i]);
            }

            // Two fields can share a buffer. A node that writes a buffer waits for the last writer
            // and for all nodes that read the last contents.
            var writer = new JobHandle[bufferCount];
            var readers = new JobHandle[bufferCount];
            JobHandle all = default;
            foreach (TexNode node in graph.Nodes)
            {
                NodeData data = TexGraph.Bind(node, buffers);
                JobHandle dependencies = default;
                foreach (int b in node.InputBuffers)
                    if (b >= 0) dependencies = JobHandle.CombineDependencies(dependencies, writer[b]);
                foreach (int b in node.OutputBuffers)
                    if (b >= 0) dependencies = JobHandle.CombineDependencies(dependencies, writer[b], readers[b]);

                Texture2D texture = null;
                if (data.op == TexOp.Pack)
                {
                    TexOutput output = graph.Outputs[node.OutputIndex];
                    bool grey = output.Format == OutputFormat.R8;
                    texture = new Texture2D(graph.Width, graph.Height, grey ? TextureFormat.R8 : TextureFormat.RGBA32, mipmaps, output.Linear)
                    {
                        name = output.Name,
                        wrapMode = TextureWrapMode.Repeat,
                        filterMode = FilterMode.Trilinear,
                        anisoLevel = 4,
                    };
                    result.AddTexture(output.Name, texture);
                    data.out0 = (float*)texture.GetPixelData<byte>(0).GetUnsafePtr();
                    data.i0.y = 1; // Unity textures have row 0 at the bottom.
                }

                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                JobHandle handle;
                if (TexKernels.IsSerial(data.op))
                {
                    handle = new NodeJob { Node = data }.Schedule(dependencies);
                }
                else
                {
                    int bands = (graph.Height + RowsPerBand - 1) / RowsPerBand;
                    handle = new NodeBandJob { Node = data, RowsPerBand = RowsPerBand }.Schedule(bands, 1, dependencies);
                }

                foreach (int b in node.OutputBuffers)
                    if (b >= 0) { writer[b] = handle; readers[b] = default; }
                foreach (int b in node.InputBuffers)
                    if (b >= 0) readers[b] = JobHandle.CombineDependencies(readers[b], handle);

                if (texture != null)
                {
                    int width = graph.Width, height = graph.Height;
                    for (int level = 1; level < texture.mipmapCount; level++)
                    {
                        handle = new MipJob
                        {
                            Source = (byte*)texture.GetPixelData<byte>(level - 1).GetUnsafePtr(),
                            Destination = (byte*)texture.GetPixelData<byte>(level).GetUnsafePtr(),
                            SourceWidth = width,
                            SourceHeight = height,
                            Channels = data.i0.x,
                            Normals = data.i0.z == (int)PackMode.ToneAndNormal,
                        }.Schedule(handle);
                        width = math.max(1, width >> 1);
                        height = math.max(1, height >> 1);
                    }
                }
                if (opMilliseconds != null)
                {
                    handle.Complete();
                    opMilliseconds[(int)data.op] += (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                }
                all = JobHandle.CombineDependencies(all, handle);
            }
            return all;
        }
    }
}
