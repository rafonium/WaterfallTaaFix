using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WaterfallTaaFix.Patches
{
    internal static class TufxTaaPatches
    {
        public static bool Apply(Harmony harmony)
        {
            if (!TufxWaterfallReflection.Initialize())
            {
                return false;
            }

            int count = 0;

            PatchPostfix(harmony, TufxWaterfallReflection.ConfigureJitteredMethod, nameof(OnConfigureJitteredPostfix), ref count);
            if (TufxWaterfallReflection.ConfigureStereoJitteredMethod != null)
            {
                PatchPostfix(harmony, TufxWaterfallReflection.ConfigureStereoJitteredMethod, nameof(OnConfigureJitteredPostfix), ref count);
            }

            PatchPostfix(harmony, TufxWaterfallReflection.TaaRenderMethod, nameof(OnTaaRenderPostfix), ref count);
            PatchPostfix(harmony, TufxWaterfallReflection.LayerOnPostRenderMethod, nameof(OnLayerPostRenderPostfix), ref count);

            if (TufxWaterfallReflection.LayerOnDisableMethod != null)
            {
                PatchPrefix(harmony, TufxWaterfallReflection.LayerOnDisableMethod, nameof(OnLayerDisablePrefix), ref count);
            }

            Debug.Log($"[WaterfallTaaFix] Applied {count} Harmony patch(es) to TUFX TemporalAntialiasing / PostProcessLayer.");
            return count > 0;
        }

        private static void PatchPostfix(Harmony harmony, MethodInfo target, string methodName, ref int count)
        {
            if (target == null)
            {
                return;
            }

            MethodInfo hook = typeof(TufxTaaPatches).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
            harmony.Patch(target, postfix: new HarmonyMethod(hook));
            count++;
        }

        private static void PatchPrefix(Harmony harmony, MethodInfo target, string methodName, ref int count)
        {
            if (target == null)
            {
                return;
            }

            MethodInfo hook = typeof(TufxTaaPatches).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
            harmony.Patch(target, prefix: new HarmonyMethod(hook));
            count++;
        }

        private static void OnConfigureJitteredPostfix(object context)
        {
            try
            {
                WaterfallPostTaaRenderer.Instance.OnConfigureJitteredProjectionMatrix(context);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Error in ConfigureJitteredPostfix: {ex}");
            }
        }

        private static void OnTaaRenderPostfix(object context)
        {
            try
            {
                WaterfallPostTaaRenderer.Instance.OnAfterTemporalAntialiasingRender(context);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Error in OnTaaRenderPostfix: {ex}");
            }
        }

        private static void OnLayerPostRenderPostfix(object __instance)
        {
            try
            {
                Camera cam = TufxWaterfallReflection.GetLayerCamera != null && __instance != null
                    ? TufxWaterfallReflection.GetLayerCamera(__instance)
                    : null;
                WaterfallPostTaaRenderer.Instance.RestoreIsolatedRenderers(cam);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Error in OnLayerPostRenderPostfix: {ex}");
            }
        }

        private static void OnLayerDisablePrefix(object __instance)
        {
            try
            {
                Camera cam = TufxWaterfallReflection.GetLayerCamera != null && __instance != null
                    ? TufxWaterfallReflection.GetLayerCamera(__instance)
                    : null;
                WaterfallPostTaaRenderer.Instance.RestoreIsolatedRenderers(cam);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WaterfallTaaFix] Error in OnLayerDisablePrefix: {ex}");
            }
        }
    }
}
