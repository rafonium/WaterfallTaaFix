using System;
using HarmonyLib;
using UnityEngine;
using WaterfallTaaFix.Patches;

namespace WaterfallTaaFix
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class WaterfallTaaFixBootstrap : MonoBehaviour
    {
        public const string HarmonyId = "Agent.WaterfallTaaFix";
        private static bool initialized;

        private void Awake()
        {
            if (initialized)
            {
                return;
            }

            initialized = true;
            DontDestroyOnLoad(gameObject);

            try
            {
                var harmony = new Harmony(HarmonyId);
                if (TufxTaaPatches.Apply(harmony))
                {
                    GameEvents.onLevelWasLoadedGUIReady.Add(OnSceneReady);
                    Debug.Log($"[WaterfallTaaFix] Initialized ({HarmonyId}).");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Failed to initialize: {ex}");
            }
        }

        public void ModuleManagerPostLoad()
        {
            WaterfallTaaFixSettings.Load(force: true);
        }

        private void OnSceneReady(GameScenes scene)
        {
            WaterfallTaaFixSettings.Load();
        }

        private void OnDestroy()
        {
            GameEvents.onLevelWasLoadedGUIReady.Remove(OnSceneReady);
            WaterfallPostTaaRenderer.Instance.ResetAllState();
            WaterfallPostTaaRenderer.Instance.DestroyMaterials();
        }
    }
}
