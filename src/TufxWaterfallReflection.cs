using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WaterfallTaaFix
{
    /// <summary>
    /// Fast, once-initialized runtime reflection bindings to TUFX (Unity PostProcessing)
    /// and Waterfall so WaterfallTaaFix stays a clean net472 soft-dependency mod.
    /// </summary>
    internal static class TufxWaterfallReflection
    {
        public static bool IsReady { get; private set; }
        public static bool HasTufx { get; private set; }
        public static bool HasWaterfall { get; private set; }

        public static Type TaaType { get; private set; }
        public static Type PostProcessLayerType { get; private set; }
        public static Type PostProcessRenderContextType { get; private set; }
        public static Type ModuleWaterfallFxType { get; private set; }

        public static MethodInfo ConfigureJitteredMethod { get; private set; }
        public static MethodInfo ConfigureStereoJitteredMethod { get; private set; }
        public static MethodInfo TaaRenderMethod { get; private set; }
        public static MethodInfo LayerOnPostRenderMethod { get; private set; }
        public static MethodInfo LayerOnDisableMethod { get; private set; }

        // Fast compiled delegates (zero per-frame reflection allocation)
        public static Func<object, Camera> GetContextCamera { get; private set; }
        public static Func<object, CommandBuffer> GetContextCommand { get; private set; }
        public static Func<object, RenderTargetIdentifier> GetContextDestination { get; private set; }
        public static Func<object, RenderTextureFormat> GetContextSourceFormat { get; private set; }
        public static Func<object, int> GetContextWidth { get; private set; }
        public static Func<object, int> GetContextHeight { get; private set; }
        public static Func<object, bool> GetContextStereoActive { get; private set; }
        public static Func<object, Camera> GetLayerCamera { get; private set; }

        public static Func<object, Renderer[]> GetWaterfallRenderers { get; private set; }
        public static Func<object, IList> GetWaterfallActiveEffects { get; private set; }
        public static Func<object, List<Renderer>> GetEffectRenderers { get; private set; }
        public static Func<bool> GetWaterfallEnableDistortion { get; private set; }

        public static readonly int StrengthPropertyId = Shader.PropertyToID("_Strength");

        public static bool Initialize()
        {
            if (IsReady)
            {
                return true;
            }

            TaaType = AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.TemporalAntialiasing");
            PostProcessLayerType = AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.PostProcessLayer");
            PostProcessRenderContextType = AccessTools.TypeByName("UnityEngine.Rendering.PostProcessing.PostProcessRenderContext");
            ModuleWaterfallFxType = AccessTools.TypeByName("Waterfall.ModuleWaterfallFX");

            HasTufx = TaaType != null && PostProcessLayerType != null && PostProcessRenderContextType != null;
            HasWaterfall = ModuleWaterfallFxType != null;

            if (!HasTufx || !HasWaterfall)
            {
                Debug.LogWarning($"[WaterfallTaaFix] Required mod types not found (TUFX={HasTufx}, Waterfall={HasWaterfall}); mod will stay idle.");
                return false;
            }

            ConfigureJitteredMethod = AccessTools.Method(TaaType, "ConfigureJitteredProjectionMatrix", new[] { PostProcessRenderContextType });
            ConfigureStereoJitteredMethod = AccessTools.Method(TaaType, "ConfigureStereoJitteredProjectionMatrices", new[] { PostProcessRenderContextType });
            TaaRenderMethod = AccessTools.Method(TaaType, "Render", new[] { PostProcessRenderContextType });
            LayerOnPostRenderMethod = AccessTools.Method(PostProcessLayerType, "OnPostRender");
            LayerOnDisableMethod = AccessTools.Method(PostProcessLayerType, "OnDisable");

            if (ConfigureJitteredMethod == null || TaaRenderMethod == null || LayerOnPostRenderMethod == null)
            {
                Debug.LogError("[WaterfallTaaFix] Failed to resolve required TUFX TemporalAntialiasing / PostProcessLayer methods.");
                return false;
            }

            GetContextCamera = BuildPropertyGetter<Camera>(PostProcessRenderContextType, "camera");
            GetContextCommand = BuildPropertyGetter<CommandBuffer>(PostProcessRenderContextType, "command");
            GetContextDestination = BuildPropertyGetter<RenderTargetIdentifier>(PostProcessRenderContextType, "destination");
            GetContextSourceFormat = BuildPropertyGetter<RenderTextureFormat>(PostProcessRenderContextType, "sourceFormat");
            GetContextWidth = BuildPropertyGetter<int>(PostProcessRenderContextType, "width");
            GetContextHeight = BuildPropertyGetter<int>(PostProcessRenderContextType, "height");
            GetContextStereoActive = BuildPropertyGetter<bool>(PostProcessRenderContextType, "stereoActive");
            GetLayerCamera = BuildFieldGetter<Camera>(PostProcessLayerType, "m_Camera");

            GetWaterfallRenderers = BuildFieldGetter<Renderer[]>(ModuleWaterfallFxType, "allRenderers");
            GetWaterfallActiveEffects = BuildFieldGetter<IList>(ModuleWaterfallFxType, "activeFX");

            Type waterfallEffectType = AccessTools.TypeByName("Waterfall.WaterfallEffect");
            if (waterfallEffectType != null)
            {
                GetEffectRenderers = BuildFieldGetter<List<Renderer>>(waterfallEffectType, "effectRenderers");
            }

            Type waterfallSettingsType = AccessTools.TypeByName("Waterfall.Settings");
            FieldInfo enableDistortionField = waterfallSettingsType != null
                ? AccessTools.Field(waterfallSettingsType, "EnableDistortion")
                : null;
            if (enableDistortionField != null && enableDistortionField.IsStatic && enableDistortionField.FieldType == typeof(bool))
            {
                GetWaterfallEnableDistortion = Expression.Lambda<Func<bool>>(Expression.Field(null, enableDistortionField)).Compile();
            }
            else
            {
                GetWaterfallEnableDistortion = () => true;
            }

            if (GetContextCamera == null
                || GetContextCommand == null
                || GetContextDestination == null
                || GetContextSourceFormat == null
                || GetContextWidth == null
                || GetContextHeight == null
                || GetContextStereoActive == null
                || (GetWaterfallRenderers == null && (GetWaterfallActiveEffects == null || GetEffectRenderers == null)))
            {
                Debug.LogError("[WaterfallTaaFix] Failed to build fast property/field delegates for TUFX or Waterfall.");
                return false;
            }

            IsReady = true;
            return true;
        }

        private static Func<object, TValue> BuildPropertyGetter<TValue>(Type declaringType, string propertyName)
        {
            PropertyInfo prop = AccessTools.Property(declaringType, propertyName);
            if (prop == null || prop.GetGetMethod(true) == null)
            {
                return null;
            }

            ParameterExpression objParam = Expression.Parameter(typeof(object), "instance");
            UnaryExpression cast = Expression.Convert(objParam, declaringType);
            MemberExpression access = Expression.Property(cast, prop);
            Expression result = prop.PropertyType == typeof(TValue)
                ? (Expression)access
                : Expression.Convert(access, typeof(TValue));
            return Expression.Lambda<Func<object, TValue>>(result, objParam).Compile();
        }

        private static Func<object, TValue> BuildFieldGetter<TValue>(Type declaringType, string fieldName)
        {
            FieldInfo field = AccessTools.Field(declaringType, fieldName);
            if (field == null)
            {
                return null;
            }

            ParameterExpression objParam = Expression.Parameter(typeof(object), "instance");
            UnaryExpression cast = Expression.Convert(objParam, declaringType);
            MemberExpression access = Expression.Field(cast, field);
            Expression result = field.FieldType == typeof(TValue)
                ? (Expression)access
                : Expression.Convert(access, typeof(TValue));
            return Expression.Lambda<Func<object, TValue>>(result, objParam).Compile();
        }
    }
}
