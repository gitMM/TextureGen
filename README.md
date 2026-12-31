# TextureGen

TextureGen generates textures from code at startup. A recipe is a graph of nodes. Burst jobs run the graph on the worker threads.

## Install

Add this line to the `dependencies` in `Packages/manifest.json`:

```json
"com.transhuman.texturegen": "ssh://gitea@gitea.thd.vg/MM/texturegen.git#v0.4.0"
```

## Recipes

The package contains no recipes. Put your recipes in the project. A recipe is a public static function with this form:

```csharp
[TexRecipe("my-texture")]
public static TexGraph MyTexture(int size, int seed)
```

The window `Window > TextureGen > Preview` shows all recipes of the project.

## Offline renderer

`Offline~` is a .NET 9 console program. It renders the recipes to PNG files without Unity. Unity ignores this folder.

Clone this repository, then run these commands in the clone. Open the Unity project one time first, because the program uses its `Unity.Mathematics.dll`.

```
dotnet build -c Release Offline~ -p:UnityProject=<full path of the Unity project> -p:RecipesDir=<full path of the recipe folder>
dotnet Offline~/bin/Release/net9.0/TextureGenOffline.dll <output folder> 1024 [--seed=N] [recipe names...]
```
