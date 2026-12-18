# LED Panel GI

A lightweight approximation of the light that LED panels (surfaces that show video) cast on their surroundings, for Unity URP.

- Unity 6000.3, Universal Render Pipeline 17.3 (linear color space; Forward+, Forward and the deferred paths)
- From Unity 6000.7 (URP 17.7), `LedGi/Surface` also works together with Surface Cache GI
- Documentation, demo scenes and an explanation of the method: https://github.com/Yothuba3/unity-led-gi

## Quick start

1. Add the **Led Gi Stage** component to an empty GameObject. A new stage has a volume of 12 x 6 x 8 m around the object and needs no bake.
2. Give the renderer that shows the LED image (a Quad, or any mesh with UVs from 0 to 1) a material with the **LedGi/Led** shader, then press **Add Panel** on the stage and assign the renderer.
3. Set **Setup > Volume** so that the box holds the panels and everything they should light.
4. Give the objects to be lit a material with the **LedGi/Surface** shader, or call `LedGiShade` (`Shaders/LedGiLighting.hlsl`) from a shader of your own; `LedGiSampleLight` in the same file gives the light alone, for a BRDF of your own. In a Shader Graph, use the **LED Panel GI Lit** sub graph (connect it to Emission).
5. Assign a texture or a render texture to **Image** of each panel (**Panels**). If empty, the panel uses the main texture of its renderer's shared material (**Image** on **LedGi/Led**), and if there is none, the test pattern chosen in **Pattern**. A texture that is not ready (a render texture that does not exist yet) leaves the panel black. The material's main texture tiling and offset apply to either texture source, with the texture's wrap mode per axis (Repeat, Clamp, Mirror or Mirror Once); the test pattern ignores them.

The **Samples** tab of the package in the Package Manager has a small scene set up this way (**Basic Stage**).

Objects lit by light probes (avatars, dynamic props) can receive the light without a shader of their own: add **Led Gi Apv Light** next to the stage. It writes the panels' light into the probes of the Adaptive Probe Volume every frame, so the scene needs a baked APV (Uniform voxel layout, and the panels' shadows do not apply to probes). Objects that use `LedGi/Surface` or the sub graphs would get the light twice, so use one or the other.

For a player build, add `Hidden/LedGi/Depth` and `Hidden/LedGi/Fog` to **Project Settings > Graphics > Always Included Shaders**.

## Contents

| Folder | Contents |
|---|---|
| `Runtime/` | `LedGiStage` (panels, volume, shadows, fog), `LedGiBars` (LED bars), `LedGiApvLight` (light for probe-lit objects) and what they use |
| `Shaders/` | The compute shader, the receiver functions (`LedGiLighting.hlsl`), the sub graphs for Shader Graph, the sample surface shader and the shaders of the panels and bars |
| `Editor/` | Inspectors and weight baking (`LedGiBaker`) |
| `Samples~/` | The Basic Stage sample |

## License

MIT. See [LICENSE.md](LICENSE.md).
