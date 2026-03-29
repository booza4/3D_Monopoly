using System.Reflection;
using UnityEditor;
using UnityEngine;
using Unity.Netcode;
using Monopoly.Board;
using Monopoly.Core;

/// <summary>
/// Editor utility that procedurally builds the 40-tile Monopoly board
/// in a hollow 11×11 square perimeter layout.
///
/// Menu: Monopoly → Generate 3D Board
///
/// Layout (tile spacing = 1 unit, corner at world origin):
///
///   Side 0  (bottom, tiles  0–9):  left  → right  along Z = 0,  X: -5 → +5
///   Side 1  (left,   tiles 10–19): bottom→ top     along X = -5, Z:  0 → +10
///   Side 2  (top,    tiles 20–29): left  → right  along Z = 10, X: -5 → +5
///   Side 3  (right,  tiles 30–39): top   → bottom  along X = +5, Z: 10 → 0
///
/// The 4 corner tiles (0, 10, 20, 30) are the classic Monopoly corners
/// (Go, Jail/Visiting, Free Parking, Go-to-Jail).
/// </summary>
public static class MonopolyBoardGenerator
{
    // ── Configuration ───────────────────────────────────────────────────────
    private const string GameBoardName  = "GameBoard";
    private const int    TotalTiles     = 40;
    private const int    TilesPerSide   = 11;   // 11 positions per side (corners shared)
    private const float  TileSpacing    = 1f;   // world units between tile centres

    // ── Menu item ───────────────────────────────────────────────────────────
    [MenuItem("Monopoly/Generate 3D Board")]
    private static void GenerateBoard()
    {
        // ── 1. Remove any existing board + managers ─────────────────────
        var existing = GameObject.Find(GameBoardName);
        if (existing != null)
        {
            Undo.DestroyObjectImmediate(existing);
            Debug.Log("[MonopolyBoardGenerator] Removed existing 'GameBoard'.");
        }

        var existingBM = GameObject.Find("BoardManager");
        if (existingBM != null)
        {
            Undo.DestroyObjectImmediate(existingBM);
            Debug.Log("[MonopolyBoardGenerator] Removed existing 'BoardManager'.");
        }

        var existingGS = GameObject.Find("GameSystems");
        if (existingGS != null)
        {
            Undo.DestroyObjectImmediate(existingGS);
            Debug.Log("[MonopolyBoardGenerator] Removed existing 'GameSystems'.");
        }

        // ── 2. Create the parent object ────────────────────────────────────
        var boardRoot = new GameObject(GameBoardName);
        Undo.RegisterCreatedObjectUndo(boardRoot, "Generate 3D Board");

        // ── 3. Compute the 40 perimeter positions ──────────────────────────
        //
        //  The standard square uses sides of 11 tiles each, with corners
        //  shared — giving 4 × 11 − 4 = 40 unique tiles.
        //
        //  We define a local (x, z) grid where the bottom-left corner (tile 0)
        //  is at (0, 0).  Tiles are placed 1 unit apart in a clockwise walk
        //  starting at bottom-left and going:
        //    → right along Z = 0            (tiles 0–10)
        //    ↑ up    along X = 10           (tiles 10–20)
        //    ← left  along Z = 10           (tiles 20–30)
        //    ↓ down  along X = 0            (tiles 30–39)
        //
        //  To centre the board on the world origin we offset by half the
        //  side length: centre = (5, 0, 5).
        //
        float halfSize   = (TilesPerSide - 1) * TileSpacing * 0.5f; // = 5
        var   tiles      = new TileBase[TotalTiles];
        var   waypoints  = new Transform[TotalTiles];

        for (int i = 0; i < TotalTiles; i++)
        {
            // Determine which side and local step along that side
            int side = i / (TilesPerSide - 1);         // 0-3
            int step = i % (TilesPerSide - 1);         // 0-9

            float lx, lz;
            switch (side)
            {
                default:
                case 0: lx =  step;              lz = 0;              break; // bottom: left→right
                case 1: lx =  (TilesPerSide - 1); lz = step;          break; // right: bottom→top
                case 2: lx =  (TilesPerSide - 1) - step; lz = (TilesPerSide - 1); break; // top: right→left
                case 3: lx =  0;                  lz = (TilesPerSide - 1) - step; break; // left: top→bottom
            }

            // Convert to world space (centred on origin, laid flat in XZ plane)
            float worldX = (lx * TileSpacing) - halfSize;
            float worldZ = (lz * TileSpacing) - halfSize;
            var   pos    = new Vector3(worldX, 0f, worldZ);

            // ── 4. Create the tile cube ───────────────────────────────────
            var tileGO = GameObject.CreatePrimitive(PrimitiveType.Cube);
            tileGO.name = $"Tile {i}";
            tileGO.transform.SetParent(boardRoot.transform, true);
            tileGO.transform.position = pos;
            Undo.RegisterCreatedObjectUndo(tileGO, "Generate 3D Board");

            // ── 5. Add required NGO + game components ─────────────────────
            // NetworkObject is mandatory for any NetworkBehaviour (TileBase/PropertyTile).
            if (tileGO.GetComponent<NetworkObject>() == null)
                Undo.AddComponent<NetworkObject>(tileGO);

            var propTile = tileGO.GetComponent<PropertyTile>() ?? Undo.AddComponent<PropertyTile>(tileGO);

            // Store the waypoint (the tile's own transform acts as waypoint)
            tiles[i]     = propTile;
            waypoints[i] = tileGO.transform;
        }

        Debug.Log($"[MonopolyBoardGenerator] Created {TotalTiles} tiles under '{GameBoardName}'.");

        // ── 6. Create or find BoardManager ────────────────────────────────
        var boardManager = Object.FindFirstObjectByType<BoardManager>(FindObjectsInactive.Include);
        if (boardManager == null)
        {
            var bmGO = new GameObject("BoardManager");
            Undo.RegisterCreatedObjectUndo(bmGO, "Generate 3D Board");
            Undo.AddComponent<NetworkObject>(bmGO);
            boardManager = Undo.AddComponent<BoardManager>(bmGO);
            EditorUtility.SetDirty(bmGO);
            Debug.Log("[MonopolyBoardGenerator] Created 'BoardManager' with NetworkObject.");
        }

        AssignTilesToBoardManager(boardManager, tiles, waypoints);

        // ── 7. Create or find GameSystems (GameManager, TurnManager, FSM) ─
        var gameManager  = Object.FindFirstObjectByType<GameManager>(FindObjectsInactive.Include);
        var turnManager  = Object.FindFirstObjectByType<TurnManager>(FindObjectsInactive.Include);
        var stateMachine = Object.FindFirstObjectByType<GameStateMachine>(FindObjectsInactive.Include);

        if (gameManager == null || turnManager == null || stateMachine == null)
        {
            var systemsGO = GameObject.Find("GameSystems");
            if (systemsGO == null)
            {
                systemsGO = new GameObject("GameSystems");
                Undo.RegisterCreatedObjectUndo(systemsGO, "Generate 3D Board");
            }

            if (systemsGO.GetComponent<NetworkObject>() == null)
                Undo.AddComponent<NetworkObject>(systemsGO);

            // Add in dependency order: FSM first, then TurnManager, then GameManager
            if (stateMachine == null)
                stateMachine = Undo.AddComponent<GameStateMachine>(systemsGO);
            if (turnManager == null)
                turnManager = Undo.AddComponent<TurnManager>(systemsGO);
            if (gameManager == null)
                gameManager = Undo.AddComponent<GameManager>(systemsGO);

            EditorUtility.SetDirty(systemsGO);
            Debug.Log("[MonopolyBoardGenerator] Created 'GameSystems' with GameManager, TurnManager, GameStateMachine.");
        }

        // ── 8. Wire cross-references on GameManager ───────────────────────
        WireGameManagerReferences(gameManager, stateMachine, turnManager, boardManager);

        // ── 9. Ensure PlayerPrefab has PlayerData component ───────────────
        EnsurePlayerDataOnPrefab();

        // Finalise undo registration
        Selection.activeGameObject = boardRoot;
        EditorUtility.SetDirty(boardRoot);
        Debug.Log("[MonopolyBoardGenerator] ✔ Board generation complete.");
    }

    // ── Serialized-field assignment via SerializedObject ───────────────────
    /// <summary>
    /// Uses Unity's SerializedObject API to write into the private
    /// <c>tiles</c> and <c>tileWaypoints</c> arrays on <see cref="BoardManager"/>
    /// without needing to make them public.
    /// </summary>
    private static void AssignTilesToBoardManager(
        BoardManager boardManager,
        TileBase[]   tiles,
        Transform[]  waypoints)
    {
        Undo.RecordObject(boardManager, "Assign Tiles to BoardManager");

        var so = new SerializedObject(boardManager);

        // ── tiles array ───────────────────────────────────────────────────
        var tilesProp = so.FindProperty("tiles");
        if (tilesProp != null)
        {
            tilesProp.arraySize = tiles.Length;
            for (int i = 0; i < tiles.Length; i++)
            {
                tilesProp.GetArrayElementAtIndex(i).objectReferenceValue = tiles[i];
            }
        }
        else
        {
            Debug.LogWarning("[MonopolyBoardGenerator] Could not find serialized field 'tiles' " +
                             "on BoardManager. Falling back to reflection.");
            SetFieldViaReflection(boardManager, "tiles", tiles);
        }

        // ── tileWaypoints array ───────────────────────────────────────────
        var waypointsProp = so.FindProperty("tileWaypoints");
        if (waypointsProp != null)
        {
            waypointsProp.arraySize = waypoints.Length;
            for (int i = 0; i < waypoints.Length; i++)
            {
                waypointsProp.GetArrayElementAtIndex(i).objectReferenceValue = waypoints[i];
            }
        }
        else
        {
            Debug.LogWarning("[MonopolyBoardGenerator] Could not find serialized field 'tileWaypoints' " +
                             "on BoardManager. Falling back to reflection.");
            SetFieldViaReflection(boardManager, "tileWaypoints", waypoints);
        }

        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(boardManager);

        Debug.Log($"[MonopolyBoardGenerator] Assigned {tiles.Length} tiles and waypoints to BoardManager.");
    }

    // ── GameManager reference wiring ────────────────────────────────────
    private static void WireGameManagerReferences(
        GameManager gameManager,
        GameStateMachine stateMachine,
        TurnManager turnManager,
        BoardManager boardManager)
    {
        Undo.RecordObject(gameManager, "Wire GameManager References");
        var so = new SerializedObject(gameManager);

        SetOrReflect(so, gameManager, "stateMachine", stateMachine);
        SetOrReflect(so, gameManager, "turnManager",  turnManager);
        SetOrReflect(so, gameManager, "boardManager", boardManager);

        // DiceController may not exist yet if Gameplay UI hasn't been generated
        var dc = Object.FindFirstObjectByType<DiceController>(FindObjectsInactive.Include);
        if (dc != null)
            SetOrReflect(so, gameManager, "diceController", dc);
        else
            Debug.Log("[MonopolyBoardGenerator] DiceController not found — GameManager will locate it at runtime.");

        so.ApplyModifiedProperties();
        EditorUtility.SetDirty(gameManager);
        Debug.Log("[MonopolyBoardGenerator] Wired GameManager references.");
    }

    private static void SetOrReflect(SerializedObject so, Object target, string fieldName, Object value)
    {
        var prop = so.FindProperty(fieldName);
        if (prop != null)
            prop.objectReferenceValue = value;
        else
            SetFieldViaReflection(target, fieldName, value);
    }

    // ── PlayerPrefab — ensure PlayerData component ──────────────────────
    private static void EnsurePlayerDataOnPrefab()
    {
        const string prefabPath = "Assets/PlayerPrefab.prefab";
        var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        if (prefabAsset == null)
        {
            Debug.LogWarning("[MonopolyBoardGenerator] PlayerPrefab not found at " + prefabPath);
            return;
        }

        // Check if PlayerData already exists on the prefab root
        if (prefabAsset.GetComponent<Monopoly.Player.PlayerData>() != null)
            return;

        // Open prefab for editing, add component, save
        var contents = PrefabUtility.LoadPrefabContents(prefabPath);
        contents.AddComponent<Monopoly.Player.PlayerData>();
        PrefabUtility.SaveAsPrefabAsset(contents, prefabPath);
        PrefabUtility.UnloadPrefabContents(contents);
        Debug.Log("[MonopolyBoardGenerator] Added PlayerData component to PlayerPrefab.");
    }

    /// <summary>Fallback: write a private field directly via reflection.</summary>
    private static void SetFieldViaReflection(object target, string fieldName, object value)
    {
        var field = target.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        if (field != null)
            field.SetValue(target, value);
        else
            Debug.LogError($"[MonopolyBoardGenerator] Reflection fallback: field '{fieldName}' not found on {target.GetType().Name}.");
    }
}
