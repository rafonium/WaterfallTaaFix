using System;
using System.IO;
using UnityEngine;

namespace WaterfallTaaFix
{
    public enum FixMode
    {
        PostTAA = 0,
        JitterTransparents = 1,
        Off = 2
    }

    public enum DepthSourceMode
    {
        UnjitteredVessel = 0,
        CameraDepth = 1
    }

    public static class WaterfallTaaFixSettings
    {
        public const string ConfigNodeName = "WATERFALL_TAA_FIX";
        private const string RelativeConfigPath = "GameData/WaterfallTaaFix/WaterfallTaaFix.cfg";

        public static FixMode Mode = FixMode.PostTAA;
        public static DepthSourceMode DepthMode = DepthSourceMode.UnjitteredVessel;
        public static bool IncludeSceneryDepth = true;
        public static float SceneryDepthMarginMeters = 250f;
        public static bool RenderDistortion = true;
        public static bool IncludeEngineCoreRenderers = true;
        public static bool UseGpuProjectionMatrix = false;
        public static int PreferredIsolatedLayer = 7;
        public static bool EnableHotkeyWindow = true;
        public static bool DebugLogging = false;

        private static bool loaded;

        public static void Load(bool force = false)
        {
            if (loaded && !force)
            {
                return;
            }

            ConfigNode node = null;
            if (GameDatabase.Instance != null)
            {
                ConfigNode[] nodes = GameDatabase.Instance.GetConfigNodes(ConfigNodeName);
                if (nodes != null && nodes.Length > 0)
                {
                    node = nodes[nodes.Length - 1];
                }
            }

            if (node == null)
            {
                string diskPath = GetDiskConfigPath();
                if (File.Exists(diskPath))
                {
                    ConfigNode root = ConfigNode.Load(diskPath);
                    if (root != null)
                    {
                        node = root.GetNode(ConfigNodeName);
                    }
                }
            }

            if (node != null)
            {
                ApplyFromNode(node);
                loaded = true;
                Debug.Log($"[WaterfallTaaFix] Settings loaded: Mode={Mode}, DepthMode={DepthMode}, SceneryDepth={IncludeSceneryDepth}, RenderDistortion={RenderDistortion}, IncludeEngineCore={IncludeEngineCoreRenderers}, Layer={PreferredIsolatedLayer}");
            }
            else if (GameDatabase.Instance != null)
            {
                loaded = true;
                Debug.Log($"[WaterfallTaaFix] No {ConfigNodeName} config node found; using defaults (Mode={Mode}, DepthMode={DepthMode}, SceneryDepth={IncludeSceneryDepth}, IncludeEngineCore={IncludeEngineCoreRenderers}).");
            }
        }

        private static void ApplyFromNode(ConfigNode node)
        {
            string modeStr = null;
            if (node.TryGetValue("Mode", ref modeStr) && Enum.TryParse(modeStr, true, out FixMode parsedMode))
            {
                Mode = parsedMode;
            }

            string depthStr = null;
            if (node.TryGetValue("DepthMode", ref depthStr) && Enum.TryParse(depthStr, true, out DepthSourceMode parsedDepth))
            {
                DepthMode = parsedDepth;
            }

            node.TryGetValue("IncludeSceneryDepth", ref IncludeSceneryDepth);
            node.TryGetValue("SceneryDepthMarginMeters", ref SceneryDepthMarginMeters);
            SceneryDepthMarginMeters = Mathf.Clamp(SceneryDepthMarginMeters, 25f, 5000f);

            node.TryGetValue("RenderDistortion", ref RenderDistortion);
            node.TryGetValue("IncludeEngineCoreRenderers", ref IncludeEngineCoreRenderers);
            node.TryGetValue("UseGpuProjectionMatrix", ref UseGpuProjectionMatrix);
            node.TryGetValue("IsolatedLayer", ref PreferredIsolatedLayer);
            node.TryGetValue("EnableHotkeyWindow", ref EnableHotkeyWindow);
            node.TryGetValue("DebugLogging", ref DebugLogging);
        }

        public static bool Save()
        {
            try
            {
                string diskPath = GetDiskConfigPath();
                string dir = Path.GetDirectoryName(diskPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var root = new ConfigNode();
                ConfigNode node = root.AddNode(ConfigNodeName);
                node.AddValue("Mode", Mode.ToString(), "PostTAA | JitterTransparents | Off");
                node.AddValue("DepthMode", DepthMode.ToString(), "UnjitteredVessel | CameraDepth");
                node.AddValue("IncludeSceneryDepth", IncludeSceneryDepth.ToString(), "Also render nearby KSC/launchpad/buildings/terrain unjittered depth");
                node.AddValue("SceneryDepthMarginMeters", SceneryDepthMarginMeters.ToString("0"), "Distance margin beyond plumes for scenery/terrain depth culling");
                node.AddValue("RenderDistortion", RenderDistortion.ToString());
                node.AddValue("IncludeEngineCoreRenderers", IncludeEngineCoreRenderers.ToString());
                node.AddValue("UseGpuProjectionMatrix", UseGpuProjectionMatrix.ToString());
                node.AddValue("IsolatedLayer", PreferredIsolatedLayer.ToString());
                node.AddValue("EnableHotkeyWindow", EnableHotkeyWindow.ToString());
                node.AddValue("DebugLogging", DebugLogging.ToString());

                root.Save(diskPath);
                Debug.Log($"[WaterfallTaaFix] Saved settings to {diskPath}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Failed to save settings: {ex}");
                return false;
            }
        }

        private static string GetDiskConfigPath()
        {
            string root = KSPUtil.ApplicationRootPath ?? string.Empty;
            return Path.Combine(root, RelativeConfigPath);
        }
    }
}
