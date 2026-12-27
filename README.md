# WaterfallTaaFix

WaterfallTaaFix eliminates Waterfall engine plume z-fighting, nozzle shimmer, launchpad and terrain occlusion bugs, and temporal ghosting when TUFX Temporal Anti-Aliasing (TAA) is active on `Camera 00` in Kerbal Space Program 1.12.5. It works in both stock Forward rendering and Blackrack's Deferred renderer.

## Rendering modes

Press `Alt+Shift+W` in flight to switch modes live:

- **`PostTAA` (default).** Moves active `ModuleWaterfallFX` plumes and nozzle-throat `EngineCore` glow renderers (including `layer = 1` CryoEngines cores and `MaterialPropertyBlock`-driven cores on Stock, ReStock, CryoEngines, and Near Future engines) out of `Camera 00`'s pre-TAA transparent pass onto a transient unused layer (`7`, `6`, or `3`). It then injects a post-TAA pass right after `TemporalAntialiasing.Render` and before TUFX `RenderBuiltins`, so HDR Bloom, AutoExposure, and ColorGrading still apply to plumes. An unjittered depth buffer (`cam.nonJitteredProjectionMatrix`) rasterizes opaque vessel geometry (including late-baked `BestPartIsNoPart` meshes), nearby KSC statics (`PQSCity`, `PQSCity2`, `UpgradeableFacility`, `DestructibleBuilding`), and active `PQS` planetary terrain quads without D3D11 SRV/DSV hazards. `Waterfall/Distortion (Dynamic)` uses a post-TAA screen grab (`_BackgroundTexture` and `_GrabTexture`).
- **`JitterTransparents`.** Enables `camera.useJitteredProjectionMatrixForTransparentRendering = true` as a lighter fallback.
- **`Off`.** Restores stock TUFX TAA behavior for live A/B comparison.

## Performance

- Zero per-frame GC allocations in steady flight.
- Zero active cost when no engine plumes or `EngineCore` glows are rendering.
- Event-driven vessel and static scenery caches eliminate per-frame `FindObjectsOfType` and `GetComponentsInChildren` calls.
- Camera-forward depth and AABB frustum culling skip all terrain and scenery draws in orbit.
- Depth draws batch by rasterizer state (`Cull Back` then `Cull Off`), and the `Alt+Shift+W` window disables its `MonoBehaviour` when closed (0.000 ms `OnGUI` overhead).

## Requirements and installation

Required:

- Kerbal Space Program 1.12.5
- HarmonyKSP (`000_Harmony`)
- Waterfall
- TUFX (with Temporal Anti-Aliasing enabled)

Installation:

1. Download `WaterfallTaaFix.zip` from [GitHub Releases](https://github.com/rafonium/WaterfallTaaFix/releases).
2. Extract `GameData/WaterfallTaaFix/` into `<KSP>/GameData/`.

## Building from source

Compile `src/WaterfallTaaFix.csproj` targeting `.NET Framework 4.7.2` against KSP 1.12.5 managed assemblies with `<Private>false</Private>` on all KSP, Unity, and Harmony references.

## License

MIT License. See [LICENSE](LICENSE).
