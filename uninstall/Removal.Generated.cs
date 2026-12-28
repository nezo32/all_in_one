using System;
using System.Collections.Generic;
using System.IO;

namespace AllInOne.Uninstall
{
    internal static partial class Removal
    {
        // Generated library names observed for Steam 27571183 and Unity 6000.3.6.
        // Keep an unfamiliar library in place, even in a cache directory.
        private static readonly HashSet<string> Interop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "__Generated.dll", "Assembly-CSharp-firstpass.dll", "Assembly-CSharp.dll",
            "AYellowpaper.SerializedCollections.dll", "Cinemachine.dll", "CleanFlatUI.dll",
            "CW.Common.dll", "DOTween.dll", "DOTweenPro.dll",
            "Dreamteck.Splines.dll", "Dreamteck.Utilities.dll", "Facepunch.Steamworks.Win64.dll",
            "Il2CppMono.Security.dll", "Il2Cppmscorlib.dll", "Il2CppSystem.Configuration.dll",
            "Il2CppSystem.Core.dll", "Il2CppSystem.Data.dll", "Il2CppSystem.dll",
            "Il2CppSystem.Drawing.dll", "Il2CppSystem.Numerics.dll", "Il2CppSystem.Runtime.Serialization.dll",
            "Il2CppSystem.Xml.dll", "Il2CppSystem.Xml.Linq.dll", "LeanCommon.dll",
            "LeanPool.dll", "M3D Font Creator - Runtime Only.dll", "MyBox.dll",
            "NaisuPorter.dll", "Newtonsoft.Json.dll", "NodeCanvas.dll",
            "ParadoxNotion.dll", "Pathfinding.Ionic.Zip.Reduced.dll", "PerfectCullingRuntime.dll",
            "Photon3Unity3D.dll", "PhotonChat.dll", "PhotonRealtime.dll",
            "PhotonUnityNetworking.Demos.dll", "PhotonUnityNetworking.dll", "PhotonUnityNetworking.Utilities.dll",
            "Unity.Addressables.dll", "Unity.AI.Navigation.dll", "Unity.Animation.Rigging.dll",
            "Unity.Burst.dll", "Unity.Burst.Unsafe.dll", "Unity.Collections.dll",
            "Unity.Collections.LowLevel.ILSupport.dll", "Unity.InputSystem.dll", "Unity.InputSystem.ForUI.dll",
            "Unity.InternalAPIEngineBridge.004.dll", "Unity.Localization.dll", "Unity.Mathematics.dll",
            "Unity.MemoryProfiler.dll", "Unity.Microsoft.GDK.dll", "Unity.Microsoft.GDK.Tools.dll",
            "Unity.RenderPipeline.Universal.ShaderLibrary.dll", "Unity.RenderPipelines.Core.Runtime.dll", "Unity.RenderPipelines.Core.Runtime.Shared.dll",
            "Unity.RenderPipelines.GPUDriven.Runtime.dll", "Unity.RenderPipelines.Universal.2D.Runtime.dll", "Unity.RenderPipelines.Universal.Runtime.dll",
            "Unity.ResourceManager.dll", "Unity.TextMeshPro.dll", "Unity.Timeline.dll",
            "Unity.UnifiedRayTracing.Runtime.dll", "UnityEngine.AccessibilityModule.dll", "UnityEngine.AdaptivePerformanceModule.dll",
            "UnityEngine.AIModule.dll", "UnityEngine.AndroidJNIModule.dll", "UnityEngine.AnimationModule.dll",
            "UnityEngine.AssetBundleModule.dll", "UnityEngine.AudioModule.dll", "UnityEngine.ClothModule.dll",
            "UnityEngine.ClusterInputModule.dll", "UnityEngine.ClusterRendererModule.dll", "UnityEngine.ContentLoadModule.dll",
            "UnityEngine.CoreModule.dll", "UnityEngine.CrashReportingModule.dll", "UnityEngine.DirectorModule.dll",
            "UnityEngine.dll", "UnityEngine.DSPGraphModule.dll", "UnityEngine.GameCenterModule.dll",
            "UnityEngine.GIModule.dll", "UnityEngine.GraphicsStateCollectionSerializerModule.dll", "UnityEngine.GridModule.dll",
            "UnityEngine.HierarchyCoreModule.dll", "UnityEngine.HierarchyModule.dll", "UnityEngine.HotReloadModule.dll",
            "UnityEngine.IdentifiersModule.dll", "UnityEngine.ImageConversionModule.dll", "UnityEngine.IMGUIModule.dll",
            "UnityEngine.InputForUIModule.dll", "UnityEngine.InputLegacyModule.dll", "UnityEngine.InputModule.dll",
            "UnityEngine.JSONSerializeModule.dll", "UnityEngine.LocalizationModule.dll", "UnityEngine.MarshallingModule.dll",
            "UnityEngine.MultiplayerModule.dll", "UnityEngine.ParticleSystemModule.dll", "UnityEngine.PerformanceReportingModule.dll",
            "UnityEngine.Physics2DModule.dll", "UnityEngine.PhysicsBackendPhysXModule.dll", "UnityEngine.PhysicsModule.dll",
            "UnityEngine.PropertiesModule.dll", "UnityEngine.RenderAs2DModule.dll", "UnityEngine.RuntimeInitializeOnLoadManagerInitializerModule.dll",
            "UnityEngine.ScreenCaptureModule.dll", "UnityEngine.ShaderRuntimeModule.dll", "UnityEngine.ShaderVariantAnalyticsModule.dll",
            "UnityEngine.SharedInternalsModule.dll", "UnityEngine.SpriteMaskModule.dll", "UnityEngine.SpriteShapeModule.dll",
            "UnityEngine.StreamingModule.dll", "UnityEngine.SubstanceModule.dll", "UnityEngine.SubsystemsModule.dll",
            "UnityEngine.TerrainModule.dll", "UnityEngine.TerrainPhysicsModule.dll", "UnityEngine.TextCoreFontEngineModule.dll",
            "UnityEngine.TextCoreTextEngineModule.dll", "UnityEngine.TextRenderingModule.dll", "UnityEngine.TilemapModule.dll",
            "UnityEngine.TLSModule.dll", "UnityEngine.UI.dll", "UnityEngine.UIElementsModule.dll",
            "UnityEngine.UIModule.dll", "UnityEngine.UmbraModule.dll", "UnityEngine.UnityAnalyticsCommonModule.dll",
            "UnityEngine.UnityAnalyticsModule.dll", "UnityEngine.UnityConnectModule.dll", "UnityEngine.UnityConsentModule.dll",
            "UnityEngine.UnityCurlModule.dll", "UnityEngine.UnityWebRequestAssetBundleModule.dll", "UnityEngine.UnityWebRequestAudioModule.dll",
            "UnityEngine.UnityWebRequestModule.dll", "UnityEngine.UnityWebRequestTextureModule.dll", "UnityEngine.UnityWebRequestWWWModule.dll",
            "UnityEngine.VectorGraphicsModule.dll", "UnityEngine.VehiclesModule.dll", "UnityEngine.VFXModule.dll",
            "UnityEngine.VideoModule.dll", "UnityEngine.VirtualTexturingModule.dll", "UnityEngine.VRModule.dll",
            "UnityEngine.WindModule.dll", "UnityEngine.XRModule.dll",
        };

        private static bool Generated(string relative)
        {
            switch (relative.ToLowerInvariant())
            {
                case @"bepinex\cache\chainloader_typeloader.dat":
                case @"bepinex\config\bepinex.cfg":
                case @"bepinex\errorlog.log":
                case @"bepinex\logoutput.log":
                case @"bepinex\interop\assembly-hash.txt":
                case @"bepinex\interop\methodaddresstotoken.db":
                case @"bepinex\interop\methodxrefscancache.db":
                case @"bepinex\unity-libs\6000.3.6.zip":
                    return true;
            }
            string name = Path.GetFileName(relative);
            if (!Interop.Contains(name)) return false;
            string folder = Path.GetDirectoryName(relative);
            return Same.Equals(folder, @"BepInEx\interop") ||
                (Same.Equals(folder, @"BepInEx\unity-libs") &&
                    name.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) &&
                    !Same.Equals(name, "UnityEngine.UI.dll"));
        }
    }
}
