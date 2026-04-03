using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Editor utility — finds a Korean system font, creates a proper Dynamic TMP_FontAsset
/// with atlas textures saved as sub-assets, sets it as global TMP fallback,
/// and applies to all TMP components in the active scene.
/// Menu: Monopoly → Setup Korean Font
/// </summary>
public class KoreanFontSetup : Editor
{
    /// <summary>
    /// Auto-runs on domain reload. If KoreanFont_SDF.asset is missing or its
    /// atlas textures are null, schedules a rebuild via delayCall.
    /// </summary>
    [InitializeOnLoadMethod]
    private static void AutoRepairOnLoad()
    {
        const string tmpFontPath = "Assets/Fonts/KoreanFont_SDF.asset";
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(tmpFontPath);

        bool needsRepair = (existing == null);
        if (!needsRepair && existing.atlasTextures != null)
        {
            foreach (var tex in existing.atlasTextures)
            {
                if (tex == null) { needsRepair = true; break; }
            }
        }
        else if (!needsRepair && existing.atlasTextures == null)
        {
            needsRepair = true;
        }

        if (needsRepair)
        {
            Debug.Log("[KoreanFontSetup] Font asset missing or broken — scheduling auto-repair.");
            EditorApplication.delayCall += DoSetup;
        }
    }

    [MenuItem("Monopoly/Setup Korean Font")]
    private static void SetupKoreanFont()
    {
        EditorApplication.delayCall += DoSetup;
        Debug.Log("[KoreanFontSetup] Scheduled.");
    }

    [MenuItem("Monopoly/Setup Korean Font (Immediate)")]
    public static void DoSetup()
    {
        const string destDir     = "Assets/Fonts";
        const string tmpFontPath = destDir + "/KoreanFont_SDF.asset";

        // ── 0. Delete any broken previous asset ─────────────────────────
        var old = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(tmpFontPath);
        if (old != null)
        {
            // Also remove from any fallback lists that reference it
            CleanFallbackReferences(old);
            AssetDatabase.DeleteAsset(tmpFontPath);
            Debug.Log("[KoreanFontSetup] Deleted old broken asset.");
        }

        // ── 1. Find Korean system font ──────────────────────────────────
        string[] candidates =
        {
            "C:/Windows/Fonts/malgun.ttf",
            "C:/Windows/Fonts/malgunbd.ttf",
            "C:/Windows/Fonts/NanumGothicBold.ttf",
            "C:/Windows/Fonts/NanumGothic.ttf",
        };

        string systemFontPath = candidates.FirstOrDefault(File.Exists);
        if (systemFontPath == null)
        {
            Debug.LogError("[KoreanFontSetup] No Korean system font found.");
            return;
        }
        Debug.Log($"[KoreanFontSetup] Source: {systemFontPath}");

        // ── 2. Copy into project ────────────────────────────────────────
        if (!Directory.Exists(destDir))
            Directory.CreateDirectory(destDir);

        string fontFileName = Path.GetFileName(systemFontPath);
        string destPath     = destDir + "/" + fontFileName;

        if (!File.Exists(destPath))
        {
            File.Copy(systemFontPath, destPath, true);
            AssetDatabase.ImportAsset(destPath, ImportAssetOptions.ForceUpdate);
        }

        Font sourceFont = AssetDatabase.LoadAssetAtPath<Font>(destPath);
        if (sourceFont == null)
        {
            // Force refresh and retry
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            sourceFont = AssetDatabase.LoadAssetAtPath<Font>(destPath);
        }
        if (sourceFont == null)
        {
            Debug.LogError($"[KoreanFontSetup] Cannot load font at {destPath}");
            return;
        }

        // ── 3. Create TMP_FontAsset with proper atlas ───────────────────
        // CreateFontAsset(Font, samplingSize, atlasPadding, renderMode, atlasW, atlasH)
        var koreanFA = TMP_FontAsset.CreateFontAsset(
            sourceFont,
            36,                                    // sampling point size
            4,                                     // atlas padding
            UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,
            512,                                   // atlas width
            512                                    // atlas height
        );

        if (koreanFA == null)
        {
            Debug.LogError("[KoreanFontSetup] CreateFontAsset returned null.");
            return;
        }

        koreanFA.atlasPopulationMode = AtlasPopulationMode.Dynamic;
        koreanFA.name = "KoreanFont_SDF";

        // Save the main asset
        AssetDatabase.CreateAsset(koreanFA, tmpFontPath);

        // Save atlas texture(s) as sub-assets so they persist
        if (koreanFA.atlasTextures != null)
        {
            for (int i = 0; i < koreanFA.atlasTextures.Length; i++)
            {
                var tex = koreanFA.atlasTextures[i];
                if (tex != null && !AssetDatabase.Contains(tex))
                {
                    tex.name = $"KoreanFont_SDF Atlas {i}";
                    AssetDatabase.AddObjectToAsset(tex, koreanFA);
                }
            }
        }

        // Save the material as sub-asset
        if (koreanFA.material != null && !AssetDatabase.Contains(koreanFA.material))
        {
            koreanFA.material.name = "KoreanFont_SDF Material";
            AssetDatabase.AddObjectToAsset(koreanFA.material, koreanFA);
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"[KoreanFontSetup] Created {tmpFontPath} with atlas textures.");

        // ── 4. Global TMP fallback ──────────────────────────────────────
        var tmpSettings = Resources.Load<TMP_Settings>("TMP Settings");
        if (tmpSettings != null)
        {
            var so = new SerializedObject(tmpSettings);
            var fb = so.FindProperty("m_fallbackFontAssets");
            if (fb != null)
            {
                bool exists = false;
                for (int i = 0; i < fb.arraySize; i++)
                {
                    var el = fb.GetArrayElementAtIndex(i);
                    if (el.objectReferenceValue == koreanFA) { exists = true; break; }
                    // Also clean up null references from the deleted asset
                    if (el.objectReferenceValue == null)
                    {
                        fb.DeleteArrayElementAtIndex(i);
                        i--;
                    }
                }
                if (!exists)
                {
                    fb.InsertArrayElementAtIndex(fb.arraySize);
                    fb.GetArrayElementAtIndex(fb.arraySize - 1).objectReferenceValue = koreanFA;
                }
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(tmpSettings);
            }
        }

        // ── 5. Apply to scene TMP components ────────────────────────────
        int count = 0;
        foreach (var tmp in Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsSortMode.None))
        {
            AddFallbackToFont(tmp.font, koreanFA, ref count);
            if (tmp.font == null) { tmp.font = koreanFA; EditorUtility.SetDirty(tmp); count++; }
        }
        foreach (var tmp in Object.FindObjectsByType<TextMeshPro>(FindObjectsSortMode.None))
        {
            AddFallbackToFont(tmp.font, koreanFA, ref count);
            if (tmp.font == null) { tmp.font = koreanFA; EditorUtility.SetDirty(tmp); count++; }
        }

        AssetDatabase.SaveAssets();
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(
            SceneManager.GetActiveScene());

        Debug.Log($"[KoreanFontSetup] Done! Applied Korean fallback to {count} font(s). " +
                  $"Atlas textures OK.");
    }

    private static void AddFallbackToFont(TMP_FontAsset font, TMP_FontAsset fallback, ref int count)
    {
        if (font == null || font == fallback) return;
        if (font.fallbackFontAssetTable == null)
            font.fallbackFontAssetTable = new System.Collections.Generic.List<TMP_FontAsset>();
        if (!font.fallbackFontAssetTable.Contains(fallback))
        {
            font.fallbackFontAssetTable.Add(fallback);
            EditorUtility.SetDirty(font);
            count++;
        }
    }

    private static void CleanFallbackReferences(TMP_FontAsset broken)
    {
        // Remove from TMP Settings fallback list
        var tmpSettings = Resources.Load<TMP_Settings>("TMP Settings");
        if (tmpSettings != null)
        {
            var so = new SerializedObject(tmpSettings);
            var fb = so.FindProperty("m_fallbackFontAssets");
            if (fb != null)
            {
                for (int i = fb.arraySize - 1; i >= 0; i--)
                {
                    var el = fb.GetArrayElementAtIndex(i);
                    if (el.objectReferenceValue == broken || el.objectReferenceValue == null)
                        fb.DeleteArrayElementAtIndex(i);
                }
                so.ApplyModifiedProperties();
            }
        }

        // Remove from any loaded font assets' fallback tables
        string[] guids = AssetDatabase.FindAssets("t:TMP_FontAsset");
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var fa = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
            if (fa != null && fa.fallbackFontAssetTable != null && fa.fallbackFontAssetTable.Remove(broken))
                EditorUtility.SetDirty(fa);
        }
    }
}
