using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace TextureGen.Editor
{
    /// <summary>Generates the library recipes in the editor and shows the results.</summary>
    public sealed class TextureGenPreviewWindow : EditorWindow
    {
        static readonly int[] Sizes = { 256, 512, 1024, 2048 };
        static readonly string[] SizeNames = { "256", "512", "1024", "2048" };

        readonly List<Texture2D> textures = new List<Texture2D>();
        int sizeIndex = 2;
        int seed;
        double milliseconds;
        Vector2 scroll;

        [MenuItem("Window/TextureGen/Preview")]
        static void Open()
        {
            GetWindow<TextureGenPreviewWindow>("TextureGen");
        }

        void OnDisable()
        {
            Clear();
        }

        void Clear()
        {
            foreach (Texture2D texture in textures) DestroyImmediate(texture);
            textures.Clear();
        }

        void Generate()
        {
            Clear();
            var graphs = new List<TexGraph>();
            foreach (TexRecipe recipe in TexRecipes.All) graphs.Add(recipe.Build(Sizes[sizeIndex], seed));
            var watch = Stopwatch.StartNew();
            using (TextureGenJob job = TextureGenerator.Schedule(graphs, true, true))
            {
                job.Complete();
                milliseconds = watch.Elapsed.TotalMilliseconds;
                foreach (TexGraph graph in graphs)
                    foreach (TexOutput output in graph.Outputs)
                    {
                        Texture2D texture = job.Textures[output.Name];
                        texture.hideFlags = HideFlags.HideAndDontSave;
                        textures.Add(texture);
                    }
            }
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                sizeIndex = EditorGUILayout.Popup(sizeIndex, SizeNames, EditorStyles.toolbarPopup, GUILayout.Width(70));
                GUILayout.Label("Seed", GUILayout.Width(34));
                seed = EditorGUILayout.IntField(seed, GUILayout.Width(60));
                if (GUILayout.Button("Generate", EditorStyles.toolbarButton, GUILayout.Width(80))) Generate();
                GUILayout.FlexibleSpace();
                if (textures.Count > 0) GUILayout.Label($"{textures.Count} textures in {milliseconds:F1} ms");
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            float side = Mathf.Max(128f, Mathf.Min(position.width - 24f, 512f));
            foreach (Texture2D texture in textures)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(texture.name, EditorStyles.boldLabel);
                    if (GUILayout.Button("Save PNG", GUILayout.Width(80)))
                    {
                        string path = EditorUtility.SaveFilePanel("Save texture", "", texture.name, "png");
                        if (!string.IsNullOrEmpty(path)) File.WriteAllBytes(path, texture.EncodeToPNG());
                    }
                }
                Rect rect = GUILayoutUtility.GetRect(side, side, GUILayout.ExpandWidth(false));
                EditorGUI.DrawPreviewTexture(rect, texture);
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
