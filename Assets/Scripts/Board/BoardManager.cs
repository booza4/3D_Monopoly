using System.Collections.Generic;
using System.Linq;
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

        // ── 컬러 그룹 캐시 ───────────────────────────────────────────────
        // 타일 배열이 확정된 뒤 한 번 빌드하여 PropertyTile 이 그룹 조회 시 재사용.
        // ColorGroup → 해당 그룹의 PropertyTile 목록
        private Dictionary<ColorGroup, List<PropertyTile>> _groupCache;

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
            BuildGroupCache();   // 타일 배열 확정 후 컬러 그룹 캐시 생성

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
                BuildGroupCache();   // 새로 발견된 타일로 그룹 캐시 재빌드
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
        /// 특정 <see cref="ColorGroup"/> 에 속하는 모든 <see cref="PropertyTile"/> 을 반환.
        /// 내부 캐시가 있으면 O(1), 없으면 씬 전체 검색 후 캐시에 추가.
        /// </summary>
        public IReadOnlyList<PropertyTile> GetTilesInGroup(ColorGroup group)
        {
            // 캐시가 아직 없거나(최초 호출) 그룹 키가 없으면 씬에서 다시 검색
            if (_groupCache == null)
                BuildGroupCache();

            if (_groupCache != null && _groupCache.TryGetValue(group, out var list))
                return list;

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
            var data = Core.GameManager.GetInstance()?.GetPlayerData(clientId);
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
            var data     = Core.GameManager.GetInstance()?.GetPlayerData(clientId);
            if (tile == null || data == null) return;

            Debug.Log($"[BoardManager] Client {clientId} landed on tile {tileIndex} ({tile.TileName}).");
            tile.OnPlayerLanded(data);
        }
        // ── 내부: 컬러 그룹 캐시 빌드 ───────────────────────────────────────
        /// <summary>
        /// 씬 내 모든 PropertyTile 을 ColorGroup 별로 분류해 _groupCache 에 저장.
        /// tiles[] 배열이 확정된 직후(AutoDiscoverTiles 완료, OnNetworkSpawn)에 호출.
        /// 이후 PropertyTile.GetGroupTiles() 가 FindObjectsByType 없이 O(1) 조회 가능.
        /// </summary>
        private void BuildGroupCache()
        {
            if (tiles == null || tiles.Length == 0) return;

            _groupCache = new Dictionary<ColorGroup, List<PropertyTile>>();

            foreach (var tile in tiles)
            {
                if (tile == null) continue;
                var pt = tile as PropertyTile;
                if (pt == null) continue;

                var group = pt.Data?.colorGroup ?? ColorGroup.None;
                if (group == ColorGroup.None) continue;

                if (!_groupCache.TryGetValue(group, out var list))
                {
                    list = new List<PropertyTile>();
                    _groupCache[group] = list;
                }
                list.Add(pt);
            }

            int total = _groupCache.Values.Sum(l => l.Count);
            Debug.Log($"[BoardManager] 컬러 그룹 캐시 빌드 완료 — {_groupCache.Count}개 그룹, {total}개 PropertyTile 등록.");
        }
    }
}
