using System;
using System.Threading;
using UnityEngine;

namespace Monopoly.Player
{
    /// <summary>
    /// Unity 6 Awaitable을 적용하여 GC 할당을 없애고 성능을 극대화한 이동 컴포넌트
    /// </summary>
    public class PlayerMovement : MonoBehaviour
    {
        [Header("Movement Settings")]
        [SerializeField] private float moveSpeed = 4f;
        [SerializeField] private float hopHeight = 0.4f;
        [SerializeField] private float yOffset = 0.75f;
        [SerializeField] private AnimationCurve hopCurve = AnimationCurve.EaseInOut(0, 0, 1, 1);

        private Transform[] tileWaypoints;
        private bool isMoving;
        private CancellationTokenSource moveCts;

        public bool IsMoving => isMoving;
        public bool HasWaypoints => tileWaypoints != null && tileWaypoints.Length > 0;

        public Action<int> OnPassedGo;
        public Action<int> OnArrivedAtTile;

        /// <summary>진행 중인 이동 애니메이션을 즉시 취소하고 IsMoving을 false로 전환.</summary>
        public void CancelMovement()
        {
            if (moveCts != null)
            {
                moveCts.Cancel();
                moveCts.Dispose();
                moveCts = null;
            }
            isMoving = false;
        }

        public void Initialize(Transform[] waypoints)
        {
            tileWaypoints = waypoints;
            Debug.Log($"[PlayerMovement] Initialized with {waypoints?.Length} waypoints on {gameObject.name}.");
        }

        public async void MoveToTile(int fromIndex, int toIndex)
        {
            Debug.Log($"[PlayerMovement] MoveToTile called: {fromIndex} → {toIndex}, " +
                      $"hasWaypoints={HasWaypoints}, enabled={enabled}, go={gameObject.name}");

            if (!HasWaypoints)
            {
                TryLateInitializeWaypoints();
                if (!HasWaypoints)
                {
                    Debug.LogError("[PlayerMovement] Cannot move — no waypoints available! " +
                                   "Firing OnArrivedAtTile to prevent deadlock.");
                    OnArrivedAtTile?.Invoke(toIndex);
                    return;
                }
            }

            if (moveCts != null)
            {
                moveCts.Cancel();
                moveCts.Dispose();
            }
            moveCts = new CancellationTokenSource();

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(moveCts.Token, destroyCancellationToken);

            try
            {
                await MoveSequenceAsync(fromIndex, toIndex, linkedCts.Token);
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning($"[PlayerMovement] 이동이 취소되거나 오브젝트가 파괴되었습니다. ({gameObject.name})");
            }
            finally
            {
                isMoving = false;
            }
        }

        private async Awaitable MoveSequenceAsync(int from, int to, CancellationToken token)
        {
            isMoving = true;
            int boardSize = Board.BoardManager.BoardSize;

            Debug.Log($"[PlayerMovement] Starting move: {from} → {to} (boardSize={boardSize})");

            int current = from;
            int steps = ((to - from) + boardSize) % boardSize;

            if (steps == 0)
            {
                Debug.LogWarning("[PlayerMovement] 0 steps — snapping to destination.");
                SnapToTile(to);
                OnArrivedAtTile?.Invoke(to);
                return;
            }

            for (int s = 0; s < steps; s++)
            {
                token.ThrowIfCancellationRequested();
                
                int nextIndex = (current + 1) % boardSize;
                if (nextIndex == 0 && current != 0)
                {
                    Debug.Log("[PlayerMovement] Passed GO tile!");
                    OnPassedGo?.Invoke(0);
                }

                await HopToWaypointAsync(current, nextIndex, token);
                current = nextIndex;
            }

            SnapToTile(current);
            Debug.Log($"[PlayerMovement] Arrived at tile {current}.");
            OnArrivedAtTile?.Invoke(current);
        }

        private async Awaitable HopToWaypointAsync(int fromIdx, int toIdx, CancellationToken token)
        {
            if (tileWaypoints == null) return;
            if (fromIdx < 0 || fromIdx >= tileWaypoints.Length || toIdx < 0 || toIdx >= tileWaypoints.Length) return;

            Transform origin = tileWaypoints[fromIdx];
            Transform target = tileWaypoints[toIdx];

            if (origin == null || target == null) return;

            Vector3 startPos = transform.position;
            Vector3 endPos = target.position + new Vector3(0f, yOffset, 0f);
            float dist = Vector3.Distance(startPos, endPos);
            float duration = Mathf.Clamp(dist / Mathf.Max(moveSpeed, 0.1f), 0.05f, 3f);

            float elapsed = 0f;
            while (elapsed < duration)
            {
                await Awaitable.NextFrameAsync(token);
                
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);

                Vector3 midPos = Vector3.Lerp(startPos, endPos, t);
                float arcY = hopHeight * Mathf.Sin(Mathf.PI * t);
                float curveY = hopCurve.Evaluate(t) * arcY;

                transform.position = new Vector3(midPos.x, midPos.y + curveY, midPos.z);

                Vector3 dir = (endPos - startPos).normalized;
                if (dir.sqrMagnitude > 0.001f)
                    transform.forward = Vector3.Lerp(transform.forward, dir, t);
            }
            transform.position = endPos;
        }

        public void SnapToTile(int tileIndex)
        {
            if (tileWaypoints == null || tileIndex < 0 || tileIndex >= tileWaypoints.Length)
            {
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

        private void TryLateInitializeWaypoints()
        {
            var bm = Board.BoardManager.Instance ?? FindFirstObjectByType<Board.BoardManager>();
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
    }
}