// ============================================================================
//  ConnectionUIGenerator.cs  —  Editor-only
//  Menu: Monopoly → Generate Connection UI
//
//  Builds the complete Lobby UI for the Monopoly multiplayer game:
//
//  Canvas
//   └─ ConnectionManager          (MonoBehaviour: ConnectionUI)
//   └─ MainMenuPanel
//      ├─ Title                   (TextMeshProUGUI)
//      ├─ Subtitle
//      ├─ Divider
//      ├─ HostButton              → ConnectionUI.HostGame()            [Relay]
//      ├─ JoinCodeInput           (TMP_InputField)
//      ├─ JoinButton              → ConnectionUI.JoinGame()            [Relay]
//      ├─ LocalDivider
//      ├─ LocalHostButton         → ConnectionUI.LocalHost()           [No Relay]
//      ├─ LocalClientButton       → ConnectionUI.LocalClient()         [No Relay]
//      └─ StatusText              (TextMeshProUGUI) → ConnectionUI.statusText
//   └─ LobbyPanel
//      ├─ JoinCodeDisplay         (TextMeshProUGUI) → ConnectionUI.joinCodeDisplay
//      ├─ PlayerListContainer     (Transform)       → ConnectionUI.playerListContainer
//      │   └─ PlayerListEntryPrefab                 → ConnectionUI.playerListEntryPrefab
//      └─ DisconnectButton        → ConnectionUI.DisconnectGame()
//   └─ LoadingPanel
//      └─ LoadingText             (TextMeshProUGUI)
// ============================================================================

using System.Reflection;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;   // InputSystemUIInputModule (com.unity.inputsystem 1.x)
using UnityEngine.UI;
using Monopoly.Network;

public static class ConnectionUIGenerator
{
    // ── Colours ──────────────────────────────────────────────────────────────
    private static readonly Color ColBg          = new Color(0.08f, 0.08f, 0.12f, 1f);
    private static readonly Color ColPanel       = new Color(0.13f, 0.13f, 0.20f, 0.97f);
    private static readonly Color ColHost        = new Color(0.18f, 0.72f, 0.42f, 1f);   // emerald
    private static readonly Color ColJoin        = new Color(0.22f, 0.53f, 0.90f, 1f);   // sky-blue
    private static readonly Color ColLocalHost   = new Color(0.90f, 0.60f, 0.10f, 1f);   // amber  (local-only)
    private static readonly Color ColLocalClient = new Color(0.60f, 0.25f, 0.90f, 1f);   // violet (local-only)
    private static readonly Color ColDisconnect  = new Color(0.85f, 0.22f, 0.22f, 1f);   // red
    private static readonly Color ColText        = new Color(0.95f, 0.95f, 0.97f, 1f);
    private static readonly Color ColSubText     = new Color(0.65f, 0.65f, 0.72f, 1f);
    private static readonly Color ColInput       = new Color(0.10f, 0.10f, 0.16f, 1f);
    private static readonly Color ColInputBorder = new Color(0.30f, 0.30f, 0.45f, 1f);
    private static readonly Color ColDivider     = new Color(0.28f, 0.28f, 0.38f, 0.60f);

    // ── Menu item ─────────────────────────────────────────────────────────────
    [MenuItem("Monopoly/Generate Connection UI")]
    private static void GenerateConnectionUI()
    {
        // ── 1. Ensure EventSystem with InputSystem UI Input Module ────────
        //  Unity 6 + new Input System: StandaloneInputModule must NOT be used.
        //  InputSystemUIInputModule is the only module that routes pointer/touch
        //  events from the new Input System through to UI Buttons.
        var existingES = Object.FindFirstObjectByType<EventSystem>();
        if (existingES == null)
        {
            var esGO = new GameObject("EventSystem");
            Undo.RegisterCreatedObjectUndo(esGO, "Generate Connection UI");
            esGO.AddComponent<EventSystem>();
            esGO.AddComponent<InputSystemUIInputModule>();
            Debug.Log("[ConnectionUIGenerator] EventSystem + InputSystemUIInputModule created.");
        }
        else
        {
            // Upgrade any lingering StandaloneInputModule on an existing EventSystem
            var legacy = existingES.GetComponent<StandaloneInputModule>();
            if (legacy != null)
            {
                Undo.DestroyObjectImmediate(legacy);
                Debug.Log("[ConnectionUIGenerator] Removed StandaloneInputModule from existing EventSystem.");
            }
            if (existingES.GetComponent<InputSystemUIInputModule>() == null)
            {
                Undo.AddComponent<InputSystemUIInputModule>(existingES.gameObject);
                Debug.Log("[ConnectionUIGenerator] Added InputSystemUIInputModule to existing EventSystem.");
            }
        }

        // ── 2. Canvas ─────────────────────────────────────────────────────
        var canvasGO = new GameObject("ConnectionCanvas");
        Undo.RegisterCreatedObjectUndo(canvasGO, "Generate Connection UI");

        var canvas = canvasGO.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;

        var scaler = canvasGO.AddComponent<CanvasScaler>();
        scaler.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 1920); // portrait-first mobile
        scaler.screenMatchMode     = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight  = 0.5f;

        canvasGO.AddComponent<GraphicRaycaster>();

        // Canvas background
        AddBackground(canvasGO, ColBg);

        // ── 3. ConnectionManager (with ConnectionUI script) ───────────────
        var managerGO = new GameObject("ConnectionManager");
        Undo.RegisterCreatedObjectUndo(managerGO, "Generate Connection UI");
        managerGO.transform.SetParent(canvasGO.transform, false);
        var connUI = managerGO.AddComponent<ConnectionUI>();

        // ── 4. Build panels ───────────────────────────────────────────────
        var mainPanel    = BuildMainMenuPanel(canvasGO.transform);
        var lobbyPanel   = BuildLobbyPanel(canvasGO.transform);
        var loadingPanel = BuildLoadingPanel(canvasGO.transform);

        // Hide non-active panels in editor (ConnectionUI.Start() controls this at runtime)
        lobbyPanel.SetActive(false);
        loadingPanel.SetActive(false);

        // ── 5. Extract named children ─────────────────────────────────────
        // Buttons and inputs are parented under the inner "Card" child of each panel.
        var mainCard         = mainPanel.transform.Find("Card");
        var lobbyCard        = lobbyPanel.transform.Find("Card");

        var hostButton        = mainCard?.Find("HostButton")?.GetComponent<Button>();
        var joinButton        = mainCard?.Find("JoinButton")?.GetComponent<Button>();
        var localHostButton   = mainCard?.Find("LocalHostButton")?.GetComponent<Button>();
        var localClientButton = mainCard?.Find("LocalClientButton")?.GetComponent<Button>();
        var joinCodeInput     = mainCard?.Find("JoinCodeInput")?.GetComponent<TMP_InputField>();
        var statusText        = mainCard?.Find("StatusText")?.GetComponent<TextMeshProUGUI>();
        var disconnectButton  = lobbyCard?.Find("DisconnectButton")?.GetComponent<Button>();
        var joinCodeDisplay   = lobbyCard?.Find("JoinCodeDisplay")?.GetComponent<TextMeshProUGUI>();
        var playerList        = lobbyCard?.Find("PlayerListContainer");
        var entryPrefab       = playerList?.Find("PlayerListEntryPrefab")?.gameObject;

        // Warn loudly if any critical reference is missing — avoids silent wiring failures
        if (hostButton        == null) Debug.LogError("[ConnectionUIGenerator] HostButton not found!");
        if (joinButton        == null) Debug.LogError("[ConnectionUIGenerator] JoinButton not found!");
        if (localHostButton   == null) Debug.LogError("[ConnectionUIGenerator] LocalHostButton not found!");
        if (localClientButton == null) Debug.LogError("[ConnectionUIGenerator] LocalClientButton not found!");
        if (disconnectButton  == null) Debug.LogError("[ConnectionUIGenerator] DisconnectButton not found!");
        if (joinCodeInput     == null) Debug.LogError("[ConnectionUIGenerator] JoinCodeInput not found!");

        // ── 6. Wire all fields via SerializedObject ───────────────────────
        var so = new SerializedObject(connUI);

        SetObjectRef(so, "mainMenuPanel",        mainPanel);
        SetObjectRef(so, "lobbyPanel",           lobbyPanel);
        SetObjectRef(so, "loadingPanel",         loadingPanel);
        SetObjectRef(so, "joinCodeInput",        joinCodeInput);
        SetObjectRef(so, "hostButton",           hostButton);
        SetObjectRef(so, "joinButton",           joinButton);
        SetObjectRef(so, "localHostButton",      localHostButton);
        SetObjectRef(so, "localClientButton",    localClientButton);
        SetObjectRef(so, "disconnectButton",     disconnectButton);
        SetObjectRef(so, "joinCodeDisplay",      joinCodeDisplay);
        SetObjectRef(so, "statusText",           statusText);
        SetObjectRef(so, "playerListContainer",  playerList);
        SetObjectRef(so, "playerListEntryPrefab",entryPrefab);

        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(connUI);

        // ── 7. OnClick wiring ────────────────────────────────────────────
        //  Persistent listeners are NOT added here.
        //  ConnectionUI.Awake() registers runtime listeners with a
        //  RemoveListener + AddListener guard, which is sufficient and
        //  avoids double-fire when both persistent and runtime listeners
        //  exist on the same button.

        // ── 8. Finalize ───────────────────────────────────────────────────
        Selection.activeGameObject = canvasGO;
        EditorUtility.SetDirty(canvasGO);
        Debug.Log("[ConnectionUIGenerator] ✔ Connection UI generated and wired successfully.");
    }

    // =========================================================================
    //  Panel Builders
    // =========================================================================

    /// <summary>Main Menu panel — host/join buttons (Relay + Local), code input, status text.</summary>
    private static GameObject BuildMainMenuPanel(Transform canvasRoot)
    {
        var panel = MakePanel(canvasRoot, "MainMenuPanel", ColPanel, Vector2.zero, Vector2.one);

        // Inner card — 로컬 버튼 2개가 추가되어 카드의 상단 비율을 높임
        var card = MakeRectChild(panel.transform, "Card");
        SetAnchors(card, new Vector2(0.08f, 0.10f), new Vector2(0.92f, 0.92f));
        AddImage(card, new Color(0.11f, 0.11f, 0.18f, 0.95f));

        // Title
        var title = MakeTMP(card.transform, "Title", "MONOPOLY", 72, FontStyles.Bold, ColText);
        SetAnchors(title, new Vector2(0f, 0.87f), new Vector2(1f, 1f));
        SetPivotAndOffsets(title, new Vector2(0.5f, 0.5f), Vector4.zero);
        title.alignment = TextAlignmentOptions.Center;

        // Sub-title
        var sub = MakeTMP(card.transform, "Subtitle", "Multiplayer", 28, FontStyles.Normal, ColSubText);
        SetAnchors(sub, new Vector2(0f, 0.80f), new Vector2(1f, 0.87f));
        SetPivotAndOffsets(sub, new Vector2(0.5f, 0.5f), Vector4.zero);
        sub.alignment = TextAlignmentOptions.Center;

        // ── RELAY 섹션 ──
        var divRelay = MakeRectChild(card.transform, "Divider");
        SetAnchors(divRelay, new Vector2(0.05f, 0.765f), new Vector2(0.95f, 0.767f));
        AddImage(divRelay, ColDivider);

        // HOST GAME button  (Relay)
        BuildButton(card.transform, "HostButton", "HOST GAME", ColHost,
            new Vector2(0.08f, 0.63f), new Vector2(0.92f, 0.76f));

        // JOIN CODE input
        BuildCodeInput(card.transform, "JoinCodeInput",
            new Vector2(0.08f, 0.50f), new Vector2(0.92f, 0.62f));

        // JOIN GAME button  (Relay)
        BuildButton(card.transform, "JoinButton", "JOIN GAME", ColJoin,
            new Vector2(0.08f, 0.36f), new Vector2(0.92f, 0.49f));

        // ── LOCAL TEST 섹션 ──
        var divLocal = MakeRectChild(card.transform, "LocalDivider");
        SetAnchors(divLocal, new Vector2(0.05f, 0.345f), new Vector2(0.95f, 0.347f));
        AddImage(divLocal, ColDivider);

        // 로컬 섹션 레이블
        var localLabel = MakeTMP(card.transform, "LocalLabel", "▼ LOCAL TEST (No Relay)",
            20, FontStyles.Bold, ColSubText);
        SetAnchors(localLabel, new Vector2(0.08f, 0.295f), new Vector2(0.92f, 0.345f));
        SetPivotAndOffsets(localLabel, new Vector2(0.5f, 0.5f), Vector4.zero);
        localLabel.alignment = TextAlignmentOptions.Center;

        // LOCAL HOST button  (No Relay)
        BuildButton(card.transform, "LocalHostButton", "LOCAL HOST", ColLocalHost,
            new Vector2(0.08f, 0.17f), new Vector2(0.49f, 0.293f));

        // LOCAL CLIENT button  (No Relay)
        BuildButton(card.transform, "LocalClientButton", "LOCAL CLIENT", ColLocalClient,
            new Vector2(0.51f, 0.17f), new Vector2(0.92f, 0.293f));

        // Status text
        var status = MakeTMP(card.transform, "StatusText", "", 21, FontStyles.Normal, ColSubText);
        SetAnchors(status, new Vector2(0.05f, 0.03f), new Vector2(0.95f, 0.165f));
        SetPivotAndOffsets(status, new Vector2(0.5f, 0.5f), Vector4.zero);
        status.alignment  = TextAlignmentOptions.Center;
        status.textWrappingMode = TextWrappingModes.Normal;

        return panel;
    }

    /// <summary>Lobby panel — join code display, player list, disconnect.</summary>
    private static GameObject BuildLobbyPanel(Transform canvasRoot)
    {
        var panel = MakePanel(canvasRoot, "LobbyPanel", ColPanel, Vector2.zero, Vector2.one);

        var card = MakeRectChild(panel.transform, "Card");
        SetAnchors(card, new Vector2(0.06f, 0.15f), new Vector2(0.94f, 0.90f));
        AddImage(card, new Color(0.11f, 0.11f, 0.18f, 0.95f));

        // "LOBBY" heading
        var heading = MakeTMP(card.transform, "Heading", "LOBBY", 56, FontStyles.Bold, ColText);
        SetAnchors(heading, new Vector2(0f, 0.88f), new Vector2(1f, 1f));
        SetPivotAndOffsets(heading, new Vector2(0.5f, 0.5f), Vector4.zero);
        heading.alignment = TextAlignmentOptions.Center;

        // Join code display
        var codeDisplay = MakeTMP(card.transform, "JoinCodeDisplay", "Code: ------",
            30, FontStyles.Bold, new Color(0.4f, 0.9f, 0.6f, 1f));
        SetAnchors(codeDisplay, new Vector2(0f, 0.80f), new Vector2(1f, 0.88f));
        SetPivotAndOffsets(codeDisplay, new Vector2(0.5f, 0.5f), Vector4.zero);
        codeDisplay.alignment = TextAlignmentOptions.Center;

        // Divider
        var div2 = MakeRectChild(card.transform, "Divider2");
        SetAnchors(div2, new Vector2(0.05f, 0.778f), new Vector2(0.95f, 0.780f));
        AddImage(div2, ColDivider);

        // Player list label
        var listLabel = MakeTMP(card.transform, "PlayersLabel", "PLAYERS", 22, FontStyles.Bold, ColSubText);
        SetAnchors(listLabel, new Vector2(0.05f, 0.72f), new Vector2(0.95f, 0.78f));
        SetPivotAndOffsets(listLabel, new Vector2(0.5f, 0.5f), Vector4.zero);
        listLabel.alignment = TextAlignmentOptions.Left;

        // Scrollable player list container
        var listContainer = MakeRectChild(card.transform, "PlayerListContainer");
        SetAnchors(listContainer, new Vector2(0.05f, 0.22f), new Vector2(0.95f, 0.72f));
        AddImage(listContainer, new Color(0.08f, 0.08f, 0.13f, 0.80f));

        // Player list entry prefab (child, hidden at runtime — cloned by UpdatePlayerList)
        var entryPrefab = MakeRectChild(listContainer.transform, "PlayerListEntryPrefab");
        SetAnchors(entryPrefab, new Vector2(0f, 0.88f), new Vector2(1f, 1f));
        AddImage(entryPrefab, new Color(0.15f, 0.15f, 0.23f, 1f));
        var entryLabel = MakeTMP(entryPrefab.transform, "EntryLabel", "Player X (ID: 0)",
            22, FontStyles.Normal, ColText);
        SetAnchors(entryLabel, new Vector2(0f, 0f), new Vector2(1f, 1f));
        SetPivotAndOffsets(entryLabel, new Vector2(0.5f, 0.5f), new Vector4(10, 0, 10, 0));
        entryLabel.alignment = TextAlignmentOptions.Left;
        entryPrefab.SetActive(false); // Hidden: used as a template by UpdatePlayerList()

        // Disconnect button
        BuildButton(card.transform, "DisconnectButton", "DISCONNECT", ColDisconnect,
            new Vector2(0.10f, 0.04f), new Vector2(0.90f, 0.18f));

        return panel;
    }

    /// <summary>Loading panel — full-screen overlay with spinner text.</summary>
    private static GameObject BuildLoadingPanel(Transform canvasRoot)
    {
        var panel = MakePanel(canvasRoot, "LoadingPanel",
            new Color(0f, 0f, 0f, 0.75f), Vector2.zero, Vector2.one);

        var loadText = MakeTMP(panel.transform, "LoadingText", "Connecting…",
            40, FontStyles.Bold, ColText);
        SetAnchors(loadText, new Vector2(0.1f, 0.44f), new Vector2(0.9f, 0.56f));
        SetPivotAndOffsets(loadText, new Vector2(0.5f, 0.5f), Vector4.zero);
        loadText.alignment = TextAlignmentOptions.Center;

        return panel;
    }

    // =========================================================================
    //  UI Primitive Helpers
    // =========================================================================

    private static GameObject MakePanel(Transform parent, string name, Color bg,
                                         Vector2 anchorMin, Vector2 anchorMax)
    {
        var go = MakeRectChild(parent, name);
        SetAnchors(go, anchorMin, anchorMax);
        AddImage(go, bg);
        return go;
    }

    private static void BuildButton(Transform parent, string name, string label, Color col,
                                    Vector2 aMin, Vector2 aMax)
    {
        var go = MakeRectChild(parent, name);
        SetAnchors(go, aMin, aMax);
        SetPivotAndOffsets(go, new Vector2(0.5f, 0.5f), Vector4.zero);

        var img = go.AddComponent<Image>();
        img.color = col;

        var btn = go.AddComponent<Button>();
        var cb  = btn.colors;
        cb.normalColor      = col;
        cb.highlightedColor = col * 1.15f;
        cb.pressedColor     = col * 0.80f;
        cb.selectedColor    = col;
        btn.colors = cb;
        btn.transition = Selectable.Transition.ColorTint;

        var txt = MakeTMP(go.transform, "Label", label, 34, FontStyles.Bold, Color.white);
        SetAnchors(txt, Vector2.zero, Vector2.one);
        SetPivotAndOffsets(txt, new Vector2(0.5f, 0.5f), Vector4.zero);
        txt.alignment = TextAlignmentOptions.Center;
    }

    private static void BuildCodeInput(Transform parent, string name, Vector2 aMin, Vector2 aMax)
    {
        var go = MakeRectChild(parent, name);
        SetAnchors(go, aMin, aMax);
        SetPivotAndOffsets(go, new Vector2(0.5f, 0.5f), Vector4.zero);

        // Background
        var bg = go.AddComponent<Image>();
        bg.color = ColInput;

        // Border overlay
        var border = MakeRectChild(go.transform, "Border");
        SetAnchors(border, Vector2.zero, Vector2.one);
        AddImage(border, Color.clear);     // invisible fill — outline only

        // Placeholder child
        var phGO  = MakeTMP(go.transform, "Placeholder", "Enter Join Code…", 28, FontStyles.Italic, ColSubText);
        SetAnchors(phGO, Vector2.zero, Vector2.one);
        SetPivotAndOffsets(phGO, new Vector2(0.5f, 0.5f), new Vector4(16, 0, 16, 0));
        phGO.alignment = TextAlignmentOptions.Center;

        // Text child
        var txtGO = MakeTMP(go.transform, "Text", "", 28, FontStyles.Bold, ColText);
        SetAnchors(txtGO, Vector2.zero, Vector2.one);
        SetPivotAndOffsets(txtGO, new Vector2(0.5f, 0.5f), new Vector4(16, 0, 16, 0));
        txtGO.alignment = TextAlignmentOptions.Center;

        // TMP_InputField
        var input = go.AddComponent<TMP_InputField>();
        input.textComponent       = txtGO;
        input.placeholder         = phGO;
        input.characterLimit      = 8;
        input.characterValidation = TMP_InputField.CharacterValidation.Alphanumeric;
        input.contentType         = TMP_InputField.ContentType.Alphanumeric;
    }

    private static Image AddBackground(GameObject go, Color col)
    {
        var img = go.AddComponent<Image>();
        img.color = col;
        return img;
    }

    private static Image AddImage(GameObject go, Color col)
    {
        var img = go.AddComponent<Image>();
        img.color = col;
        return img;
    }

    private static TextMeshProUGUI MakeTMP(Transform parent, string name, string text,
                                            float size, FontStyles style, Color col)
    {
        var go  = MakeRectChild(parent, name);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.text             = text;
        tmp.fontSize         = size;
        tmp.fontStyle        = style;
        tmp.color            = col;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode     = TextOverflowModes.Overflow;
        return tmp;
    }

    private static GameObject MakeRectChild(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return go;
    }

    // ── Layout helpers ────────────────────────────────────────────────────────
    // Both helpers resolve a RectTransform from whatever Unity object is passed
    // (GameObject *or* any Component — avoids all CS1503 type-mismatch errors).

    private static RectTransform GetRT(object obj)
    {
        if (obj is RectTransform rt)  return rt;
        if (obj is GameObject   go)   return go.GetComponent<RectTransform>();
        if (obj is Component    comp) return comp.GetComponent<RectTransform>();
        return null;
    }

    private static void SetAnchors(object target, Vector2 min, Vector2 max)
    {
        var rt = GetRT(target);
        if (rt == null) return;
        rt.anchorMin = min;
        rt.anchorMax = max;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    private static void SetPivotAndOffsets(object target, Vector2 pivot, Vector4 offsets)
    {
        var rt = GetRT(target);
        if (rt == null) return;
        rt.pivot     = pivot;
        rt.offsetMin = new Vector2(offsets.x,  offsets.y);
        rt.offsetMax = new Vector2(-offsets.z, -offsets.w);
    }

    // ── Serialized-field assignment ───────────────────────────────────────────

    private static void SetObjectRef(SerializedObject so, string fieldName, Object value)
    {
        var prop = so.FindProperty(fieldName);
        if (prop != null)
        {
            prop.objectReferenceValue = value;
        }
        else
        {
            // Reflection fallback for private backing fields
            var field = so.targetObject.GetType().GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field != null)
                field.SetValue(so.targetObject, value);
            else
                Debug.LogWarning($"[ConnectionUIGenerator] Field '{fieldName}' not found on ConnectionUI.");
        }
    }

}
