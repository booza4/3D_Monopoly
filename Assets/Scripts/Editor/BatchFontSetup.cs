using UnityEditor;
using UnityEngine;

/// <summary>
/// Batch mode entry point for KoreanFontSetup.
/// Called via: Unity -executeMethod BatchFontSetup.Run
/// </summary>
public class BatchFontSetup
{
    [MenuItem("Monopoly/Batch Font Setup")]
    public static void Run()
    {
        Debug.Log("[BatchFontSetup] Starting batch font setup...");
        KoreanFontSetup.DoSetup();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[BatchFontSetup] Batch font setup complete.");
    }
}
