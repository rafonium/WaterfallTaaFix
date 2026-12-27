<div align="center">

<h1>WaterfallTaaFix</h1>

<p>Post-TAA rendering pipeline for Kerbal Space Program 1.12.5 that isolates Waterfall plumes and engine-core glows from TUFX temporal reprojection.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-1.2.0-0284c7?style=flat-square" alt="Version 1.2.0">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/Harmony-2.x-334155?style=flat-square" alt="Harmony 2">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

<p>
  <a href="#overview">Overview</a> |
  <a href="#how-it-works">How it works</a> |
  <a href="#rendering-modes">Modes</a> |
  <a href="#configuration">Configuration</a> |
  <a href="#in-game-tuning">In-game tuning</a> |
  <a href="#installation">Installation</a> |
  <a href="#building-from-source">Build</a>
</p>

</div>

## Overview

Under TUFX Temporal Anti-Aliasing on flight `Camera 00`, Unity applies sub-pixel projection jitter to opaque geometry. Transparent Waterfall plumes and nozzle-throat engine cores render against mismatched projection and depth buffers, then pass through temporal reprojection and sharpening. That pipeline produces four artifacts in flight:

- Plume z-fighting and shimmering edges against engine nozzles.
- Launchpad, vessel, and terrain occlusion bleed-through.
- Green TAA sharpening halos around additive engine-core glows.
- Temporal ghosting trails behind moving plumes.

WaterfallTaaFix intercepts the TUFX post-processing pipeline through Harmony without modifying Waterfall or TUFX assemblies. In its default `PostTAA` mode, the plugin isolates active plumes and engine-core glows from the pre-TAA pass, resolves TAA on the opaque scene, rasterizes an unjittered vessel and scenery depth buffer, and draws plumes and distortion back into the HDR color target before TUFX Bloom, AutoExposure, and ColorGrading run.

| Property | Value |
|---|---|
| Target game | Kerbal Space Program 1.12.5 |
| Runtime framework | .NET Framework 4.7.2 |
| Hard dependency | `000_Harmony` |
| Soft-bound targets | TUFX and Waterfall via compiled reflection delegates |
| Flight idle overhead | Zero per-frame GC allocations and zero extra draw calls when engines are off |
| In-game tuner hotkey | `Alt+Shift+W` in flight |

## How it works

```mermaid
flowchart LR
    A[Camera 00 pre-TAA pass] --> B[Move active plumes and engine cores to isolated layer]
    B --> C[Clear isolated layer from Camera 00 culling mask]
    C --> D[TUFX TemporalAntialiasing.Render]
    D --> E[Unjittered depth prepass for vessel, scenery, and PQS quads]
    E --> F[Draw sorted Waterfall plumes and EngineCore glows]
    F --> G[Optional grab blit and plume distortion pass]
    G --> H[TUFX Bloom, AutoExposure, and ColorGrading]
    H --> I[OnPostRender restores layers and culling mask]
```

### Layer isolation and restoration

In flight view outside Map View and IVA, `WaterfallPostTaaRenderer` locates active `ModuleWaterfallFX` renderers and visible engine-core glow renderers on parts that carry `ModuleWaterfallFX` or `ModuleEngines`. Before `Camera 00` renders its transparent pass, the plugin moves those GameObjects onto an unused KSP layer and clears that layer bit from `cam.cullingMask`. The preferred layer is `7`, with automatic fallback through layers `6` and `3` after verifying `LayerMask.LayerToName` is empty.

After rendering completes, Harmony hooks on `PostProcessLayer.OnPostRender` and `PostProcessLayer.OnDisable` restore every `GameObject.layer` and the original camera culling mask bit.

### Unjittered depth prepass

Immediately after `TemporalAntialiasing.Render` finishes, the plugin injects a `WaterfallTaaFix.PostTAA` command buffer into `context.command`. When `DepthMode` is `UnjitteredVessel`, or when Forward MSAA is active on the flight camera, the buffer allocates a temporary 24-bit linear depth render texture named `_WaterfallTaaFixDepthRT` and binds `cam.worldToCameraMatrix` with `cam.nonJitteredProjectionMatrix`.

The depth prepass rasterizes opaque meshes whose material render queue is below `2450`. It uses `Hidden/Internal-Colored`, or `Unlit/Color` and `KSP/Diffuse` as fallbacks, batched into back-face culled draws followed by double-sided draws. Three geometry sources feed the prepass:

- **Vessel geometry.** Parts on layers `0`, `15`, `16`, `17`, `19`, `23`, and `26`. `SkinnedMeshRenderer` bounds expand by `1.0 m` to cover animated gimbal nozzles.
- **Static scenery.** Nearby structures on layers `15` and `0` gathered from `body.pqsSurfaceObjects`, `SpaceCenter.Instance`, `UpgradeableFacility`, `DestructibleBuilding`, `SpaceCenterBuilding`, and `PQSSurfaceObject`. Synthetic bounds whose squared extents exceed `1e10` are skipped.
- **Terrain quads.** Active `PQS` and `ChildSpheres` leaf `PQ` terrain quads walked through a pre-allocated iterative stack of 512 entries.

The command buffer binds the color target and `_WaterfallTaaFixDepthRT` directly as hardware render-target and depth-stencil views without binding the depth texture as `_CameraDepthTexture` at the same time. That avoids D3D11 read-write resource hazards.

### Plume, engine-core, and distortion draw

The plugin sorts `regularDrawList` by material render queue and submission order, then emits `cmd.DrawRenderer` for each submesh. Engine-core detection identifies non-Waterfall transparent renderers whose render queue is at least `2450` and whose shader matches KSP additive or alpha-blended particle shaders, or whose renderer name appears in `ModuleColorChanger.includedRenderers` including CryoEngines layer `1` cores. A renderer enters the draw list only when its `MaterialPropertyBlock` or `sharedMaterial` brightness `max(r, g, b) * a` exceeds `0.002`.

When `RenderDistortion` and `Waterfall.Settings.EnableDistortion` are both enabled, materials carrying a `_Strength` property route to `distortionDrawList`. The command buffer blits the current HDR color target into a temporary `_WaterfallTaaFixGrabRT`, exposes `_GrabTexture` and `_BackgroundTexture` along with their texel sizes, rebinds the color and depth targets with unjittered matrices, draws distortion renderers, and releases both temporary render textures.

## Rendering modes

| Mode | Behavior | Recommended use |
|---|---|---|
| `PostTAA` | Isolates plumes and engine cores, builds an unjittered depth buffer, and redraws them after TAA and before Bloom and ColorGrading. | Default mode for single-camera flight on Forward and Deferred renderers. |
| `JitterTransparents` | Sets `cam.useJitteredProjectionMatrixForTransparentRendering` to `true` inside `ConfigureJitteredProjectionMatrix` and stereo variants. | Automatic fallback when VR stereo is active, or lightweight alternative if depth prepass is unwanted. |
| `Off` | Leaves TUFX TAA and Waterfall untouched. | Side-by-side comparison inside the in-game tuning window. |

## Configuration

Settings live in [GameData/WaterfallTaaFix/WaterfallTaaFix.cfg](GameData/WaterfallTaaFix/WaterfallTaaFix.cfg) inside a `WATERFALL_TAA_FIX` node. Changes saved from the in-game window overwrite this file directly.

```cfg
WATERFALL_TAA_FIX
{
    Mode = PostTAA
    DepthMode = UnjitteredVessel
    IncludeSceneryDepth = True
    SceneryDepthMarginMeters = 250
    RenderDistortion = True
    IncludeEngineCoreRenderers = True
    UseGpuProjectionMatrix = False
    IsolatedLayer = 7
    EnableHotkeyWindow = True
    DebugLogging = False
}
```

| Key | Default | Valid range or values | Effect |
|---|---|---|---|
| `Mode` | `PostTAA` | `PostTAA`, `JitterTransparents`, `Off` | Selects the active TAA compatibility strategy. |
| `DepthMode` | `UnjitteredVessel` | `UnjitteredVessel`, `CameraDepth` | Chooses between the custom unjittered depth prepass and the existing camera depth buffer. Forward MSAA automatically forces `UnjitteredVessel`. |
| `IncludeSceneryDepth` | `True` | `True`, `False` | Includes launchpads, buildings, KerbalKonstructs objects, and PQS terrain in the unjittered depth prepass. |
| `SceneryDepthMarginMeters` | `250` | `25` to `5000` | Extra camera-forward distance in meters beyond the farthest active plume depth, with a `50 m` floor, used to cull distant scenery and terrain. |
| `RenderDistortion` | `True` | `True`, `False` | Enables the post-TAA background grab and heat-distortion pass when Waterfall distortion is turned on. |
| `IncludeEngineCoreRenderers` | `True` | `True`, `False` | Isolates and redraws glowing nozzle-throat engine cores alongside Waterfall plumes. |
| `UseGpuProjectionMatrix` | `False` | `True`, `False` | Converts `nonJitteredProjectionMatrix` through `GL.GetGPUProjectionMatrix` before drawing. |
| `IsolatedLayer` | `7` | `3` to `31` | Preferred empty Unity layer for transient plume isolation. Falls back through `7`, `6`, and `3` if occupied. |
| `EnableHotkeyWindow` | `True` | `True`, `False` | Allows toggling the flight diagnostic window with `Alt+Shift+W`. |
| `DebugLogging` | `False` | `True`, `False` | Writes verbose pipeline diagnostics to `KSP.log`. |

## In-game tuning

Press `Alt+Shift+W` in flight to open `Waterfall TAA Fix v1.2`. The window stays disabled as a `MonoBehaviour` while closed, so `OnGUI` costs zero milliseconds during normal play. When open, it reports live TAA detection status, active Waterfall, engine-core, and distortion renderer counts, assigned isolation layer, vessel and scenery depth draw counts, and culled draw counts. Every mode switch and boolean flag applies immediately, and `Save Config` writes the current state back to `WaterfallTaaFix.cfg`. `Refresh Cache` rebuilds the vessel, plume, and scenery caches on demand.

## Architecture and performance

<details>
<summary>Source module map and zero-allocation design notes</summary>

| File | Responsibility |
|---|---|
| `src/WaterfallTaaFixBootstrap.cs` | `[KSPAddon(Instantly, true)]` entry point that applies Harmony patches under ID `Agent.WaterfallTaaFix` and hooks `onLevelWasLoadedGUIReady` and `ModuleManagerPostLoad`. |
| `src/TufxWaterfallReflection.cs` | One-time reflection discovery that compiles `System.Linq.Expressions` delegates for zero-GC field and property reads on TUFX and Waterfall types. |
| `src/Patches/TufxTaaPatches.cs` | Harmony postfixes on `TemporalAntialiasing.ConfigureJitteredProjectionMatrix`, `ConfigureStereoJitteredProjectionMatrices`, `Render`, and `PostProcessLayer.OnPostRender`, plus a prefix on `PostProcessLayer.OnDisable`. |
| `src/WaterfallPostTaaRenderer.cs` | Singleton pipeline controller holding renderer and material metadata caches, layer isolation state, PQS traversal stack, and command buffer recording. |
| `src/WaterfallTaaFixFlightController.cs` | Flight scene monitor subscribing to 16 `GameEvents` for vessel, part, stage, camera, SOI, and KSC building changes, with two delayed settle ticks at 4 and 35 frames to pick up runtime mesh bakers such as BestPartIsNoPart. |
| `src/WaterfallTaaFixWindow.cs` | Isolated IMGUI window toggled by `Alt+Shift+W`. |
| `src/WaterfallTaaFixSettings.cs` | Loads `WATERFALL_TAA_FIX` from `GameDatabase` or disk and serializes updates back to `WaterfallTaaFix.cfg`. |

**Steady-state cost.** All renderer lists, material lookup caches, and the 512-element PQS traversal stack allocate once. Single-submesh parts read `r.sharedMaterial` without allocating arrays. Frustum AABB and camera-forward depth culling skip every scenery object and terrain quad beyond `maxPlumeDepth + SceneryDepthMarginMeters`. That drops scenery and terrain depth draws to zero in orbit.

</details>

## Compatibility

- **Renderers.** Tested with Stock Forward rendering, Forward MSAA, and Blackrack's Deferred renderer. VR stereo cameras fall back to `JitterTransparents` automatically.
- **Plume and part mods.** Works with Stock, ReStock, CryoEngines, Near Future, ProceduralParts, ProceduralFairings, B9PartSwitch, and BestPartIsNoPart runtime-baked clusters.
- **Scenery mods.** Recognizes stock KSC buildings, destructible facilities, KerbalKonstructs `PQSCity2` structures, RSS-Airports, and RSS-FictionalKSC.
- **Missing optional mods.** If either TUFX or Waterfall is absent, `TufxWaterfallReflection` skips binding and the plugin remains idle without logging errors.

## Installation

1. Install [HarmonyKSP](https://github.com/KSPModdingLibs/HarmonyKSP) so `GameData/000_Harmony/0Harmony.dll` is present.
2. Download the latest release archive from [GitHub Releases](https://github.com/rafonium/WaterfallTaaFix/releases).
3. Extract `WaterfallTaaFix` into your KSP `GameData` folder so the layout matches the tree below.

```text
GameData/
└── WaterfallTaaFix/
    ├── Plugins/
    │   └── WaterfallTaaFix.dll
    ├── WaterfallTaaFix.cfg
    └── WaterfallTaaFix.version
```

## Building from source

The project targets `.NET Framework 4.7.2` with `Private=false` on every KSP and Harmony reference so no game assemblies copy into output folders.

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build WaterfallTaaFix -Configuration Release
```

Standalone builds with `dotnet build src/WaterfallTaaFix.csproj -c Release` require KSP 1.12.5 managed assemblies `Assembly-CSharp.dll`, `UnityEngine.dll`, `UnityEngine.CoreModule.dll`, and `0Harmony.dll` wired into your reference paths.

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
