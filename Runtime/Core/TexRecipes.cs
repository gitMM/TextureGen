using System;
using System.Collections.Generic;
using System.Reflection;

namespace TextureGen
{
    /// <summary>
    /// Marks a recipe of the project: a public static function <c>TexGraph Name(int size, int seed)</c>.
    /// Tools (the preview window, the offline renderer) find the recipes by this attribute.
    /// The game can call the function directly.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TexRecipeAttribute : Attribute
    {
        public readonly string Name;
        public TexRecipeAttribute(string name) { Name = name; }
    }

    public struct TexRecipe
    {
        public string Name;
        /// <summary>Makes the graph from a size in pixels and a seed. Seed 0 gives the tuned look.</summary>
        public Func<int, int, TexGraph> Build;
    }

    /// <summary>Finds the recipes of the project. The library itself contains no recipes.</summary>
    public static class TexRecipes
    {
        static List<TexRecipe> all;

        /// <summary>All functions with <see cref="TexRecipeAttribute"/> in the loaded assemblies, sorted by name.</summary>
        public static IReadOnlyList<TexRecipe> All
        {
            get
            {
                if (all == null) all = Find();
                return all;
            }
        }

        /// <summary>Forgets the list. The next read of <see cref="All"/> searches again.</summary>
        public static void Refresh() { all = null; }

        static List<TexRecipe> Find()
        {
            var found = new List<TexRecipe>();
            string library = typeof(TexRecipes).Assembly.GetName().Name;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                // Only an assembly that refers to this library can contain a recipe.
                bool refers = assembly == typeof(TexRecipes).Assembly;
                if (!refers)
                {
                    foreach (AssemblyName name in assembly.GetReferencedAssemblies())
                    {
                        if (name.Name == library) { refers = true; break; }
                    }
                }
                if (!refers) continue;

                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (Type type in types)
                {
                    if (type == null) continue;
                    foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                    {
                        var attribute = method.GetCustomAttribute<TexRecipeAttribute>();
                        if (attribute == null) continue;
                        var build = (Func<int, int, TexGraph>)Delegate.CreateDelegate(typeof(Func<int, int, TexGraph>), method, false);
                        if (build != null) found.Add(new TexRecipe { Name = attribute.Name, Build = build });
                    }
                }
            }
            found.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return found;
        }
    }
}
