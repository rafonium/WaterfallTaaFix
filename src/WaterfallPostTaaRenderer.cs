using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Upgradeables;

namespace WaterfallTaaFix
{
    internal sealed class WaterfallPostTaaRenderer
    {
        private struct SavedLayerEntry
        {
            public GameObject GameObject;
            public int OriginalLayer;
        }

        private struct WaterfallDrawEntry : IComparable<WaterfallDrawEntry>
        {
            public Renderer Renderer;
            public Material Material;
            public int SubmeshIndex;
            public int RenderQueue;
            public int OrderIndex;

            public int CompareTo(WaterfallDrawEntry other)
            {
                int cmp = RenderQueue.CompareTo(other.RenderQueue);
                return cmp != 0 ? cmp : OrderIndex.CompareTo(other.OrderIndex);
            }
        }

        private struct OpaqueDepthDraw
        {
            public Renderer Renderer;
            public GameObject GameObject;
            public int SubmeshIndex;
            public bool IsSkinned;
        }

        private struct EngineCoreEntry
        {
            public Renderer Renderer;
            public GameObject GameObject;
            public int TintPropertyId;
        }

        private struct WaterfallRendererMeta
        {
            public GameObject GameObject;
            public int SubMeshCount;
        }

        private struct MaterialFlags
        {
            public bool IsDistortion;
        }

        public static readonly WaterfallPostTaaRenderer Instance = new WaterfallPostTaaRenderer();

        private static readonly int DepthRtId = Shader.PropertyToID("_WaterfallTaaFixDepthRT");
        private static readonly int GrabRtId = Shader.PropertyToID("_WaterfallTaaFixGrabRT");
        private static readonly int GrabTextureId = Shader.PropertyToID("_GrabTexture");
        private static readonly int GrabTextureTexelSizeId = Shader.PropertyToID("_GrabTexture_TexelSize");
        private static readonly int BackgroundTextureId = Shader.PropertyToID("_BackgroundTexture");
        private static readonly int BackgroundTextureTexelSizeId = Shader.PropertyToID("_BackgroundTexture_TexelSize");
        private static readonly int CullPropertyId = Shader.PropertyToID("_Cull");
        private static readonly int ZWritePropertyId = Shader.PropertyToID("_ZWrite");
        private static readonly int ZTestPropertyId = Shader.PropertyToID("_ZTest");
        private static readonly int ZBiasPropertyId = Shader.PropertyToID("_ZBias");
        private static readonly int ColorPropertyId = Shader.PropertyToID("_Color");
        private static readonly int TintColorPropertyId = Shader.PropertyToID("_TintColor");

        private static readonly int[] FallbackLayers = { 7, 6, 3 };

        // Event-driven vessel caches (rebuilt only on vessel/part change; zero per-frame polling)
        private readonly List<PartModule> cachedWaterfallModules = new List<PartModule>(64);
        private readonly List<OpaqueDepthDraw> cachedOpaqueBackCullDraws = new List<OpaqueDepthDraw>(512);
        private readonly List<OpaqueDepthDraw> cachedOpaqueDoubleSidedDraws = new List<OpaqueDepthDraw>(64);
        private readonly List<EngineCoreEntry> cachedEngineCoreRenderers = new List<EngineCoreEntry>(32);

        // Event-driven static scenery caches (KSC Launchpad, flame trench, buildings, PQSCity/PQSCity2, KK statics)
        private readonly List<OpaqueDepthDraw> cachedSceneryBackCullDraws = new List<OpaqueDepthDraw>(512);
        private readonly List<OpaqueDepthDraw> cachedSceneryDoubleSidedDraws = new List<OpaqueDepthDraw>(64);

        // One-time metadata caches (eliminates per-frame GetComponent / HasProperty calls)
        private readonly Dictionary<Renderer, WaterfallRendererMeta> rendererMetaCache = new Dictionary<Renderer, WaterfallRendererMeta>(128);
        private readonly Dictionary<Material, MaterialFlags> materialFlagsCache = new Dictionary<Material, MaterialFlags>(128);

        // Pre-allocated zero-GC scratch containers
        private readonly List<Renderer> scratchPartRenderers = new List<Renderer>(64);
        private readonly List<MeshRenderer> scratchSceneryRenderers = new List<MeshRenderer>(128);
        private readonly List<Material> scratchMaterials = new List<Material>(8);
        private readonly HashSet<string> scratchColorChangerNames = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<Renderer> scratchScenerySeen = new HashSet<Renderer>();
        private readonly PQ[] pqTraversalStack = new PQ[512];
        private readonly Plane[] frustumPlanes = new Plane[6];
        private readonly List<SavedLayerEntry> isolatedRenderers = new List<SavedLayerEntry>(128);
        private readonly HashSet<Renderer> isolatedRendererSet = new HashSet<Renderer>();
        private readonly List<WaterfallDrawEntry> regularDrawList = new List<WaterfallDrawEntry>(128);
        private readonly List<WaterfallDrawEntry> distortionDrawList = new List<WaterfallDrawEntry>(32);
        private MaterialPropertyBlock scratchMpb;

        private Material depthMaterialBackCull;
        private Material depthMaterialDoubleSided;

        private Camera isolatedCamera;
        private bool isolatedCameraHadLayerBit;
        private int resolvedIsolatedLayer = -1;

        private bool vesselCacheDirty = true;
        private bool sceneryCacheDirty = true;
        private int lastLoadedVesselCount = -1;
        private int lastLoadedPartCount = -1;
        private CelestialBody lastSceneryBody;
        private SpaceCenter lastSpaceCenter;

        // Live telemetry for the optional diagnostic window
        public int CachedEngineCoreCount => cachedEngineCoreRenderers.Count;
        public int CachedVesselDepthCount => cachedOpaqueBackCullDraws.Count + cachedOpaqueDoubleSidedDraws.Count;
        public int LastFrameWaterfallDrawCount { get; private set; }
        public int LastFrameEngineCoreDrawCount { get; private set; }
        public int LastFrameDistortionDrawCount { get; private set; }
        public int LastFrameDepthDrawCount { get; private set; }
        public int LastFrameSceneryDepthDrawCount { get; private set; }
        public int LastFrameDepthCulledCount { get; private set; }
        public int LastFrameTaaFrameNumber { get; private set; }
        public string LastFrameStatus { get; private set; } = "Idle";
        public int ResolvedIsolatedLayer => EnsureIsolatedLayer();

        private bool loggedFirstPostTaaFrame;
        private bool loggedFirstJitterFrame;

        public void MarkCacheDirty()
        {
            vesselCacheDirty = true;
        }

        public void MarkSceneryCacheDirty()
        {
            sceneryCacheDirty = true;
        }

        public void MarkAllCachesDirty()
        {
            vesselCacheDirty = true;
            sceneryCacheDirty = true;
        }

        public void ResetAllState()
        {
            RestoreIsolatedRenderers(null);
            cachedWaterfallModules.Clear();
            cachedOpaqueBackCullDraws.Clear();
            cachedOpaqueDoubleSidedDraws.Clear();
            cachedEngineCoreRenderers.Clear();
            cachedSceneryBackCullDraws.Clear();
            cachedSceneryDoubleSidedDraws.Clear();
            rendererMetaCache.Clear();
            materialFlagsCache.Clear();
            regularDrawList.Clear();
            distortionDrawList.Clear();
            scratchPartRenderers.Clear();
            scratchSceneryRenderers.Clear();
            scratchMaterials.Clear();
            scratchColorChangerNames.Clear();
            scratchScenerySeen.Clear();
            vesselCacheDirty = true;
            sceneryCacheDirty = true;
            lastLoadedVesselCount = -1;
            lastLoadedPartCount = -1;
            lastSceneryBody = null;
            lastSpaceCenter = null;
            LastFrameWaterfallDrawCount = 0;
            LastFrameEngineCoreDrawCount = 0;
            LastFrameDistortionDrawCount = 0;
            LastFrameDepthDrawCount = 0;
            LastFrameSceneryDepthDrawCount = 0;
            LastFrameDepthCulledCount = 0;
            LastFrameStatus = "Idle";
        }

        public void DestroyMaterials()
        {
            if (depthMaterialBackCull != null)
            {
                UnityEngine.Object.Destroy(depthMaterialBackCull);
                depthMaterialBackCull = null;
            }
            if (depthMaterialDoubleSided != null)
            {
                UnityEngine.Object.Destroy(depthMaterialDoubleSided);
                depthMaterialDoubleSided = null;
            }
        }

        public void OnConfigureJitteredProjectionMatrix(object contextObj)
        {
            if (!TufxWaterfallReflection.IsReady || contextObj == null)
            {
                return;
            }

            if (WaterfallTaaFixSettings.Mode != FixMode.JitterTransparents)
            {
                return;
            }

            Camera cam = TufxWaterfallReflection.GetContextCamera(contextObj);
            if (!IsTargetFlightCamera(cam))
            {
                return;
            }

            cam.useJitteredProjectionMatrixForTransparentRendering = true;
            LastFrameTaaFrameNumber = Time.frameCount;
            LastFrameStatus = "JitterTransparents active";

            if (WaterfallTaaFixSettings.DebugLogging && !loggedFirstJitterFrame)
            {
                loggedFirstJitterFrame = true;
                Debug.Log($"[WaterfallTaaFix] Enabled useJitteredProjectionMatrixForTransparentRendering on camera '{cam.name}'.");
            }
        }

        public void OnAfterTemporalAntialiasingRender(object contextObj)
        {
            if (!TufxWaterfallReflection.IsReady || contextObj == null)
            {
                return;
            }

            Camera cam = TufxWaterfallReflection.GetContextCamera(contextObj);
            if (!IsTargetFlightCamera(cam))
            {
                return;
            }

            LastFrameTaaFrameNumber = Time.frameCount;

            if (WaterfallTaaFixSettings.Mode != FixMode.PostTAA)
            {
                if (isolatedRenderers.Count > 0)
                {
                    RestoreIsolatedRenderers(null);
                }
                if (WaterfallTaaFixSettings.Mode == FixMode.Off)
                {
                    LastFrameStatus = "Off (stock TUFX TAA)";
                }
                LastFrameWaterfallDrawCount = 0;
                LastFrameEngineCoreDrawCount = 0;
                LastFrameDistortionDrawCount = 0;
                LastFrameDepthDrawCount = 0;
                LastFrameSceneryDepthDrawCount = 0;
                LastFrameDepthCulledCount = 0;
                return;
            }

            if (TufxWaterfallReflection.GetContextStereoActive(contextObj))
            {
                if (isolatedRenderers.Count > 0)
                {
                    RestoreIsolatedRenderers(null);
                }
                cam.useJitteredProjectionMatrixForTransparentRendering = true;
                LastFrameStatus = "VR fallback (JitterTransparents)";
                return;
            }

            if (isolatedRenderers.Count > 0)
            {
                RestoreIsolatedRenderers(null);
            }

            try
            {
                CommandBuffer cmd = TufxWaterfallReflection.GetContextCommand(contextObj);
                if (cmd == null)
                {
                    LastFrameStatus = "No CommandBuffer";
                    return;
                }

                int width = TufxWaterfallReflection.GetContextWidth(contextObj);
                int height = TufxWaterfallReflection.GetContextHeight(contextObj);
                if (width <= 0 || height <= 0)
                {
                    LastFrameStatus = "Invalid viewport";
                    return;
                }

                RefreshVesselCacheIfNeeded();

                int engineCoreCount;
                CollectActiveWaterfallDrawEntries(out engineCoreCount);
                if (regularDrawList.Count == 0 && distortionDrawList.Count == 0)
                {
                    isolatedRendererSet.Clear();
                    LastFrameWaterfallDrawCount = 0;
                    LastFrameEngineCoreDrawCount = 0;
                    LastFrameDistortionDrawCount = 0;
                    LastFrameDepthDrawCount = 0;
                    LastFrameSceneryDepthDrawCount = 0;
                    LastFrameDepthCulledCount = 0;
                    LastFrameStatus = "PostTAA standby (no active plumes)";
                    return;
                }

                int layer = EnsureIsolatedLayer();
                if (layer < 0)
                {
                    isolatedRendererSet.Clear();
                    LastFrameStatus = "No free layer available";
                    return;
                }

                IsolateActiveRenderers(cam, layer);

                RenderTargetIdentifier colorTarget = TufxWaterfallReflection.GetContextDestination(contextObj);
                RenderTextureFormat sourceFormat = TufxWaterfallReflection.GetContextSourceFormat(contextObj);

                bool useUnjitteredDepth = ShouldUseUnjitteredDepth(cam);
                if (useUnjitteredDepth)
                {
                    EnsureDepthMaterials();
                    if (depthMaterialBackCull == null)
                    {
                        useUnjitteredDepth = false;
                    }
                }

                bool includeScenery = useUnjitteredDepth && WaterfallTaaFixSettings.IncludeSceneryDepth;
                if (includeScenery)
                {
                    RefreshSceneryCacheIfNeeded();
                }

                Matrix4x4 viewMatrix = cam.worldToCameraMatrix;
                Matrix4x4 rawNonJittered = cam.nonJitteredProjectionMatrix;
                Matrix4x4 unjitteredProj = WaterfallTaaFixSettings.UseGpuProjectionMatrix
                    ? GL.GetGPUProjectionMatrix(rawNonJittered, true)
                    : rawNonJittered;
                Matrix4x4 restoreProj = WaterfallTaaFixSettings.UseGpuProjectionMatrix
                    ? GL.GetGPUProjectionMatrix(cam.projectionMatrix, true)
                    : cam.projectionMatrix;

                cmd.BeginSample("WaterfallTaaFix.PostTAA");

                RenderTargetIdentifier depthTarget;
                int vesselDepthDrawCount = 0;
                int sceneryDepthDrawCount = 0;
                int depthCulledCount = 0;

                if (useUnjitteredDepth)
                {
                    GeometryUtility.CalculateFrustumPlanes(rawNonJittered * viewMatrix, frustumPlanes);

                    cmd.GetTemporaryRT(DepthRtId, width, height, 24, FilterMode.Point, RenderTextureFormat.Depth, RenderTextureReadWrite.Linear);
                    cmd.SetRenderTarget(DepthRtId);
                    cmd.ClearRenderTarget(true, false, Color.black);
                    cmd.SetViewProjectionMatrices(viewMatrix, unjitteredProj);

                    Transform camTransform = cam.transform;
                    Vector3 camPos = camTransform.position;
                    Vector3 camFwd = camTransform.forward;

                    // Draw unjittered opaque vessel depth (and nearby scenery/launchpad/PQS terrain depth)
                    // batched by Cull Back first, then Cull Off to minimize GPU rasterizer state changes.
                    vesselDepthDrawCount = RecordOpaqueDepthList(cachedOpaqueBackCullDraws, depthMaterialBackCull, cmd, false, camPos, camFwd, float.MaxValue, ref depthCulledCount);

                    float maxSceneryDist = 0f;
                    if (includeScenery)
                    {
                        maxSceneryDist = ComputeMaxActivePlumeDepth(camPos, camFwd) + WaterfallTaaFixSettings.SceneryDepthMarginMeters;
                        sceneryDepthDrawCount += RecordOpaqueDepthList(cachedSceneryBackCullDraws, depthMaterialBackCull, cmd, true, camPos, camFwd, maxSceneryDist, ref depthCulledCount);
                        sceneryDepthDrawCount += RecordPqsTerrainDepthDraws(cmd, camPos, camFwd, maxSceneryDist, ref depthCulledCount);
                    }

                    vesselDepthDrawCount += RecordOpaqueDepthList(cachedOpaqueDoubleSidedDraws, depthMaterialDoubleSided, cmd, false, camPos, camFwd, float.MaxValue, ref depthCulledCount);

                    if (includeScenery)
                    {
                        sceneryDepthDrawCount += RecordOpaqueDepthList(cachedSceneryDoubleSidedDraws, depthMaterialDoubleSided, cmd, true, camPos, camFwd, maxSceneryDist, ref depthCulledCount);
                    }

                    depthTarget = new RenderTargetIdentifier(DepthRtId);
                }
                else
                {
                    depthTarget = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
                    cmd.SetViewProjectionMatrices(viewMatrix, unjitteredProj);
                }

                // Bind TAA-resolved color RT + unjittered hardware depth buffer (view/proj matrices already set above).
                // IMPORTANT (D3D11): NEVER bind DepthRtId as _CameraDepthTexture (SRV) while it is also bound as
                // the active depth-stencil target (DSV), or D3D11 will silently unbind the DSV and disable Z-testing!
                cmd.SetRenderTarget(colorTarget, depthTarget);

                SortIfNeeded(regularDrawList);
                for (int i = 0; i < regularDrawList.Count; i++)
                {
                    WaterfallDrawEntry entry = regularDrawList[i];
                    cmd.DrawRenderer(entry.Renderer, entry.Material, entry.SubmeshIndex, -1);
                }

                int drawnDistortionCount = 0;
                if (distortionDrawList.Count > 0
                    && WaterfallTaaFixSettings.RenderDistortion
                    && TufxWaterfallReflection.GetWaterfallEnableDistortion())
                {
                    SortIfNeeded(distortionDrawList);

                    cmd.GetTemporaryRT(GrabRtId, width, height, 0, FilterMode.Bilinear, sourceFormat, RenderTextureReadWrite.Default);
                    cmd.Blit(colorTarget, GrabRtId);
                    cmd.SetGlobalTexture(GrabTextureId, GrabRtId);
                    cmd.SetGlobalTexture(BackgroundTextureId, GrabRtId);

                    var texelSize = new Vector4(1f / width, 1f / height, width, height);
                    cmd.SetGlobalVector(GrabTextureTexelSizeId, texelSize);
                    cmd.SetGlobalVector(BackgroundTextureTexelSizeId, texelSize);

                    // Blit resets RT and projection matrices internally, so re-bind cleanly once
                    cmd.SetRenderTarget(colorTarget, depthTarget);
                    cmd.SetViewProjectionMatrices(viewMatrix, unjitteredProj);

                    for (int i = 0; i < distortionDrawList.Count; i++)
                    {
                        WaterfallDrawEntry entry = distortionDrawList[i];
                        cmd.DrawRenderer(entry.Renderer, entry.Material, entry.SubmeshIndex, -1);
                        drawnDistortionCount++;
                    }

                    cmd.ReleaseTemporaryRT(GrabRtId);
                }

                cmd.SetViewProjectionMatrices(viewMatrix, restoreProj);

                if (useUnjitteredDepth)
                {
                    cmd.ReleaseTemporaryRT(DepthRtId);
                }

                cmd.EndSample("WaterfallTaaFix.PostTAA");

                LastFrameWaterfallDrawCount = regularDrawList.Count - engineCoreCount;
                LastFrameEngineCoreDrawCount = engineCoreCount;
                LastFrameDistortionDrawCount = drawnDistortionCount;
                LastFrameDepthDrawCount = vesselDepthDrawCount;
                LastFrameSceneryDepthDrawCount = sceneryDepthDrawCount;
                LastFrameDepthCulledCount = depthCulledCount;
                LastFrameStatus = useUnjitteredDepth
                    ? (includeScenery ? "PostTAA active (Unjittered Vessel+Scenery)" : "PostTAA active (Unjittered Vessel)")
                    : "PostTAA active (CameraDepth)";

                if (WaterfallTaaFixSettings.DebugLogging && !loggedFirstPostTaaFrame)
                {
                    loggedFirstPostTaaFrame = true;
                    Debug.Log($"[WaterfallTaaFix] PostTAA active on '{cam.name}' ({width}x{height}, {sourceFormat}): " +
                              $"plumeDraws={LastFrameWaterfallDrawCount}, coreDraws={engineCoreCount}, distortDraws={drawnDistortionCount}, " +
                              $"vesselDepth={vesselDepthDrawCount}, sceneryDepth={sceneryDepthDrawCount} (culled={depthCulledCount}), layer={layer}.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Exception during PostTAA pass; restoring layers cleanly: {ex}");
                RestoreIsolatedRenderers(null);
                LastFrameStatus = "Error (fallback to stock)";
            }
        }

        public void RestoreIsolatedRenderers(Camera postRenderCamera)
        {
            if (isolatedCamera == null && isolatedRenderers.Count == 0)
            {
                return;
            }

            if (postRenderCamera != null && isolatedCamera != null && postRenderCamera != isolatedCamera)
            {
                return;
            }

            for (int i = 0; i < isolatedRenderers.Count; i++)
            {
                SavedLayerEntry entry = isolatedRenderers[i];
                if (entry.GameObject != null)
                {
                    entry.GameObject.layer = entry.OriginalLayer;
                }
            }

            isolatedRenderers.Clear();
            isolatedRendererSet.Clear();

            if (isolatedCamera != null && resolvedIsolatedLayer >= 0)
            {
                int bit = 1 << resolvedIsolatedLayer;
                if (isolatedCameraHadLayerBit)
                {
                    isolatedCamera.cullingMask |= bit;
                }
                else
                {
                    isolatedCamera.cullingMask &= ~bit;
                }
            }

            isolatedCamera = null;
            isolatedCameraHadLayerBit = false;
        }

        private bool IsTargetFlightCamera(Camera cam)
        {
            if (cam == null || !HighLogic.LoadedSceneIsFlight || MapView.MapIsEnabled)
            {
                return false;
            }

            CameraManager camMgr = CameraManager.Instance;
            if (camMgr != null && camMgr.currentCameraMode != CameraManager.CameraMode.Flight)
            {
                return false;
            }

            FlightCamera flightCam = FlightCamera.fetch;
            if (flightCam != null && flightCam.cameras != null && flightCam.cameras.Length > 0 && flightCam.cameras[0] != null)
            {
                return cam == flightCam.cameras[0];
            }

            return cam == Camera.main;
        }

        private static bool ShouldUseUnjitteredDepth(Camera cam)
        {
            if (WaterfallTaaFixSettings.DepthMode == DepthSourceMode.UnjitteredVessel)
            {
                return true;
            }

            if (cam.actualRenderingPath != RenderingPath.DeferredShading && QualitySettings.antiAliasing > 1)
            {
                return true;
            }

            return false;
        }

        private int EnsureIsolatedLayer()
        {
            if (resolvedIsolatedLayer >= 0)
            {
                return resolvedIsolatedLayer;
            }

            int preferred = WaterfallTaaFixSettings.PreferredIsolatedLayer;
            if (IsSafeUnusedLayer(preferred))
            {
                resolvedIsolatedLayer = preferred;
                return resolvedIsolatedLayer;
            }

            for (int i = 0; i < FallbackLayers.Length; i++)
            {
                if (IsSafeUnusedLayer(FallbackLayers[i]))
                {
                    resolvedIsolatedLayer = FallbackLayers[i];
                    return resolvedIsolatedLayer;
                }
            }

            Debug.LogError("[WaterfallTaaFix] Could not find an unused KSP layer (checked 7, 6, 3).");
            return -1;
        }

        private static bool IsSafeUnusedLayer(int layer)
        {
            if (layer < 3 || layer > 31)
            {
                return false;
            }

            return string.IsNullOrEmpty(LayerMask.LayerToName(layer));
        }

        private static bool IsSolidVesselLayer(int layer)
        {
            return layer == 0 || layer == 15 || layer == 16 || layer == 17 || layer == 19 || layer == 23 || layer == 26;
        }

        private static bool IsSolidSceneryLayer(int layer)
        {
            return layer == 15 || layer == 0;
        }

        private static bool IsEngineCoreShader(Shader shader)
        {
            if (shader == null)
            {
                return false;
            }

            string name = shader.name;
            return string.Equals(name, "KSP/Particles/Additive", StringComparison.Ordinal)
                || string.Equals(name, "KSP/Particles/Additive (Soft)", StringComparison.Ordinal)
                || string.Equals(name, "KSP/Particles/Additive (Self-Illuminated)", StringComparison.Ordinal)
                || string.Equals(name, "KSP/Alpha/Translucent Additive", StringComparison.Ordinal)
                || string.Equals(name, "KSP/Particles/Alpha Blended", StringComparison.Ordinal);
        }

        private static bool IsWaterfallShader(Shader shader)
        {
            return shader != null && shader.name.StartsWith("Waterfall/", StringComparison.Ordinal);
        }

        private static bool IsUnderWaterfallFx(Transform tf, Transform partRoot)
        {
            Transform cur = tf;
            while (cur != null && cur != partRoot)
            {
                if (cur.name.StartsWith("Waterfall_FX_", StringComparison.Ordinal))
                {
                    return true;
                }
                cur = cur.parent;
            }
            return false;
        }

        private void EnsureDepthMaterials()
        {
            if (depthMaterialBackCull != null && depthMaterialDoubleSided != null)
            {
                return;
            }

            Shader depthShader = Shader.Find("Hidden/Internal-Colored");
            bool isInternalColored = depthShader != null;

            if (depthShader == null)
            {
                depthShader = Shader.Find("Unlit/Color");
            }
            if (depthShader == null)
            {
                depthShader = Shader.Find("KSP/Diffuse");
            }

            if (depthShader == null)
            {
                Debug.LogError("[WaterfallTaaFix] Could not locate any opaque depth shader.");
                return;
            }

            depthMaterialBackCull = new Material(depthShader)
            {
                name = "WaterfallTaaFix_DepthBack",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 2000
            };

            depthMaterialDoubleSided = new Material(depthShader)
            {
                name = "WaterfallTaaFix_DepthDoubleSided",
                hideFlags = HideFlags.HideAndDontSave,
                renderQueue = 2000
            };

            if (isInternalColored)
            {
                ConfigureInternalColoredDepthMaterial(depthMaterialBackCull, CullMode.Back);
                ConfigureInternalColoredDepthMaterial(depthMaterialDoubleSided, CullMode.Off);
            }
            else if (depthMaterialBackCull.HasProperty(ColorPropertyId))
            {
                depthMaterialBackCull.SetColor(ColorPropertyId, Color.black);
                depthMaterialDoubleSided.SetColor(ColorPropertyId, Color.black);
            }
        }

        private static void ConfigureInternalColoredDepthMaterial(Material mat, CullMode cullMode)
        {
            mat.SetInt(ZWritePropertyId, 1);
            mat.SetInt(ZTestPropertyId, (int)CompareFunction.LessEqual);
            mat.SetInt(CullPropertyId, (int)cullMode);
            mat.SetInt(ZBiasPropertyId, 0);
            mat.SetColor(ColorPropertyId, Color.black);
        }

        private void RefreshVesselCacheIfNeeded()
        {
            List<Vessel> vessels = FlightGlobals.VesselsLoaded;
            int vesselCount = vessels != null ? vessels.Count : 0;
            int totalPartCount = 0;
            if (vessels != null)
            {
                for (int v = 0; v < vesselCount; v++)
                {
                    Vessel ves = vessels[v];
                    if (ves != null && ves.parts != null)
                    {
                        totalPartCount += ves.parts.Count;
                    }
                }
            }

            if (!vesselCacheDirty && vesselCount == lastLoadedVesselCount && totalPartCount == lastLoadedPartCount)
            {
                return;
            }

            vesselCacheDirty = false;
            lastLoadedVesselCount = vesselCount;
            lastLoadedPartCount = totalPartCount;

            cachedWaterfallModules.Clear();
            cachedOpaqueBackCullDraws.Clear();
            cachedOpaqueDoubleSidedDraws.Clear();
            cachedEngineCoreRenderers.Clear();
            rendererMetaCache.Clear();
            materialFlagsCache.Clear();

            if (vessels == null || vesselCount == 0)
            {
                return;
            }

            Type wfType = TufxWaterfallReflection.ModuleWaterfallFxType;

            for (int v = 0; v < vesselCount; v++)
            {
                Vessel vessel = vessels[v];
                if (vessel == null || vessel.parts == null)
                {
                    continue;
                }

                List<Part> parts = vessel.parts;
                for (int p = 0; p < parts.Count; p++)
                {
                    Part part = parts[p];
                    if (part == null)
                    {
                        continue;
                    }

                    bool partHasWaterfall = false;
                    bool partHasEngine = false;
                    scratchColorChangerNames.Clear();

                    PartModuleList modules = part.Modules;
                    if (modules != null)
                    {
                        for (int m = 0; m < modules.Count; m++)
                        {
                            PartModule mod = modules[m];
                            if (mod == null)
                            {
                                continue;
                            }

                            if (wfType.IsInstanceOfType(mod))
                            {
                                cachedWaterfallModules.Add(mod);
                                partHasWaterfall = true;
                            }
                            else if (mod is ModuleEngines)
                            {
                                partHasEngine = true;
                            }
                            else if (mod is ModuleColorChanger colorChanger && colorChanger.includedRenderers != null)
                            {
                                for (int i = 0; i < colorChanger.includedRenderers.Count; i++)
                                {
                                    string rName = colorChanger.includedRenderers[i];
                                    if (!string.IsNullOrEmpty(rName))
                                    {
                                        scratchColorChangerNames.Add(rName);
                                    }
                                }
                            }
                        }
                    }

                    Transform partTransform = part.transform;
                    bool scanEngineCore = partHasWaterfall || partHasEngine;

                    scratchPartRenderers.Clear();
                    part.GetComponentsInChildren(true, scratchPartRenderers);

                    for (int rIdx = 0; rIdx < scratchPartRenderers.Count; rIdx++)
                    {
                        Renderer r = scratchPartRenderers[rIdx];
                        if (r == null)
                        {
                            continue;
                        }

                        var smr = r as SkinnedMeshRenderer;
                        var mr = r as MeshRenderer;
                        if (smr == null && mr == null)
                        {
                            continue;
                        }

                        Mesh sharedMesh;
                        if (smr != null)
                        {
                            sharedMesh = smr.sharedMesh;
                        }
                        else
                        {
                            MeshFilter mf = mr.GetComponent<MeshFilter>();
                            sharedMesh = mf != null ? mf.sharedMesh : null;
                        }

                        if (sharedMesh == null)
                        {
                            continue;
                        }

                        int subMeshCount = sharedMesh.subMeshCount;
                        if (subMeshCount <= 0)
                        {
                            continue;
                        }

                        scratchMaterials.Clear();
                        r.GetSharedMaterials(scratchMaterials);
                        int matCount = scratchMaterials.Count;
                        if (matCount == 0)
                        {
                            continue;
                        }

                        GameObject go = r.gameObject;
                        int rLayer = go.layer;
                        bool isSolidPartLayer = IsSolidVesselLayer(rLayer);
                        int drawSubmeshes = Math.Min(subMeshCount, matCount);

                        bool addedCore = false;
                        for (int s = 0; s < drawSubmeshes; s++)
                        {
                            Material mat = scratchMaterials[s];
                            if (mat == null)
                            {
                                continue;
                            }

                            if (mat.renderQueue < 2450)
                            {
                                if (isSolidPartLayer)
                                {
                                    bool doubleSided = mat.HasProperty(CullPropertyId) && mat.GetInt(CullPropertyId) == 0;
                                    var draw = new OpaqueDepthDraw
                                    {
                                        Renderer = r,
                                        GameObject = go,
                                        SubmeshIndex = s,
                                        IsSkinned = smr != null
                                    };

                                    if (doubleSided)
                                    {
                                        cachedOpaqueDoubleSidedDraws.Add(draw);
                                    }
                                    else
                                    {
                                        cachedOpaqueBackCullDraws.Add(draw);
                                    }
                                }
                            }
                            else if (!addedCore && scanEngineCore)
                            {
                                // CryoEngines (e.g. cryoengine-fuji-1, cryoengine-allosaur-1, cryoengine-erebus-1)
                                // place EngineCore / STBEEngineCore on layer 1 (TransparentFX), while ReStock uses layer 0.
                                // Distinguish Waterfall FX cleanly via ancestor name ("Waterfall_FX_*") & shader prefix
                                // rather than rejecting layer 1.
                                if (!IsWaterfallShader(mat.shader) && !IsUnderWaterfallFx(go.transform, partTransform))
                                {
                                    bool isCoreMatch = IsEngineCoreShader(mat.shader)
                                        || (scratchColorChangerNames.Count > 0 && scratchColorChangerNames.Contains(go.name));
                                    if (isCoreMatch)
                                    {
                                        int tintPropId = 0;
                                        if (mat.HasProperty(TintColorPropertyId))
                                        {
                                            tintPropId = TintColorPropertyId;
                                        }
                                        else if (mat.HasProperty(ColorPropertyId))
                                        {
                                            tintPropId = ColorPropertyId;
                                        }

                                        cachedEngineCoreRenderers.Add(new EngineCoreEntry
                                        {
                                            Renderer = r,
                                            GameObject = go,
                                            TintPropertyId = tintPropId
                                        });
                                        addedCore = true;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            scratchPartRenderers.Clear();
            scratchMaterials.Clear();
            scratchColorChangerNames.Clear();
        }

        private void RefreshSceneryCacheIfNeeded()
        {
            CelestialBody body = FlightGlobals.currentMainBody;
            SpaceCenter spaceCenter = SpaceCenter.Instance;

            if (!sceneryCacheDirty && body == lastSceneryBody && spaceCenter == lastSpaceCenter)
            {
                return;
            }

            sceneryCacheDirty = false;
            lastSceneryBody = body;
            lastSpaceCenter = spaceCenter;

            cachedSceneryBackCullDraws.Clear();
            cachedSceneryDoubleSidedDraws.Clear();
            scratchScenerySeen.Clear();

            // 1. Body PQSSurfaceObjects (KSC PQSCity, RSS-Airports, RSS-FictionalKSC, Desert/Woomerang, monoliths)
            if (body != null && body.pqsSurfaceObjects != null)
            {
                PQSSurfaceObject[] surfaceObjects = body.pqsSurfaceObjects;
                for (int i = 0; i < surfaceObjects.Length; i++)
                {
                    if (surfaceObjects[i] != null)
                    {
                        AddSceneryHierarchy(surfaceObjects[i].transform);
                    }
                }
            }

            // 2. Active SpaceCenter (LaunchPad, flame trench, crawlerway, buildings)
            if (spaceCenter != null)
            {
                AddSceneryHierarchy(spaceCenter.transform);
            }

            // 3. UpgradeableFacility, DestructibleBuilding, SpaceCenterBuilding, and any other PQSSurfaceObject
            //    (also catches KerbalKonstructs PQSCity2 statics and separately-parented KSC facilities).
            //    Runs ONLY once per scene load / SOI change / KSC upgrade (never per frame).
            AddSceneryComponents(UnityEngine.Object.FindObjectsOfType<UpgradeableFacility>());
            AddSceneryComponents(UnityEngine.Object.FindObjectsOfType<DestructibleBuilding>());
            AddSceneryComponents(UnityEngine.Object.FindObjectsOfType<SpaceCenterBuilding>());
            AddSceneryComponents(UnityEngine.Object.FindObjectsOfType<PQSSurfaceObject>());

            scratchScenerySeen.Clear();
            scratchSceneryRenderers.Clear();
            scratchMaterials.Clear();
        }

        private void AddSceneryComponents<T>(T[] components) where T : Component
        {
            if (components == null)
            {
                return;
            }

            for (int i = 0; i < components.Length; i++)
            {
                T comp = components[i];
                if (comp != null)
                {
                    AddSceneryHierarchy(comp.transform);
                }
            }
        }

        private void AddSceneryHierarchy(Transform root)
        {
            if (root == null)
            {
                return;
            }

            scratchSceneryRenderers.Clear();
            root.GetComponentsInChildren(true, scratchSceneryRenderers);

            for (int i = 0; i < scratchSceneryRenderers.Count; i++)
            {
                MeshRenderer mr = scratchSceneryRenderers[i];
                if (mr == null || !scratchScenerySeen.Add(mr))
                {
                    continue;
                }

                GameObject go = mr.gameObject;
                if (!IsSolidSceneryLayer(go.layer))
                {
                    continue;
                }

                // Skip PQS terrain quads (walked dynamically) and vessel parts (already in vessel cache)
                if (go.GetComponent<PQ>() != null || mr.GetComponentInParent<Part>() != null)
                {
                    continue;
                }

                MeshFilter mf = go.GetComponent<MeshFilter>();
                Mesh sharedMesh = mf != null ? mf.sharedMesh : null;
                if (sharedMesh == null || sharedMesh.subMeshCount <= 0)
                {
                    continue;
                }

                // Guard against synthetic fullscreen/infinite-bounds meshes (e.g. Scatterer/EVE helpers)
                Bounds meshBounds = sharedMesh.bounds;
                Vector3 ext = meshBounds.extents;
                if (float.IsInfinity(ext.x) || float.IsInfinity(ext.y) || float.IsInfinity(ext.z)
                    || float.IsNaN(ext.x) || ext.sqrMagnitude > 1e10f)
                {
                    continue;
                }

                scratchMaterials.Clear();
                mr.GetSharedMaterials(scratchMaterials);
                int matCount = scratchMaterials.Count;
                if (matCount == 0)
                {
                    continue;
                }

                int drawSubmeshes = Math.Min(sharedMesh.subMeshCount, matCount);
                for (int s = 0; s < drawSubmeshes; s++)
                {
                    Material mat = scratchMaterials[s];
                    if (mat == null || mat.renderQueue >= 2450)
                    {
                        continue;
                    }

                    bool doubleSided = mat.HasProperty(CullPropertyId) && mat.GetInt(CullPropertyId) == 0;
                    var draw = new OpaqueDepthDraw
                    {
                        Renderer = mr,
                        GameObject = go,
                        SubmeshIndex = s,
                        IsSkinned = false
                    };

                    if (doubleSided)
                    {
                        cachedSceneryDoubleSidedDraws.Add(draw);
                    }
                    else
                    {
                        cachedSceneryBackCullDraws.Add(draw);
                    }
                }
            }
        }

        private void CollectActiveWaterfallDrawEntries(out int engineCoreDrawCount)
        {
            regularDrawList.Clear();
            distortionDrawList.Clear();
            isolatedRendererSet.Clear();
            engineCoreDrawCount = 0;

            int order = 0;
            bool canReadActiveFx = TufxWaterfallReflection.GetWaterfallActiveEffects != null
                                   && TufxWaterfallReflection.GetEffectRenderers != null;

            for (int i = 0; i < cachedWaterfallModules.Count; i++)
            {
                PartModule mod = cachedWaterfallModules[i];
                if (mod == null || !mod.enabled || !mod.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (canReadActiveFx)
                {
                    IList activeEffects = TufxWaterfallReflection.GetWaterfallActiveEffects(mod);
                    if (activeEffects != null)
                    {
                        for (int e = 0; e < activeEffects.Count; e++)
                        {
                            object fx = activeEffects[e];
                            if (fx == null)
                            {
                                continue;
                            }

                            List<Renderer> effectRenderers = TufxWaterfallReflection.GetEffectRenderers(fx);
                            if (effectRenderers == null)
                            {
                                continue;
                            }

                            for (int rIdx = 0; rIdx < effectRenderers.Count; rIdx++)
                            {
                                AddActiveWaterfallRenderer(effectRenderers[rIdx], ref order);
                            }
                        }
                    }
                }
                else if (TufxWaterfallReflection.GetWaterfallRenderers != null)
                {
                    Renderer[] renderers = TufxWaterfallReflection.GetWaterfallRenderers(mod);
                    if (renderers == null)
                    {
                        continue;
                    }

                    for (int rIdx = 0; rIdx < renderers.Length; rIdx++)
                    {
                        AddActiveWaterfallRenderer(renderers[rIdx], ref order);
                    }
                }
            }

            if (WaterfallTaaFixSettings.IncludeEngineCoreRenderers && cachedEngineCoreRenderers.Count > 0)
            {
                bool hasWaterfallPlumes = regularDrawList.Count > 0 || distortionDrawList.Count > 0;
                int beforeCount = regularDrawList.Count;

                for (int i = 0; i < cachedEngineCoreRenderers.Count; i++)
                {
                    EngineCoreEntry core = cachedEngineCoreRenderers[i];
                    Renderer r = core.Renderer;
                    if (r == null || !r.enabled || core.GameObject == null || !core.GameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    // Preserve zero-cost standby when engines are completely shut off
                    if (!hasWaterfallPlumes && !IsEngineCoreVisible(core))
                    {
                        continue;
                    }

                    AddActiveWaterfallRenderer(r, ref order);
                }

                engineCoreDrawCount = regularDrawList.Count - beforeCount;
            }
        }

        private bool IsEngineCoreVisible(EngineCoreEntry core)
        {
            if (core.TintPropertyId == 0)
            {
                return false;
            }

            Renderer r = core.Renderer;
            if (scratchMpb == null)
            {
                scratchMpb = new MaterialPropertyBlock();
            }
            r.GetPropertyBlock(scratchMpb);
            if (!scratchMpb.isEmpty)
            {
                // Stock ModuleColorChanger and BPNP ClusterModuleAdapters drive _TintColor via MaterialPropertyBlock
                Color mpbColor = scratchMpb.GetColor(core.TintPropertyId);
                float mpbIntensity = Mathf.Max(mpbColor.r, Mathf.Max(mpbColor.g, mpbColor.b)) * mpbColor.a;
                if (mpbIntensity > 0.002f)
                {
                    return true;
                }
                return false;
            }

            Material mat = r.sharedMaterial;
            if (mat == null)
            {
                return false;
            }

            Color c = mat.GetColor(core.TintPropertyId);
            float intensity = Mathf.Max(c.r, Mathf.Max(c.g, c.b)) * c.a;
            return intensity > 0.002f;
        }

        private void AddActiveWaterfallRenderer(Renderer r, ref int order)
        {
            if (r == null || !r.enabled)
            {
                return;
            }

            WaterfallRendererMeta meta = GetOrCacheRendererMeta(r);
            if (meta.GameObject == null || !meta.GameObject.activeInHierarchy)
            {
                return;
            }

            if (!isolatedRendererSet.Add(r))
            {
                return;
            }

            if (meta.SubMeshCount == 1)
            {
                // Zero-allocation fast path for 99.9% of Waterfall / EngineCore renderers
                Material mat = r.sharedMaterial;
                if (mat == null)
                {
                    return;
                }

                EnqueueWaterfallDraw(r, mat, 0, ref order);
                return;
            }

            scratchMaterials.Clear();
            r.GetSharedMaterials(scratchMaterials);
            int drawCount = Math.Min(meta.SubMeshCount, scratchMaterials.Count);
            for (int s = 0; s < drawCount; s++)
            {
                Material mat = scratchMaterials[s];
                if (mat != null)
                {
                    EnqueueWaterfallDraw(r, mat, s, ref order);
                }
            }
        }

        private void EnqueueWaterfallDraw(Renderer r, Material mat, int submeshIndex, ref int order)
        {
            MaterialFlags flags = GetOrCacheMaterialFlags(mat);

            var entry = new WaterfallDrawEntry
            {
                Renderer = r,
                Material = mat,
                SubmeshIndex = submeshIndex,
                RenderQueue = mat.renderQueue,
                OrderIndex = order++
            };

            if (flags.IsDistortion)
            {
                distortionDrawList.Add(entry);
            }
            else
            {
                regularDrawList.Add(entry);
            }
        }

        private WaterfallRendererMeta GetOrCacheRendererMeta(Renderer r)
        {
            if (rendererMetaCache.TryGetValue(r, out WaterfallRendererMeta meta))
            {
                return meta;
            }

            int subMeshCount = 1;
            if (r is SkinnedMeshRenderer smr)
            {
                if (smr.sharedMesh != null && smr.sharedMesh.subMeshCount > 1)
                {
                    subMeshCount = smr.sharedMesh.subMeshCount;
                }
            }
            else if (r is MeshRenderer)
            {
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null && mf.sharedMesh.subMeshCount > 1)
                {
                    subMeshCount = mf.sharedMesh.subMeshCount;
                }
            }

            meta = new WaterfallRendererMeta
            {
                GameObject = r.gameObject,
                SubMeshCount = subMeshCount
            };
            rendererMetaCache[r] = meta;
            return meta;
        }

        private MaterialFlags GetOrCacheMaterialFlags(Material mat)
        {
            if (materialFlagsCache.TryGetValue(mat, out MaterialFlags flags))
            {
                return flags;
            }

            flags = new MaterialFlags
            {
                IsDistortion = mat.HasProperty(TufxWaterfallReflection.StrengthPropertyId)
            };
            materialFlagsCache[mat] = flags;
            return flags;
        }

        private void IsolateActiveRenderers(Camera cam, int targetLayer)
        {
            isolatedRenderers.Clear();

            foreach (Renderer r in isolatedRendererSet)
            {
                if (r == null)
                {
                    continue;
                }

                GameObject go = GetOrCacheRendererMeta(r).GameObject;
                if (go == null)
                {
                    continue;
                }

                isolatedRenderers.Add(new SavedLayerEntry
                {
                    GameObject = go,
                    OriginalLayer = go.layer
                });
                go.layer = targetLayer;
            }

            int bit = 1 << targetLayer;
            isolatedCamera = cam;
            isolatedCameraHadLayerBit = (cam.cullingMask & bit) != 0;
            cam.cullingMask &= ~bit;
        }

        private float ComputeMaxActivePlumeDepth(Vector3 camPos, Vector3 camFwd)
        {
            float absX = Mathf.Abs(camFwd.x);
            float absY = Mathf.Abs(camFwd.y);
            float absZ = Mathf.Abs(camFwd.z);
            float maxDepth = 50f;

            for (int i = 0; i < regularDrawList.Count; i++)
            {
                Bounds b = regularDrawList[i].Renderer.bounds;
                Vector3 c = b.center - camPos;
                Vector3 e = b.extents;
                float d = (c.x * camFwd.x + c.y * camFwd.y + c.z * camFwd.z)
                        + (absX * e.x + absY * e.y + absZ * e.z);
                if (d > maxDepth)
                {
                    maxDepth = d;
                }
            }

            for (int i = 0; i < distortionDrawList.Count; i++)
            {
                Bounds b = distortionDrawList[i].Renderer.bounds;
                Vector3 c = b.center - camPos;
                Vector3 e = b.extents;
                float d = (c.x * camFwd.x + c.y * camFwd.y + c.z * camFwd.z)
                        + (absX * e.x + absY * e.y + absZ * e.z);
                if (d > maxDepth)
                {
                    maxDepth = d;
                }
            }

            return maxDepth;
        }

        private int RecordOpaqueDepthList(
            List<OpaqueDepthDraw> list,
            Material depthMat,
            CommandBuffer cmd,
            bool useMaxDepthCull,
            Vector3 camPos,
            Vector3 camFwd,
            float maxOccluderDepth,
            ref int culledCount)
        {
            int drawCount = 0;
            float absX = Mathf.Abs(camFwd.x);
            float absY = Mathf.Abs(camFwd.y);
            float absZ = Mathf.Abs(camFwd.z);

            for (int i = 0; i < list.Count; i++)
            {
                OpaqueDepthDraw entry = list[i];
                Renderer r = entry.Renderer;
                if (r == null || !r.enabled || !entry.GameObject.activeInHierarchy)
                {
                    continue;
                }

                Bounds b = r.bounds;
                if (entry.IsSkinned)
                {
                    // Guard against tight SkinnedMeshRenderer bounds during engine gimballing
                    b.Expand(1.0f);
                }

                if (useMaxDepthCull)
                {
                    Vector3 c = b.center - camPos;
                    Vector3 e = b.extents;
                    float minDepth = (c.x * camFwd.x + c.y * camFwd.y + c.z * camFwd.z)
                                   - (absX * e.x + absY * e.y + absZ * e.z);
                    if (minDepth > maxOccluderDepth)
                    {
                        culledCount++;
                        continue;
                    }
                }

                if (!GeometryUtility.TestPlanesAABB(frustumPlanes, b))
                {
                    culledCount++;
                    continue;
                }

                cmd.DrawRenderer(r, depthMat, entry.SubmeshIndex, 0);
                drawCount++;
            }

            return drawCount;
        }

        private int RecordPqsTerrainDepthDraws(CommandBuffer cmd, Vector3 camPos, Vector3 camFwd, float maxOccluderDepth, ref int culledCount)
        {
            CelestialBody body = FlightGlobals.currentMainBody;
            if (body == null)
            {
                return 0;
            }

            PQS pqs = body.pqsController;
            if (pqs == null || !pqs.isActive)
            {
                return 0;
            }

            int drawCount = RecordPqsSphereQuads(pqs, cmd, camPos, camFwd, maxOccluderDepth, ref culledCount);

            PQS[] childSpheres = pqs.ChildSpheres;
            if (childSpheres != null)
            {
                for (int i = 0; i < childSpheres.Length; i++)
                {
                    PQS child = childSpheres[i];
                    if (child != null && child.isActive)
                    {
                        drawCount += RecordPqsSphereQuads(child, cmd, camPos, camFwd, maxOccluderDepth, ref culledCount);
                    }
                }
            }

            return drawCount;
        }

        private int RecordPqsSphereQuads(PQS sphere, CommandBuffer cmd, Vector3 camPos, Vector3 camFwd, float maxOccluderDepth, ref int culledCount)
        {
            PQ[] rootQuads = sphere.quads;
            if (rootQuads == null || rootQuads.Length == 0)
            {
                return 0;
            }

            int stackTop = 0;
            for (int i = 0; i < rootQuads.Length; i++)
            {
                PQ q = rootQuads[i];
                if (q != null && stackTop < pqTraversalStack.Length)
                {
                    pqTraversalStack[stackTop++] = q;
                }
            }

            int drawCount = 0;
            float absX = Mathf.Abs(camFwd.x);
            float absY = Mathf.Abs(camFwd.y);
            float absZ = Mathf.Abs(camFwd.z);

            while (stackTop > 0)
            {
                PQ q = pqTraversalStack[--stackTop];
                if (q == null || !q.isActive || !q.isBuilt)
                {
                    continue;
                }

                if (q.isSubdivided)
                {
                    PQ[] subs = q.subNodes;
                    if (subs != null)
                    {
                        for (int s = 0; s < subs.Length; s++)
                        {
                            PQ sub = subs[s];
                            if (sub != null && stackTop < pqTraversalStack.Length)
                            {
                                pqTraversalStack[stackTop++] = sub;
                            }
                        }
                    }
                    continue;
                }

                if (!q.isVisible)
                {
                    continue;
                }

                MeshRenderer mr = q.meshRenderer;
                if (mr == null || !mr.enabled)
                {
                    continue;
                }

                Bounds b = mr.bounds;
                Vector3 c = b.center - camPos;
                Vector3 e = b.extents;
                float minDepth = (c.x * camFwd.x + c.y * camFwd.y + c.z * camFwd.z)
                               - (absX * e.x + absY * e.y + absZ * e.z);
                if (minDepth > maxOccluderDepth)
                {
                    culledCount++;
                    continue;
                }

                if (!GeometryUtility.TestPlanesAABB(frustumPlanes, b))
                {
                    culledCount++;
                    continue;
                }

                cmd.DrawRenderer(mr, depthMaterialBackCull, 0, 0);
                drawCount++;
            }

            return drawCount;
        }

        private static void SortIfNeeded(List<WaterfallDrawEntry> list)
        {
            int count = list.Count;
            if (count <= 1)
            {
                return;
            }

            bool sorted = true;
            for (int i = 1; i < count; i++)
            {
                if (list[i - 1].CompareTo(list[i]) > 0)
                {
                    sorted = false;
                    break;
                }
            }

            if (!sorted)
            {
                list.Sort();
            }
        }
    }
}
