using UnityEngine;
using Upgradeables;

namespace WaterfallTaaFix
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class WaterfallTaaFixFlightController : MonoBehaviour
    {
        private WaterfallTaaFixWindow guiWindow;

        // Zero-alloc delayed settle ticks after vessel load/unpack/modify/stage so late runtime mesh creation
        // (BestPartIsNoPart BPNPStaticMeshBaker / ModuleBPNPEngineCluster, ProceduralParts, ProceduralFairings,
        // B9PartSwitch) is guaranteed to be captured in the unjittered depth & EngineCore caches.
        private int settleFramesFast;
        private int settleFramesSlow;

        private void Start()
        {
            WaterfallTaaFixSettings.Load();
            WaterfallPostTaaRenderer.Instance.MarkAllCachesDirty();
            ScheduleVesselCacheSettle();

            // Keep OnGUI on a separate disabled MonoBehaviour so normal flight pays 0.000 ms OnGUI overhead
            guiWindow = gameObject.AddComponent<WaterfallTaaFixWindow>();
            guiWindow.enabled = false;

            GameEvents.onVesselChange.Add(OnVesselEvent);
            GameEvents.onVesselWasModified.Add(OnVesselEvent);
            GameEvents.onVesselLoaded.Add(OnVesselEvent);
            GameEvents.onVesselGoOffRails.Add(OnVesselEvent);
            GameEvents.onVesselGoOnRails.Add(OnVesselEvent);
            GameEvents.onVesselWillDestroy.Add(OnVesselEvent);
            GameEvents.onVesselPartCountChanged.Add(OnVesselEvent);
            GameEvents.onStageActivate.Add(OnStageEvent);
            GameEvents.onPartDestroyed.Add(OnPartEvent);
            GameEvents.onPartDie.Add(OnPartEvent);
            GameEvents.OnCameraChange.Add(OnCameraChange);

            GameEvents.onDominantBodyChange.Add(OnDominantBodyChange);
            GameEvents.onVesselSOIChanged.Add(OnVesselSoiChanged);
            GameEvents.OnKSCFacilityUpgraded.Add(OnKscFacilityUpgraded);
            GameEvents.OnKSCStructureCollapsed.Add(OnKscStructureChanged);
            GameEvents.OnKSCStructureRepaired.Add(OnKscStructureChanged);
        }

        private void Update()
        {
            if (settleFramesFast > 0)
            {
                settleFramesFast--;
                if (settleFramesFast == 0)
                {
                    WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
                }
            }

            if (settleFramesSlow > 0)
            {
                settleFramesSlow--;
                if (settleFramesSlow == 0)
                {
                    WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
                }
            }

            if (!WaterfallTaaFixSettings.EnableHotkeyWindow)
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.W)
                && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
                && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
            {
                if (guiWindow != null)
                {
                    guiWindow.enabled = !guiWindow.enabled;
                }
            }
        }

        private void ScheduleVesselCacheSettle()
        {
            settleFramesFast = 4;
            settleFramesSlow = 35;
        }

        private void OnDisable()
        {
            WaterfallPostTaaRenderer.Instance.ResetAllState();
        }

        private void OnDestroy()
        {
            GameEvents.onVesselChange.Remove(OnVesselEvent);
            GameEvents.onVesselWasModified.Remove(OnVesselEvent);
            GameEvents.onVesselLoaded.Remove(OnVesselEvent);
            GameEvents.onVesselGoOffRails.Remove(OnVesselEvent);
            GameEvents.onVesselGoOnRails.Remove(OnVesselEvent);
            GameEvents.onVesselWillDestroy.Remove(OnVesselEvent);
            GameEvents.onVesselPartCountChanged.Remove(OnVesselEvent);
            GameEvents.onStageActivate.Remove(OnStageEvent);
            GameEvents.onPartDestroyed.Remove(OnPartEvent);
            GameEvents.onPartDie.Remove(OnPartEvent);
            GameEvents.OnCameraChange.Remove(OnCameraChange);

            GameEvents.onDominantBodyChange.Remove(OnDominantBodyChange);
            GameEvents.onVesselSOIChanged.Remove(OnVesselSoiChanged);
            GameEvents.OnKSCFacilityUpgraded.Remove(OnKscFacilityUpgraded);
            GameEvents.OnKSCStructureCollapsed.Remove(OnKscStructureChanged);
            GameEvents.OnKSCStructureRepaired.Remove(OnKscStructureChanged);

            WaterfallPostTaaRenderer.Instance.ResetAllState();
        }

        private void OnVesselEvent(Vessel vessel)
        {
            WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
            ScheduleVesselCacheSettle();
        }

        private void OnStageEvent(int stage)
        {
            WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
            ScheduleVesselCacheSettle();
        }

        private void OnPartEvent(Part part)
        {
            WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
            ScheduleVesselCacheSettle();
        }

        private void OnCameraChange(CameraManager.CameraMode mode)
        {
            if (mode != CameraManager.CameraMode.Flight)
            {
                WaterfallPostTaaRenderer.Instance.RestoreIsolatedRenderers(null);
            }
            WaterfallPostTaaRenderer.Instance.MarkCacheDirty();
        }

        private void OnDominantBodyChange(GameEvents.FromToAction<CelestialBody, CelestialBody> data)
        {
            WaterfallPostTaaRenderer.Instance.MarkSceneryCacheDirty();
        }

        private void OnVesselSoiChanged(GameEvents.HostedFromToAction<Vessel, CelestialBody> data)
        {
            WaterfallPostTaaRenderer.Instance.MarkSceneryCacheDirty();
        }

        private void OnKscFacilityUpgraded(UpgradeableFacility facility, int level)
        {
            WaterfallPostTaaRenderer.Instance.MarkSceneryCacheDirty();
        }

        private void OnKscStructureChanged(DestructibleBuilding building)
        {
            WaterfallPostTaaRenderer.Instance.MarkSceneryCacheDirty();
        }
    }

    internal sealed class WaterfallTaaFixWindow : MonoBehaviour
    {
        private Rect windowRect = new Rect(40f, 120f, 395f, 340f);
        private readonly int windowId = 0x57544146; // 'WTAF'
        private string saveMessage = string.Empty;
        private float saveMessageUntil;

        private bool stylesReady;
        private GUISkin matteSkin;
        private Texture2D texPopupBg;
        private Texture2D texWellBg;
        private Texture2D texSurface1;
        private Texture2D texSurface2;
        private Texture2D texAccentFill;

        private static Texture2D MakeSolidTex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        private void EnsureStyles()
        {
            if (stylesReady) return;
            stylesReady = true;

            texPopupBg = MakeSolidTex(new Color(0.055f, 0.071f, 0.094f, 0.97f));
            texWellBg = MakeSolidTex(new Color(0.020f, 0.027f, 0.039f, 1.00f));
            texSurface1 = MakeSolidTex(new Color(0.075f, 0.094f, 0.133f, 1.00f));
            texSurface2 = MakeSolidTex(new Color(0.110f, 0.141f, 0.196f, 1.00f));
            texAccentFill = MakeSolidTex(new Color(0.088f, 0.215f, 0.295f, 1.00f));

            Color fg = new Color(0.957f, 0.969f, 0.980f, 1f);
            Color fg2 = new Color(0.780f, 0.820f, 0.875f, 1f);

            matteSkin = Instantiate(GUI.skin);
            matteSkin.hideFlags = HideFlags.HideAndDontSave;

            matteSkin.window = new GUIStyle(GUI.skin.window) { border = new RectOffset(0, 0, 0, 0) };
            matteSkin.window.normal.background = texPopupBg;
            matteSkin.window.onNormal.background = texPopupBg;
            matteSkin.window.normal.textColor = fg;
            matteSkin.window.onNormal.textColor = fg;

            matteSkin.box = new GUIStyle(GUI.skin.box) { border = new RectOffset(0, 0, 0, 0) };
            matteSkin.box.normal.background = texWellBg;
            matteSkin.box.normal.textColor = fg2;

            matteSkin.button = new GUIStyle(GUI.skin.button) { border = new RectOffset(0, 0, 0, 0) };
            matteSkin.button.normal.background = texSurface1;
            matteSkin.button.hover.background = texSurface2;
            matteSkin.button.active.background = texAccentFill;
            matteSkin.button.onNormal.background = texAccentFill;
            matteSkin.button.onHover.background = texAccentFill;
            matteSkin.button.normal.textColor = fg2;
            matteSkin.button.hover.textColor = fg;
            matteSkin.button.active.textColor = fg;

            matteSkin.label = new GUIStyle(GUI.skin.label);
            matteSkin.label.normal.textColor = fg2;
        }

        private void OnGUI()
        {
            EnsureStyles();
            GUISkin prevSkin = GUI.skin;
            GUI.skin = matteSkin;
            windowRect = GUILayout.Window(windowId, windowRect, DrawWindow, "Waterfall TAA Fix v1.2 (Alt+Shift+W)", matteSkin.window);
            GUI.skin = prevSkin;
        }

        private void DrawWindow(int id)
        {
            WaterfallPostTaaRenderer renderer = WaterfallPostTaaRenderer.Instance;
            bool taaSeenRecently = (Time.frameCount - renderer.LastFrameTaaFrameNumber) <= 5;

            GUILayout.BeginVertical();

            GUILayout.Label($"TUFX TAA detected: {(taaSeenRecently ? "YES" : "NO (switch TUFX AA to TAA)")}");
            GUILayout.Label($"Status: {renderer.LastFrameStatus}");
            GUILayout.Label($"Plumes: wf={renderer.LastFrameWaterfallDrawCount}, core={renderer.LastFrameEngineCoreDrawCount}/{renderer.CachedEngineCoreCount}, distort={renderer.LastFrameDistortionDrawCount}, layer={renderer.ResolvedIsolatedLayer}");
            GUILayout.Label($"Depth: vessel={renderer.LastFrameDepthDrawCount}/{renderer.CachedVesselDepthCount}, scenery={renderer.LastFrameSceneryDepthDrawCount}, culled={renderer.LastFrameDepthCulledCount}");

            GUILayout.Space(6f);
            GUILayout.Label("Fix Mode:");
            GUILayout.BeginHorizontal();
            DrawModeButton("PostTAA", FixMode.PostTAA);
            DrawModeButton("JitterTransp.", FixMode.JitterTransparents);
            DrawModeButton("Off", FixMode.Off);
            GUILayout.EndHorizontal();

            if (WaterfallTaaFixSettings.Mode == FixMode.PostTAA)
            {
                GUILayout.Space(6f);
                GUILayout.Label("PostTAA Depth Source:");
                GUILayout.BeginHorizontal();
                DrawDepthButton("Unjittered (Clean)", DepthSourceMode.UnjitteredVessel);
                DrawDepthButton("CameraDepth", DepthSourceMode.CameraDepth);
                GUILayout.EndHorizontal();

                GUILayout.Space(4f);
                if (WaterfallTaaFixSettings.DepthMode == DepthSourceMode.UnjitteredVessel)
                {
                    bool prevScenery = WaterfallTaaFixSettings.IncludeSceneryDepth;
                    WaterfallTaaFixSettings.IncludeSceneryDepth = GUILayout.Toggle(
                        prevScenery,
                        " Include Launchpad / Buildings / Terrain Depth");
                    if (prevScenery != WaterfallTaaFixSettings.IncludeSceneryDepth && WaterfallTaaFixSettings.IncludeSceneryDepth)
                    {
                        renderer.MarkSceneryCacheDirty();
                    }
                }

                WaterfallTaaFixSettings.RenderDistortion = GUILayout.Toggle(
                    WaterfallTaaFixSettings.RenderDistortion,
                    " Render Waterfall/Distortion (GrabPass)");

                bool prevCore = WaterfallTaaFixSettings.IncludeEngineCoreRenderers;
                WaterfallTaaFixSettings.IncludeEngineCoreRenderers = GUILayout.Toggle(
                    prevCore,
                    " Include EngineCore Nozzle Glow (CryoEngines/ReStock)");
                if (prevCore != WaterfallTaaFixSettings.IncludeEngineCoreRenderers)
                {
                    renderer.MarkCacheDirty();
                }

                WaterfallTaaFixSettings.UseGpuProjectionMatrix = GUILayout.Toggle(
                    WaterfallTaaFixSettings.UseGpuProjectionMatrix,
                    " Use GL.GetGPUProjectionMatrix (flip diag)");
            }

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Save Config"))
            {
                bool ok = WaterfallTaaFixSettings.Save();
                saveMessage = ok ? "Saved WaterfallTaaFix.cfg" : "Save failed (see KSP.log)";
                saveMessageUntil = Time.realtimeSinceStartup + 3f;
            }
            if (GUILayout.Button("Refresh Cache"))
            {
                renderer.MarkAllCachesDirty();
            }
            if (GUILayout.Button("Close"))
            {
                enabled = false;
            }
            GUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(saveMessage) && Time.realtimeSinceStartup < saveMessageUntil)
            {
                GUILayout.Label(saveMessage);
            }

            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private static void DrawModeButton(string label, FixMode mode)
        {
            string text = WaterfallTaaFixSettings.Mode == mode ? $"[{label}]" : label;
            if (GUILayout.Button(text))
            {
                WaterfallTaaFixSettings.Mode = mode;
                WaterfallPostTaaRenderer.Instance.RestoreIsolatedRenderers(null);
            }
        }

        private static void DrawDepthButton(string label, DepthSourceMode mode)
        {
            string text = WaterfallTaaFixSettings.DepthMode == mode ? $"[{label}]" : label;
            if (GUILayout.Button(text))
            {
                WaterfallTaaFixSettings.DepthMode = mode;
            }
        }
    }
}
