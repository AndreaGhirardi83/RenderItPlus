// Put this in a Unity 5.6.7f1 project (the same version as Cities: Skylines).
// Menu: Assets > Build Render It Plus bundle. The file is written to <project>/BundleOutput/renderitplus.bundle
// and goes next to RenderItPlus.dll (the mod build copies it automatically, see RenderItPlus.csproj).
using System.IO;
using UnityEditor;

public static class BuildRenderItPlusBundle
{
    [MenuItem("Assets/Build Render It Plus bundle (Windows)")]
    public static void BuildWindows() { Build(BuildTarget.StandaloneWindows64, "BundleOutput"); }

    [MenuItem("Assets/Build Render It Plus bundle (Mac)")]
    public static void BuildMac() { Build(BuildTarget.StandaloneOSXUniversal, "BundleOutput/mac"); }

    [MenuItem("Assets/Build Render It Plus bundle (Linux)")]
    public static void BuildLinux() { Build(BuildTarget.StandaloneLinux64, "BundleOutput/linux"); }

    static void Build(BuildTarget target, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var build = new AssetBundleBuild
        {
            assetBundleName = "renderitplus.bundle",
            assetNames = new[] { "Assets/RenderItPlus/ContactShadows.shader", "Assets/RenderItPlus/AerialPerspective.shader",
                                 "Assets/RenderItPlus/LocalExposure.shader", "Assets/RenderItPlus/PPv1/LutGenAgX.shader",
                                 "Assets/RenderItPlus/PPv1/UberLinear.shader",
                                 "Assets/RenderItPlus/SMAA/SMAA.shader",
                                 "Assets/RenderItPlus/FXAAPlus/FXAAPlus.shader",
                                 "Assets/RenderItPlus/Resolve/Resolve.shader",
                                 "Assets/RenderItPlus/LocalClarity/LocalClarity.shader",
                                 "Assets/RenderItPlus/SunShadows.shader",
                                 "Assets/RenderItPlus/PhysicalLight.shader", "Assets/RenderItPlus/GroundMask.shader",
                                 "Assets/RenderItPlus/GroundSheen.shader",
                                 "Assets/RenderItPlus/BounceLight.shader", "Assets/RenderItPlus/MarkingPaint.shader",
                                 "Assets/RenderItPlus/PhysicalBloom/PhysicalBloom.shader" }
        };
        BuildPipeline.BuildAssetBundles(outDir, new[] { build }, BuildAssetBundleOptions.None, target);
        if (!UnityEditorInternal.InternalEditorUtility.inBatchMode)
            EditorUtility.RevealInFinder(Path.Combine(outDir, "renderitplus.bundle"));
    }
}
