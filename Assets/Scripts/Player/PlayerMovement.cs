using System.Collections;
using UnityEngine;

namespace Monopoly.Player
{
    /// <summary>
    /// Animates the player token along the board path one tile at a time.
    /// Runs purely as a visual component — does NOT own authority.
    /// Each step is a smooth arc (hop) to the next waypoint.
    /// OnArrivedAtTile is listened to by the server-side PlayerToken to trigger landing logic.
    /// </summary>
    public class PlayerMovement : MonoBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Movement Settings")]
        [SerializeField] private float moveSpeed  = 4f;
        [SerializeField] private float hopHeight  = 0.4f;
        [SerializeField] private float yOffset    = 0.75f;
        [SerializeField] private AnimationCurve hopCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

        // ── State ────────────────────────────────────────────────────────
        private Transform[] tileWaypoints;
        private bool        isMoving;
        private Coroutine   moveCoroutine;

        // ── Public reads ─────────────────────────────────────────────────
        public bool IsMoving => isMoving;
        public bool HasWaypoints => tileWaypoints != null && tileWaypoints.Length > 0;

        // ── Events (subscribed by PlayerToken on SERVER instance) ─────────
        public System.Action<int> OnPassedGo;       // tile index = 0
        public System.Action<int> OnArrivedAtTile;  // final tile index

        // ────────────────────────────────────────────────────────────────

        /// <summary>Cache waypoint array from BoardManager (called by PlayerToken.OnNetworkSpawn).</summary>
        public void Initialize(Transform[] waypoints)
        {
            tileWaypoints = waypoints;
            Debug.Log($"[PlayerMovement] Initialized with {waypoints?.Length} waypoints on {gameObject.name}.");
        }

        /// <summary>
        /// Start tile-by-tile movement from fromIndex to toIndex.
        /// If already moving, stop immediately and restart.
        /// </summary>
        public void MoveToTile(int fromIndex, int toIndex)
        {
            Debug.Log($"[PlayerMovement] MoveToTile called: {fromIndex} → {toIndex}, " +
                      $"hasWaypoints={HasWaypoints}, enabled={enabled}, go={gameObject.name}");

            // If waypoints are not yet initialized, try to grab them now
            if (!HasWaypoints)
            {
                Debug.LogWarning("[PlayerMovement] Waypoints not initialized — attempting late init…");
                TryLateInitializeWaypoints();
            }

            if (!HasWaypoints)
            {
                Debug.LogError("[PlayerMovement] Cannot move — no waypoints available! " +
                               "Firing OnArrivedAtTile to prevent deadlock.");
                OnArrivedAtTile?.Invoke(toIndex);
                return;
            }

            if (moveCoroutine != null)
                StopCoroutine(moveCoroutine);

            moveCoroutine = StartCoroutine(MoveSequence(fromIndex, toIndex));
        }

        // ── Late-init fallback ──────────────────────────────────────────
        private void TryLateInitializeWaypoints()
        {
            var bm = Board.BoardManager.Instance;
            if (bm == null)
            {
                // Try FindFirstObjectByType as last resort
                bm = Object.FindFirstObjectByType<Board.BoardManager>();
            }

            if (bm != null && bm.TileCount > 0)
            {
                var waypoints = new Transform[Board.BoardManager.BoardSize];
                for (int i = 0; i < Board.BoardManager.BoardSize; i++)
                    waypoints[i] = bm.GetWaypoint(i);
                Initialize(waypoints);
                Debug.Log("[PlayerMovement] Late-initialized waypoints successfully.");
            }
            else
            {
                Debug.LogError("[PlayerMovement] Late-init failed — BoardManager not found or has no tiles.");
            }
        }

        // ── Coroutine ────────────────────────────────────────────────────
        private IEnumerator MoveSequence(int from, int to)
        {
            isMoving = true;
            int boardSize = Board.BoardManager.BoardSize;

            Debug.Log($"[PlayerMovement] Starting move: {from} → {to} (boardSize={boardSize})");

            int current = from;
            int steps   = ((to - from) + boardSize) % boardSize;   // always positive wrap

            if (steps == 0)
            {
                Debug.LogWarning("[PlayerMovement] 0 steps — snapping to destination.");
                SnapToTile(to);
                isMoving = false;
                OnArrivedAtTile?.Invoke(to);
                yield break;
            }

            for (int s = 0; s < steps; s++)
            {
                int nextIndex = (current + 1) % boardSize;

                // Check GO passing
                if (nextIndex == 0 && current != 0)
                {
                    Debug.Log("[PlayerMovement] Passed GO tile!");
                    OnPassedGo?.Invoke(0);
                }

                yield return StartCoroutine(HopToWaypoint(current, nextIndex));
                current = nextIndex;
            }

            // Ensure final position is exact
            SnapToTile(current);

            isMoving = false;
            Debug.Log($"[PlayerMovement] Arrived at tile {current}.");
            OnArrivedAtTile?.Invoke(current);
        }

        private IEnumerator HopToWaypoint(int fromIdx, int toIdx)
        {
            if (tileWaypoints == null)
            {
                Debug.LogError($"[PlayerMovement] HopToWaypoint: tileWaypoints is null!");
                yield break;
            }

            if (fromIdx < 0 || fromIdx >= tileWaypoints.Length ||
                toIdx  < 0 || toIdx  >= tileWaypoints.Length)
            {
                Debug.LogError($"[PlayerMovement] Index out of range: from={fromIdx} to={toIdx} len={tileWaypoints.Length}");
                yield break;
            }

            Transform origin = tileWaypoints[fromIdx];
            Transform target = tileWaypoints[toIdx];

            if (origin == null || target == null)
            {
                Debug.LogError($"[PlayerMovement] Waypoint Transform is null! from[{fromIdx}]={origin}, to[{toIdx}]={target}");
                yield break;
            }

            Vector3 startPos = transform.position;
            Vector3 endPos   = target.position + new Vector3(0f, yOffset, 0f);
            float   dist     = Vector3.Distance(startPos, endPos);
            float   duration = dist / Mathf.Max(moveSpeed, 0.1f);

            // Clamp duration for sanity
            duration = Mathf.Clamp(duration, 0.05f, 3f);

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t  = Mathf.Clamp01(elapsed / duration);

                // Arc via mid-point lift
                Vector3 midPos  = Vector3.Lerp(startPos, endPos, t);
                float   arcY    = hopHeight * Mathf.Sin(Mathf.PI * t);
                float   curveY  = hopCurve.Evaluate(t) * arcY;

                transform.position = new Vector3(midPos.x, midPos.y + curveY, midPos.z);

                // Face direction of travel
                Vector3 dir = (endPos - startPos).normalized;
                if (dir.sqrMagnitude > 0.001f)
                    transform.forward = Vector3.Lerp(transform.forward, dir, t);

                yield return null;
            }

            transform.position = endPos;
        }

        /// <summary>Teleport directly to a tile without animation (initial placement, jail).</summary>
        public void SnapToTile(int tileIndex)
        {
            if (tileWaypoints == null || tileIndex < 0 || tileIndex >= tileWaypoints.Length)
            {
                Debug.LogWarning($"[PlayerMovement] SnapToTile({tileIndex}): waypoints not ready, attempting late init…");
                TryLateInitializeWaypoints();
                if (tileWaypoints == null || tileIndex < 0 || tileIndex >= tileWaypoints.Length) return;
            }

            var wp = tileWaypoints[tileIndex];
            if (wp != null)
            {
                transform.position = wp.position + new Vector3(0f, yOffset, 0f);
                Debug.Log($"[PlayerMovement] Snapped to tile {tileIndex} at {transform.position}");
            }
        }
    }
}
