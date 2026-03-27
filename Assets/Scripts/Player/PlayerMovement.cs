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
        [SerializeField] private AnimationCurve hopCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

        // ── State ────────────────────────────────────────────────────────
        private Transform[] tileWaypoints;
        private bool        isMoving;
        private Coroutine   moveCoroutine;

        // ── Public reads ─────────────────────────────────────────────────
        public bool IsMoving => isMoving;

        // ── Events (subscribed by PlayerToken on SERVER instance) ─────────
        public System.Action<int> OnPassedGo;       // tile index = 0
        public System.Action<int> OnArrivedAtTile;  // final tile index

        // ────────────────────────────────────────────────────────────────

        /// <summary>Cache waypoint array from BoardManager (called by PlayerToken.OnNetworkSpawn).</summary>
        public void Initialize(Transform[] waypoints)
        {
            tileWaypoints = waypoints;
            Debug.Log($"[PlayerMovement] Initialized with {waypoints?.Length} waypoints.");
        }

        /// <summary>
        /// Start tile-by-tile movement from fromIndex to toIndex.
        /// If already moving, stop immediately and restart.
        /// </summary>
        public void MoveToTile(int fromIndex, int toIndex)
        {
            if (moveCoroutine != null)
                StopCoroutine(moveCoroutine);

            moveCoroutine = StartCoroutine(MoveSequence(fromIndex, toIndex));
        }

        // ── Coroutine ────────────────────────────────────────────────────
        private IEnumerator MoveSequence(int from, int to)
        {
            isMoving = true;
            int boardSize = Board.BoardManager.BoardSize;

            Debug.Log($"[PlayerMovement] Starting move: {from} → {to}");

            int current = from;
            int steps   = ((to - from) + boardSize) % boardSize;   // always positive wrap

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

            isMoving = false;
            Debug.Log($"[PlayerMovement] Arrived at tile {current}.");
            OnArrivedAtTile?.Invoke(current);
        }

        private IEnumerator HopToWaypoint(int fromIdx, int toIdx)
        {
            if (tileWaypoints == null || fromIdx >= tileWaypoints.Length || toIdx >= tileWaypoints.Length)
            {
                yield break;  // silently skip if waypoints not yet assigned
            }

            Transform origin = tileWaypoints[fromIdx];
            Transform target = tileWaypoints[toIdx];

            if (origin == null || target == null) yield break;

            Vector3 startPos = transform.position;
            Vector3 endPos   = target.position;
            float   dist     = Vector3.Distance(startPos, endPos);
            float   duration = dist / Mathf.Max(moveSpeed, 0.1f);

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
                if (dir != Vector3.zero)
                    transform.forward = Vector3.Lerp(transform.forward, dir, t);

                yield return null;
            }

            transform.position = endPos;
            Debug.Log($"[PlayerMovement] Hopped to waypoint {toIdx}.");
        }
    }
}
