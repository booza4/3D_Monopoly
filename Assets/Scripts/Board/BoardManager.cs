using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// Manages the board layout: tile registry, world-space waypoints,
    /// property data lookup, and GO-passing detection.
    /// Host-authoritative singleton accessible by all game systems.
    /// </summary>
    public class BoardManager : NetworkBehaviour
    {
        // ── Singleton ────────────────────────────────────────────────────
        public static BoardManager Instance { get; private set; }

        // ── Inspector ────────────────────────────────────────────────────
        [Header("Board Setup")]
        [SerializeField] private TileBase[]    tiles;
        [SerializeField] private Transform[]   tileWaypoints;   // must match tiles length
        [SerializeField] private PropertyData[] propertyDataAssets; // indexed by boardIndex

        // ── Constants ────────────────────────────────────────────────────
        public const int BoardSize     = 40;
        public const int GoTileIndex   = 0;
        public const int JailTileIndex = 10;
        public const int GoSalary      = 200;

        // ── Public reads ─────────────────────────────────────────────────
        public int TileCount => tiles != null ? tiles.Length : 0;

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;

            // If Inspector arrays are empty, auto-discover tiles from the scene
            AutoDiscoverTiles();
        }

        public override void OnNetworkSpawn()
        {
            // Safety net: retry auto-discover if Awake ran before scene was fully ready
            AutoDiscoverTiles();

            Debug.Log($"[BoardManager] Spawned. Tiles: {TileCount}, Waypoints: {tileWaypoints?.Length}");

            // ── DIAGNOSTIC: warn loudly if tiles are missing ──
            if (TileCount == 0)
                Debug.LogError("[BoardManager] ⚠ TileCount is 0 after OnNetworkSpawn! " +
                               "PlayerMovement waypoints will be empty and tokens WILL NOT MOVE. " +
                               "Run Monopoly → Generate 3D Board, OR verify that tiles[] is populated " +
                               "in the Inspector AND tile GameObjects are named 'Tile 0' through 'Tile 39'.");

            if (tileWaypoints != null)
            {
                int nullWPs = 0;
                for (int i = 0; i < tileWaypoints.Length; i++)
                    if (tileWaypoints[i] == null) nullWPs++;
                if (nullWPs > 0)
                    Debug.LogError($"[BoardManager] ⚠ {nullWPs}/{tileWaypoints.Length} tileWaypoints[] entries are NULL! " +
                                   "Tokens will be unable to animate through those tiles.");
            }
        }

        // ── Runtime tile auto-discovery ──────────────────────────────────
        /// <summary>
        /// Scans the scene for tile GameObjects named "Tile 0"–"Tile 39" and
        /// populates the tiles[] and tileWaypoints[] arrays automatically.
        /// Skipped if arrays are already correctly sized from the Inspector/generator.
        /// </summary>
        private void AutoDiscoverTiles()
        {
            // Already populated — nothing to do
            if (tiles != null && tiles.Length == BoardSize
                && tileWaypoints != null && tileWaypoints.Length == BoardSize
                && tiles[0] != null)
                return;

            // 1) Try own children first (BoardManager sits ON the GameBoard)
            Transform parent = transform;

            // 2) If no children, find the GameBoard root object
            if (parent.childCount == 0)
            {
                var gameBoard = GameObject.Find("GameBoard");
                if (gameBoard != null)
                    parent = gameBoard.transform;
            }

            if (parent.childCount == 0)
            {
                Debug.LogWarning("[BoardManager] AutoDiscoverTiles: no tile children found.");
                return;
            }

            var foundTiles     = new TileBase[BoardSize];
            var foundWaypoints = new Transform[BoardSize];
            int count = 0;

            foreach (Transform child in parent)
            {
                // Match "Tile N" naming convention from MonopolyBoardGenerator
                string childName = child.name;
                if (!childName.StartsWith("Tile ")) continue;

                if (int.TryParse(childName.Substring(5), out int idx)
                    && idx >= 0 && idx < BoardSize)
                {
                    var tb = child.GetComponent<TileBase>();
                    if (tb != null)
                    {
                        foundTiles[idx]     = tb;
                        foundWaypoints[idx] = child;
                        count++;
                    }
                }
            }

            if (count > 0)
            {
                tiles         = foundTiles;
                tileWaypoints = foundWaypoints;
                Debug.Log($"[BoardManager] Auto-discovered {count} tiles from '{parent.name}'.");
            }
            else
            {
                Debug.LogWarning("[BoardManager] AutoDiscoverTiles: found children but none matched 'Tile N' pattern.");
            }
        }

        // ── Public API ───────────────────────────────────────────────────

        /// <summary>Return the TileBase at the given board index (wraps automatically).</summary>
        public TileBase GetTile(int index)
        {
            if (tiles == null || tiles.Length == 0) return null;
            return tiles[WrapTileIndex(index)];
        }

        /// <summary>Return the world-space waypoint Transform for a tile index.</summary>
        public Transform GetWaypoint(int index)
        {
            if (tileWaypoints == null || tileWaypoints.Length == 0)
            {
                Debug.LogError("[BoardManager] GetWaypoint: tileWaypoints array is NULL or empty!");
                return null;
            }
            int wrapped = WrapTileIndex(index);
            var wp = tileWaypoints[wrapped];
            if (wp == null)
                Debug.LogError($"[BoardManager] GetWaypoint({index}) → tileWaypoints[{wrapped}] is NULL!");
            return wp;
        }

        /// <summary>Return the ScriptableObject PropertyData for a tile (null if not a property).</summary>
        public PropertyData GetPropertyData(int index)
        {
            if (propertyDataAssets == null) return null;
            foreach (var pd in propertyDataAssets)
                if (pd != null && pd.boardIndex == index)
                    return pd;
            return null;
        }

        /// <summary>
        /// Wrap a raw index back onto the 40-tile board.
        /// Returns the clamped index (0-39).
        /// </summary>
        public int WrapTileIndex(int index)
        {
            return ((index % BoardSize) + BoardSize) % BoardSize;
        }

        /// <summary>
        /// Move a player from <paramref name="fromIndex"/> by <paramref name="steps"/> tiles.
        /// Detects GO passing and grants the salary on the server.
        /// Returns the destination tile index.
        /// </summary>
        public int CalculateDestination(int fromIndex, int steps, out bool passedGo)
        {
            int raw  = fromIndex + steps;
            passedGo = (raw >= BoardSize) && (fromIndex != GoTileIndex || steps > 0);
            int dest = WrapTileIndex(raw);
            Debug.Log($"[BoardManager] {fromIndex} + {steps} steps → {dest} (passedGO={passedGo})");
            return dest;
        }

        /// <summary>Grant GO salary to a player's wallet (server-only).</summary>
        public void GrantGoSalary(ulong clientId)
        {
            if (!IsServer) return;
            var data = Core.GameManager.Instance?.GetPlayerData(clientId);
            if (data != null)
            {
                data.AddMoney(GoSalary);
                Debug.Log($"[BoardManager] Granted GO salary ${GoSalary} to client {clientId}.");
            }
        }

        /// <summary>
        /// Execute the full landing sequence for a player token arriving at a tile.
        /// Called server-side after movement completes.
        /// </summary>
        public void ProcessPlayerLanding(ulong clientId, int tileIndex)
        {
            if (!IsServer) return;
            var tile     = GetTile(tileIndex);
            var data     = Core.GameManager.Instance?.GetPlayerData(clientId);
            if (tile == null || data == null) return;

            Debug.Log($"[BoardManager] Client {clientId} landed on tile {tileIndex} ({tile.TileName}).");
            tile.OnPlayerLanded(data);
        }
    }
}
