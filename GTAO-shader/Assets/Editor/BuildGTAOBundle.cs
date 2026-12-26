// Da mettere in un progetto Unity 5.6.7f1 (la stessa versione di Cities: Skylines).
// Menu: Assets > Build GTAO bundle. The file is written to <project>/BundleOutput/gtao.bundle: copy it into Bundles.
using System.IO;
using UnityEditor;

public static class BuildGTAOBundle
{
    [MenuItem("Assets/Build GTAO bundle (Windows)")]
    public static void BuildWindows() { Build(BuildTarget.StandaloneWindows64, "BundleOutput"); }

    [MenuItem("Assets/Build GTAO bundle (Mac)")]
    public static void BuildMac() { Build(BuildTarget.StandaloneOSXUniversal, "BundleOutput/mac"); }

    [MenuItem("Assets/Build GTAO bundle (Linux)")]
    public static void BuildLinux() { Build(BuildTarget.StandaloneLinux64, "BundleOutput/linux"); }

    static void Build(BuildTarget target, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var build = new AssetBundleBuild
        {
            assetBundleName = "gtao.bundle",
            assetNames = new[] { "Assets/GTAO/GTAO.shader" }
        };
        BuildPipeline.BuildAssetBundles(outDir, new[] { build }, BuildAssetBundleOptions.None, target);
        if (!UnityEditorInternal.InternalEditorUtility.inBatchMode) EditorUtility.RevealInFinder(Path.Combine(outDir, "gtao.bundle"));
    }
}

