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
        }

        public override void OnNetworkSpawn()
        {
            Debug.Log($"[BoardManager] Spawned. Tiles: {TileCount}, Waypoints: {tileWaypoints?.Length}");

            if (tiles == null || tiles.Length == 0)
                Debug.LogWarning("[BoardManager] No tiles assigned! Assign via Inspector.");
            if (tileWaypoints == null || tileWaypoints.Length == 0)
                Debug.LogWarning("[BoardManager] No waypoints assigned! Movement will not work.");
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
            if (tileWaypoints == null || tileWaypoints.Length == 0) return null;
            return tileWaypoints[WrapTileIndex(index)];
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
