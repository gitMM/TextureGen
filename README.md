# TextureGen

TextureGen generates textures from code at startup. A recipe is a graph of nodes. Burst jobs run the graph on the worker threads.

## Install

Add this line to the `dependencies` in `Packages/manifest.json`:

```json
"com.transhuman.texturegen": "https://github.com/gitMM/TextureGen.git#v0.5.0"
```

## Recipes

The package contains no recipes. Put your recipes in the project. A recipe is a public static function with this form:

```csharp
[TexRecipe("my-texture")]
public static TexGraph MyTexture(int size, int seed)
```

The window `Window > TextureGen > Preview` shows all recipes of the project.

## Normal maps

Normal maps are optional. `Normal` makes a normal from any height field of the recipe. Then select one output:

```csharp
NormalResult normal = g.Normal(height, rampWidth);
g.OutputNormal("my-texture-normal", normal); // a separate linear normal map
g.Output("my-texture", tone, normal);        // one texture: red = tone, green and blue = normal X and Y
```

The second output is for grey textures. The shader reads the tone and the normal with one sample, so both use the same filter and the same mip level. Decode it in an sRGB texture with `normal.xy = (sample.gb - 0.5028865) * 2`.

## Offline renderer

`Offline~` is a .NET 9 console program. It renders the recipes to PNG files without Unity. Unity ignores this folder.

Clone this repository, then run these commands in the clone. Open the Unity project one time first, because the program uses its `Unity.Mathematics.dll`.

```
dotnet build -c Release Offline~ -p:UnityProject=<full path of the Unity project> -p:RecipesDir=<full path of the recipe folder>
dotnet Offline~/bin/Release/net9.0/TextureGenOffline.dll <output folder> 1024 [--seed=N] [recipe names...]
```
