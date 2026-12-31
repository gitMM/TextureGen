// Timing probe for the Unity editor. Unity does not compile this file (the folder name ends with ~). Run it with:
//   unity command run_script --file "<clone of this repository>/Offline~/TexGenProbe.cs" --entry TexGenProbe.Measure
// Run Warm first: in the editor Burst compiles a job after its first schedule, and until then the job runs in Mono.
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using TextureGen;
using UnityEngine;

public static class TexGenProbe
{
    public static string Warm()
    {
        return Run(64, 1, false);
    }

    public static string Measure()
    {
        return Run(1024, 5, true);
    }

    /// <summary>Writes each texture as a PNG file to a folder, to compare with the offline renders.</summary>
    public static string Save(string folder)
    {
        var graphs = new List<TexGraph>();
        foreach (TexRecipe recipe in TexRecipes.All) graphs.Add(recipe.Build(1024, 0));
        using (TextureGenJob job = TextureGenerator.Schedule(graphs, true, true))
        {
            job.Complete();
            foreach (var pair in job.Textures)
            {
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, pair.Key + ".png"), pair.Value.EncodeToPNG());
                Object.DestroyImmediate(pair.Value);
            }
        }
        return "saved " + graphs.Count;
    }

    /// <summary>Time of each node type, one graph at a time.</summary>
    public static string Profile()
    {
        var sb = new StringBuilder();
        foreach (TexRecipe recipe in TexRecipes.All)
        {
            double[] best = null;
            for (int r = 0; r < 3; r++)
            {
                TextureGenJob job = TextureGenerator.Profile(recipe.Build(1024, 0), out double[] ms);
                foreach (Texture2D texture in job.Textures.Values) Object.DestroyImmediate(texture);
                if (best == null) best = ms;
                else for (int i = 0; i < ms.Length; i++) best[i] = System.Math.Min(best[i], ms[i]);
            }
            double sum = 0;
            foreach (double v in best) sum += v;
            sb.AppendLine($"{recipe.Name}: {sum:F1} ms in sequence");
            for (int i = 0; i < best.Length; i++)
                if (best[i] > 0.05) sb.AppendLine($"    {(TexOp)i,-14} {best[i],7:F1}");
        }
        return sb.ToString();
    }

    static string Run(int size, int repeats, bool single)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"size={size} burst={Unity.Burst.BurstCompiler.IsEnabled} workers={Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}");
        for (int r = 0; r < repeats; r++) sb.AppendLine("all three: " + Time(size, null));
        if (single)
            foreach (TexRecipe recipe in TexRecipes.All)
                sb.AppendLine(recipe.Name + ": " + Time(size, recipe.Name));
        return sb.ToString();
    }

    static string Time(int size, string only)
    {
        var watch = Stopwatch.StartNew();
        var graphs = new List<TexGraph>();
        foreach (TexRecipe recipe in TexRecipes.All)
            if (only == null || recipe.Name == only) graphs.Add(recipe.Build(size, 0));
        double build = watch.Elapsed.TotalMilliseconds;

        TextureGenJob job = TextureGenerator.Schedule(graphs);
        double schedule = watch.Elapsed.TotalMilliseconds;

        // The main thread does not help here, as at a startup where it does other work.
        while (!job.IsCompleted) Thread.Sleep(0);
        double jobs = watch.Elapsed.TotalMilliseconds;

        job.Complete();
        double total = watch.Elapsed.TotalMilliseconds;

        int nodes = 0;
        foreach (TexGraph g in graphs) nodes += g.Nodes.Count;
        foreach (Texture2D texture in job.Textures.Values) Object.DestroyImmediate(texture);
        return $"total {total:F1} ms = build graphs {build:F1} + schedule {schedule - build:F1} + jobs {jobs - schedule:F1} + upload {total - jobs:F1}  ({nodes} nodes)";
    }
}
