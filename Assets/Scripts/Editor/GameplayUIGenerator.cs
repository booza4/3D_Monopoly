using System.Reflection;
using TMPro;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Monopoly.Board;
using Monopoly.Core;

/// <summary>
/// Editor script — generates a GameplayCanvas with a massive "ROLL DICE" button
/// anchored to bottom-center, plus a dice result display above it.
/// Menu: Monopoly → Generate Gameplay UI
/// </summary>
public class GameplayUIGenerator : Editor
{
    [MenuItem("Monopoly/Generate Gameplay UI")]
    private static void GenerateGameplayUI()
    {
        // ── 0. Clean up existing ─────────────────────────────────────
        var existing = GameObject.Find("GameplayCanvas");
        if (existing != null)
        {
            Undo.DestroyObjectImmediate(existing);
            Debug.Log("[GameplayUIGenerator] Removed existing GameplayCanvas.");
        }

        // ── 1. EventSystem with InputSystemUIInputModule ─────────────
        var es = Object.FindFirstObjectByType<EventSystem>();
        if (es == null)
        {
            var esGO = new GameObject("EventSystem");
            Undo.RegisterCreatedObjectUndo(esGO, "Generate Gameplay UI");
            esGO.AddComponent<EventSystem>();
            esGO.AddComponent<InputSystemUIInputModule>();
        }
        else
        {
            var legacy = es.GetComponent<StandaloneInputModule>();
            if (legacy != null) Undo.DestroyObjectImmediate(legacy);
            if (es.GetComponent<InputSystemUIInputModule>() == null)
                Undo.AddComponent<InputSystemUIInputModule>(es.gameObject);
        }

        // ── 2. Canvas ────────────────────────────────────────────────
        var canvasGO = new GameObject("GameplayCanvas");
        Undo.RegisterCreatedObjectUndo(canvasGO, "Generate Gameplay UI");

        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;

        var scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 1920);
        scaler.matchWidthOrHeight  = 0.5f;

        canvasGO.AddComponent<GraphicRaycaster>();

        // ── 3. GameplayUIManager component ───────────────────────────
        var uiManager = canvasGO.AddComponent<GameplayUIManager>();

        // ── 4. ROLL DICE Button — massive, bottom-center ─────────────
        var buttonGO = CreateRect("RollDiceButton", canvasGO.transform);

        var btnImage = buttonGO.AddComponent<Image>();
        btnImage.color  = new Color(0.15f, 0.65f, 0.35f, 1f);
        btnImage.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
        btnImage.type   = Image.Type.Sliced;

        var button = buttonGO.AddComponent<Button>();
        var colors = button.colors;
        colors.normalColor      = new Color(0.15f, 0.65f, 0.35f, 1f);
        colors.highlightedColor = new Color(0.20f, 0.75f, 0.40f, 1f);
        colors.pressedColor     = new Color(0.10f, 0.50f, 0.25f, 1f);
        colors.disabledColor    = new Color(0.35f, 0.35f, 0.35f, 0.6f);
        button.colors = colors;

        // Strict anchoring: bottom-center
        var btnRect = buttonGO.GetComponent<RectTransform>();
        btnRect.anchorMin        = new Vector2(0.5f, 0f);
        btnRect.anchorMax        = new Vector2(0.5f, 0f);
        btnRect.pivot            = new Vector2(0.5f, 0f);
        btnRect.sizeDelta        = new Vector2(600f, 200f);
        btnRect.anchoredPosition = new Vector2(0f, 150f);

        // Button label — massive font
        var btnLabelGO = CreateRect("Label", buttonGO.transform);
        var btnLabel   = btnLabelGO.AddComponent<TextMeshProUGUI>();
        btnLabel.text      = "ROLL DICE";
        btnLabel.fontSize  = 80f;
        btnLabel.fontStyle = FontStyles.Bold;
        btnLabel.alignment = TextAlignmentOptions.Center;
        btnLabel.color     = Color.white;
        btnLabel.raycastTarget = false;
        StretchFill(btnLabelGO.GetComponent<RectTransform>());

        // ── 5. Dice Result Text — above the button ───────────────────
        var resultGO = CreateRect("DiceResultText", canvasGO.transform);
        var resultText = resultGO.AddComponent<TextMeshProUGUI>();
        resultText.text      = "";
        resultText.fontSize  = 72f;
        resultText.fontStyle = FontStyles.Bold;
        resultText.alignment = TextAlignmentOptions.Center;
        resultText.color     = new Color(1f, 0.85f, 0.2f, 1f); // gold
        resultText.raycastTarget = false;

        var resultRect = resultGO.GetComponent<RectTransform>();
        resultRect.anchorMin        = new Vector2(0.5f, 0f);
        resultRect.anchorMax        = new Vector2(0.5f, 0f);
        resultRect.pivot            = new Vector2(0.5f, 0f);
        resultRect.sizeDelta        = new Vector2(800f, 120f);
        resultRect.anchoredPosition = new Vector2(0f, 370f); // above the button

        // ── 6. Turn Info Text — top of screen ────────────────────────
        var turnInfoGO = CreateRect("TurnInfoText", canvasGO.transform);
        var turnInfoBg = turnInfoGO.AddComponent<Image>();
        turnInfoBg.color = new Color(0.08f, 0.08f, 0.12f, 0.7f);

        var turnInfoRect = turnInfoGO.GetComponent<RectTransform>();
        turnInfoRect.anchorMin = new Vector2(0f, 1f);
        turnInfoRect.anchorMax = new Vector2(1f, 1f);
        turnInfoRect.pivot     = new Vector2(0.5f, 1f);
        turnInfoRect.sizeDelta = new Vector2(0f, 80f);

        var turnLabelGO = CreateRect("Label", turnInfoGO.transform);
        var turnLabel   = turnLabelGO.AddComponent<TextMeshProUGUI>();
        turnLabel.text      = "";
        turnLabel.fontSize  = 36f;
        turnLabel.fontStyle = FontStyles.Bold;
        turnLabel.alignment = TextAlignmentOptions.Center;
        turnLabel.color     = Color.white;
        turnLabel.raycastTarget = false;
        StretchFill(turnLabelGO.GetComponent<RectTransform>());

        // ── 7. Wire references via SerializedObject ──────────────────
        var so = new SerializedObject(uiManager);
        so.FindProperty("gameplayCanvas").objectReferenceValue = canvas;
        so.FindProperty("rollDiceButton").objectReferenceValue = button;
        so.FindProperty("rollDiceLabel").objectReferenceValue  = btnLabel;
        so.FindProperty("diceResultText").objectReferenceValue = resultText;
        so.FindProperty("turnInfoText").objectReferenceValue   = turnLabel;
        so.ApplyModifiedProperties();

        EditorUtility.SetDirty(canvasGO);

        // ── 8. DiceManager — scene-root object with NetworkObject + DiceController ──
        var existingDice = GameObject.Find("DiceManager");
        if (existingDice != null)
        {
            Undo.DestroyObjectImmediate(existingDice);
            Debug.Log("[GameplayUIGenerator] Removed existing DiceManager.");
        }

        var diceManagerGO = new GameObject("DiceManager");
        Undo.RegisterCreatedObjectUndo(diceManagerGO, "Generate Gameplay UI");
        diceManagerGO.AddComponent<NetworkObject>();
        diceManagerGO.AddComponent<DiceController>();
        EditorUtility.SetDirty(diceManagerGO);

        // ── 9. Wire DiceController into GameManager if it exists ─────────
        var gameManager = Object.FindFirstObjectByType<GameManager>(FindObjectsInactive.Include);
        if (gameManager != null)
        {
            var gmSO = new SerializedObject(gameManager);
            var dcProp = gmSO.FindProperty("diceController");
            if (dcProp != null)
            {
                dcProp.objectReferenceValue = diceManagerGO.GetComponent<DiceController>();
                gmSO.ApplyModifiedProperties();
                EditorUtility.SetDirty(gameManager);
                Debug.Log("[GameplayUIGenerator] Wired DiceController into GameManager.");
            }
        }

        Debug.Log("[GameplayUIGenerator] ✔ GameplayCanvas + DiceManager created — button: 600×200, font 80, bottom-center.");
    }

    // ── Helpers ──────────────────────────────────────────────────────
    private static GameObject CreateRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    private static void StretchFill(RectTransform rt)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }
}
