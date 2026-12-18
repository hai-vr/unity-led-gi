# Changelog

## [Unreleased]

- **Light probes.** The new `LedGiApvLight` component adds the light of the stage's panels to the Adaptive Probe Volume at run time, so that objects lit by light probes (avatars, dynamic props) receive it with any shader. A compute shader (`Shaders/LedGiApv.compute`) writes "baked probe + LED light" into the APV pool textures every frame. It needs a baked APV, the Uniform voxel layout, and an APV pool that a compute shader can write (tested with Unity 6000.7). Panel shadows do not apply to it.
- **Surface Cache GI.** From Unity 6.7 (URP 17.7), `LedGi/Surface` adds the indirect light of Surface Cache GI to the LED light, and has a Meta pass so that Surface Cache GI takes its materials into account. In older Unity versions the shader gives the same picture as before.

## [0.2.0] - 2026-12-10

- **Panel images.** Each panel has an **Image**: a texture, or a render texture that something else draws into (a Video Player, a camera). A panel without one reads the main texture of its renderer's shared material, and shows the test pattern if there is none. From a script: `LedGiStage.SetPanelImage`.
- **Material images and UVs.** `LedGi/Led` has an **Image** texture slot that works without a stage. The main texture's tiling and offset apply to both stage and material images, with Repeat, Clamp, Mirror and Mirror Once wrapping per axis. `LedGiStage.GetPanelSourceImage` returns the selected texture.
- **Panel display.** The stage overrides the material's main texture only when needed, and clears its property blocks when disabled or when a renderer leaves the stage. `_LedGiVideo` is still set for older shaders, with `_LedGiVideoST` for tiling and offset.
- **Shader Graph.** Two sub graphs, **LED Panel GI Lit** and **LED Panel GI Light** (Create Node > LED Panel GI), and the functions behind them in `Shaders/LedGiShaderGraph.hlsl`.
- **Rendering paths.** The forward passes of `LedGi/Surface`, `LedGi/Led` and `LedGi/Bar` are now tagged `UniversalForwardOnly`. With `UniversalForward` the deferred renderers did not draw them at all. Forward, Forward+, Deferred and Deferred+ give the same picture.
- **Sample.** **Basic Stage** in the Samples tab of the package: a small scene that needs no bake, with a stage image, the test pattern and a material image tiled 2 x 1.

## [0.1.0] - 2026-12-09

First version as a package.

- The components, shaders and editor code moved from `Assets/_LedGi` into this package (`Runtime`, `Shaders`, `Editor`). The demo scenes stay in the repository's Unity project.
- Weight baking is now `LedGiBaker` (it was part of `LedGiBuilder`, which is left with the generation of the demo scenes). New weights are created next to the scene.
- A new `LedGiStage` gets the package's compute shader, a volume around its object and **Panels Follow Renderers**, so that it lights the scene as soon as a panel is added. A new `LedGiBars` gets the compute shader.
- Inspector: a warning with a button when the compute shader is missing, a hint while there are no panels, and **Panels Follow Renderers** at the top of Setup.
