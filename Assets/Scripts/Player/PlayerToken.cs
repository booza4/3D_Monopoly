using System.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Player
{
    /// <summary>
    /// Networked player token on the board.
    /// - currentTileIndex: server-write NetworkVariable, clients read to stay in sync.
    /// - AnimateMovementClientRpc: tells every client's PlayerMovement to animate.
    /// - SyncPositionClientRpc: periodically syncs final world position to all clients.
    /// Spawned as the Player Prefab by NGO on join.
    /// </summary>
    public class PlayerToken : NetworkBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Visual")]
        [SerializeField] private MeshRenderer tokenRenderer;
        [SerializeField] private Material[]   tokenMaterials;

        // ── Components ───────────────────────────────────────────────────
        private PlayerMovement movement;
        private PlayerData     playerData;

        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<int>  currentTileIndex = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>  tokenMaterialIndex = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool> isInJail = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Public reads ─────────────────────────────────────────────────
        public int  CurrentTileIndex => currentTileIndex.Value;
        public bool IsInJail         => isInJail.Value;

        // ── Internal flags ───────────────────────────────────────────────
        private bool waypointsInitialized = false;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            movement   = GetComponent<PlayerMovement>();
            playerData = GetComponent<PlayerData>();

            // Scale down so the token looks like a game piece, not another tile
            transform.localScale = new Vector3(0.4f, 0.4f, 0.4f);

            // Generate runtime materials if none were assigned in the Inspector
            EnsureTokenMaterials();

            // Apply material to differentiate player tokens visually
            tokenMaterialIndex.OnValueChanged += (_, idx) => ApplyMaterial(idx);
            ApplyMaterial(tokenMaterialIndex.Value);

            // Initialize waypoints — deferred if BoardManager not ready yet
            if (movement != null)
                StartCoroutine(EnsureWaypointsInitialized());
            else
                Debug.LogError($"[PlayerToken] PlayerMovement 컴포넌트 없음: {gameObject.name}!");

            // Assign a colour index based on connection order
            if (IsServer)
            {
                int idx = Mathf.Max(0, NetworkManager.Singleton.ConnectedClientsIds.Count - 1);
                tokenMaterialIndex.Value = Mathf.Clamp(idx, 0,
                    tokenMaterials != null ? tokenMaterials.Length - 1 : 0);
            }

            // Listen for tile-index changes to snap position as fallback
            currentTileIndex.OnValueChanged += OnTileIndexChanged;

            Debug.Log($"[PlayerToken] 스폰. Owner={OwnerClientId}, IsOwner={IsOwner}");
        }

        public override void OnNetworkDespawn()
        {
            currentTileIndex.OnValueChanged -= OnTileIndexChanged;
        }

        // ── Tile index changed (NetworkVariable callback — fires on all clients) ──
        private void OnTileIndexChanged(int prev, int newIndex)
        {
            Debug.Log($"[PlayerToken] Client {OwnerClientId}: tile NV changed {prev} → {newIndex}");

            // If movement is not currently animating, snap to the new position.
            // This serves as a safety net: if the animation ClientRpc was missed
            // or waypoints weren't ready, the token still ends up in the right place.
            if (movement != null && !movement.IsMoving)
            {
                StartCoroutine(SnapAfterDelay(newIndex, 0.5f));
            }
        }

        /// <summary>
        /// Wait briefly for animation to potentially start, then snap if still not moving.
        /// </summary>
        private IEnumerator SnapAfterDelay(int tileIndex, float delay)
        {
            yield return new WaitForSeconds(delay);
            if (movement != null && !movement.IsMoving)
            {
                // Only snap if we're not near the target already
                if (!waypointsInitialized)
                    yield return EnsureWaypointsInitialized();

                movement.SnapToTile(tileIndex);
            }
        }

        // ── Server Mutators ───────────────────────────────────────────────

        /// <summary>Update the authoritative tile index (server-only). Triggers visual sync via ClientRpc.</summary>
        public void SetTileIndex(int tileIndex)
        {
            if (!IsServer) return;
            int prev = currentTileIndex.Value;
            currentTileIndex.Value = Board.BoardManager.Instance != null
                ? Board.BoardManager.Instance.WrapTileIndex(tileIndex)
                : tileIndex;
            Debug.Log($"[PlayerToken] Client {OwnerClientId}: tile {prev} → {currentTileIndex.Value}");
        }

        /// <summary>Set jail status (server-only).</summary>
        public void SetJailStatus(bool inJail)
        {
            if (!IsServer) return;
            isInJail.Value = inJail;
            Debug.Log($"[PlayerToken] Client {OwnerClientId}: jail → {inJail}");
        }

        /// <summary>
        /// Server-driven move: compute destination, grant GO salary if passed,
        /// update tile index, then broadcast movement animation to all clients.
        /// 이동 완료 시 OnArrivedAtTile 이벤트 → TurnManager 에 턴 종료 통보.
        /// </summary>
        public void MoveBySteps(int steps)
        {
            if (!IsServer) return;

            int from = currentTileIndex.Value;

            int dest;
            bool passedGo;
            if (Board.BoardManager.Instance != null)
                dest = Board.BoardManager.Instance.CalculateDestination(from, steps, out passedGo);
            else
            {
                int raw  = from + steps;
                passedGo = raw >= Board.BoardManager.BoardSize;
                dest = ((raw % Board.BoardManager.BoardSize) + Board.BoardManager.BoardSize)
                       % Board.BoardManager.BoardSize;
            }

            if (passedGo && playerData != null)
            {
                playerData.AddMoney(Board.BoardManager.GoSalary);
                Debug.Log($"[PlayerToken] Client {OwnerClientId} GO 통과 — +${Board.BoardManager.GoSalary}");
            }

            SetTileIndex(dest);

            // OnArrivedAtTile 원샷 구독 — 이동 완료 즉시 턴 종료를 보장한다.
            // GameManager.HandleDiceRolled 경로와 독립적으로 동작하므로,
            // GameplayUIManager → RequestMoveServerRpc 경로에서도 반드시 턴이 넘어간다.
            // ※ TurnManager.EndTurnFromServer 에 activePlayerId 검증 가드가 있어
            //   GameManager 경로와 중복 호출돼도 두 번째는 자동으로 거부된다.
            if (movement != null)
            {
                System.Action<int> onArrived = null;
                onArrived = (arrivedTile) =>
                {
                    movement.OnArrivedAtTile -= onArrived;

                    // 위치 최종 동기화
                    Vector3 pos = transform.position;
                    SyncPositionClientRpc(pos.x, pos.y, pos.z);

                    Debug.Log("[PlayerToken] 큐브 도착 완료! 즉시 턴 종료 호출함!");

                    var tm = Core.TurnManager.Instance;
                    if (tm != null)
                        tm.EndTurnFromServer(OwnerClientId);
                    else
                        Debug.LogWarning("[PlayerToken] TurnManager.Instance is null — 턴 자동 전환 불가!");
                };
                movement.OnArrivedAtTile += onArrived;
            }
            else
            {
                Debug.LogError("[PlayerToken] movement is null in MoveBySteps — OnArrivedAtTile 구독 불가!");
            }

            AnimateMovementClientRpc(from, dest);
        }

        // ── ClientRpc ────────────────────────────────────────────────────

        /// <summary>Broadcast movement to every client so animation plays everywhere.</summary>
        [ClientRpc]
        public void AnimateMovementClientRpc(int fromTile, int toTile)
        {
            Debug.Log($"[PlayerToken] AnimateMovementClientRpc received: {fromTile} → {toTile} " +
                      $"| owner={OwnerClientId} | IsServer={IsServer} | IsClient={IsClient} " +
                      $"| movement={(movement == null ? "NULL" : "OK")} " +
                      $"| HasWaypoints={(movement != null ? movement.HasWaypoints.ToString() : "N/A")} " +
                      $"| waypointsInitialized={waypointsInitialized}");

            if (movement == null)
            {
                movement = GetComponent<PlayerMovement>();
                Debug.LogWarning("[PlayerToken] Movement was null in ClientRpc — re-fetched: " +
                                 (movement == null ? "STILL NULL!" : "OK"));
            }

            if (movement == null)
            {
                Debug.LogError("[PlayerToken] PlayerMovement component is MISSING — cannot animate!");
                return;
            }

            if (!movement.HasWaypoints)
            {
                Debug.LogWarning($"[PlayerToken] Waypoints not ready in ClientRpc (waypointsInitialized={waypointsInitialized}) — starting deferred animation.");
                StartCoroutine(DeferredAnimation(fromTile, toTile));
            }
            else
            {
                Debug.Log($"[PlayerToken] Waypoints ready — calling MoveToTile({fromTile}, {toTile}) immediately.");
                movement.MoveToTile(fromTile, toTile);
            }
        }

        /// <summary>
        /// Wait for waypoints to be initialized, then start the animation.
        /// Times out after a few seconds and falls back to snap.
        /// </summary>
        private IEnumerator DeferredAnimation(int fromTile, int toTile)
        {
            float timeout = 10f;   // increased from 5s to give BoardManager more time
            float elapsed = 0f;
            Debug.Log($"[PlayerToken] DeferredAnimation: waiting for waypoints (up to {timeout}s)...");
            while (movement != null && !movement.HasWaypoints && elapsed < timeout)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (movement != null && movement.HasWaypoints)
            {
                Debug.Log($"[PlayerToken] DeferredAnimation: waypoints ready after {elapsed:F2}s, starting move {fromTile}→{toTile}.");
                movement.MoveToTile(fromTile, toTile);
            }
            else
            {
                Debug.LogError($"[PlayerToken] DeferredAnimation timed out after {elapsed:F2}s — HasWaypoints={movement?.HasWaypoints} — snapping to destination.");
                movement?.SnapToTile(toTile);
                // Fire OnArrivedAtTile manually so GameManager doesn’t deadlock
                if (movement != null)
                    movement.OnArrivedAtTile?.Invoke(toTile);
            }
        }

        /// <summary>
        /// Sync the final world position to all clients after movement completes.
        /// Ensures visual consistency across all clients.
        /// </summary>
        [ClientRpc]
        public void SyncPositionClientRpc(float x, float y, float z)
        {
            // Only apply if we are NOT currently animating
            if (movement != null && movement.IsMoving) return;
            transform.position = new Vector3(x, y, z);
        }

        // ── ServerRpc — 로컬 플레이어가 이동 요청 ───────────────────────
        /// <summary>
        /// GameplayUIManager 에서 호출. 서버가 TurnManager 로 턴 검증 후 MoveBySteps 실행.
        /// RequireOwnership=true(기본)이므로 이 NetworkObject 의 Owner만 호출 가능.
        /// </summary>
        [ServerRpc]
        public void RequestMoveServerRpc(int steps)
        {
            // 서버 사이드 턴 검증
            var tm = Core.TurnManager.Instance;
            if (tm != null && tm.GameInProgress && tm.ActivePlayerId != OwnerClientId)
            {
                Debug.LogWarning($"[PlayerToken] RequestMoveServerRpc 거부 — " +
                                 $"ClientId={OwnerClientId} 의 차례 아님 (현재 턴: {tm.ActivePlayerId}).");
                return;
            }

            Debug.Log($"[PlayerToken] RequestMoveServerRpc 수락 — ClientId={OwnerClientId}, steps={steps}");
            MoveBySteps(steps);
        }

        // ── Helpers ──────────────────────────────────────────────────────
        private void ApplyMaterial(int idx)
        {
            // Auto-grab renderer if not assigned in Inspector
            if (tokenRenderer == null)
                tokenRenderer = GetComponent<MeshRenderer>();
            if (tokenRenderer == null || tokenMaterials == null || tokenMaterials.Length == 0) return;
            if (idx >= 0 && idx < tokenMaterials.Length)
                tokenRenderer.material = tokenMaterials[idx];
        }

        /// <summary>
        /// Create distinct coloured materials at runtime when none are
        /// assigned via Inspector — ensures tokens are always visible.
        /// </summary>
        private void EnsureTokenMaterials()
        {
            if (tokenMaterials != null && tokenMaterials.Length > 0) return;

            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return;

            Color[] playerColors =
            {
                new Color(0.90f, 0.22f, 0.21f), // red
                new Color(0.25f, 0.47f, 0.96f), // blue
                new Color(0.18f, 0.80f, 0.44f), // green
                new Color(0.95f, 0.77f, 0.06f), // yellow
            };
            tokenMaterials = new Material[playerColors.Length];
            for (int i = 0; i < playerColors.Length; i++)
            {
                var mat = new Material(shader);
                mat.SetColor("_BaseColor", playerColors[i]); // URP
                mat.SetColor("_Color", playerColors[i]);      // Standard fallback
                tokenMaterials[i] = mat;
            }
            Debug.Log("[PlayerToken] Generated runtime token materials (no Inspector materials found).");
        }

        /// <summary>
        /// Unified waypoint initialization coroutine. Tries multiple strategies
        /// and retries until success or timeout. Safe to call multiple times.
        /// </summary>
        private IEnumerator EnsureWaypointsInitialized()
        {
            if (waypointsInitialized && movement != null && movement.HasWaypoints)
                yield break;

            if (Board.BoardManager.Instance != null && Board.BoardManager.Instance.TileCount > 0)
            {
                movement.Initialize(GetWaypointsFromBoard(Board.BoardManager.Instance));
                movement.SnapToTile(currentTileIndex.Value);
                waypointsInitialized = true;
                Debug.Log("[PlayerToken] Waypoints 즉시 초기화 완료.");
                yield break;
            }

            float timeout = 10f, elapsed = 0f;
            while (elapsed < timeout)
            {
                if (Board.BoardManager.Instance != null && Board.BoardManager.Instance.TileCount > 0)
                {
                    movement.Initialize(GetWaypointsFromBoard(Board.BoardManager.Instance));
                    movement.SnapToTile(currentTileIndex.Value);
                    waypointsInitialized = true;
                    Debug.Log("[PlayerToken] Waypoints 지연 초기화 완료.");
                    yield break;
                }
                elapsed += Time.deltaTime;
                yield return null;
            }

            var bm = FindFirstObjectByType<Board.BoardManager>();
            if (bm != null && bm.TileCount > 0)
            {
                movement.Initialize(GetWaypointsFromBoard(bm));
                movement.SnapToTile(currentTileIndex.Value);
                waypointsInitialized = true;
                Debug.Log("[PlayerToken] Waypoints FindFirstObjectByType 폴백 초기화.");
                yield break;
            }

            Debug.LogError("[PlayerToken] BoardManager 를 찾지 못함 — 이동 불가.");
        }

        private Transform[] GetWaypointsFromBoard(Board.BoardManager bm)
        {
            if (bm == null) return null;

            var waypoints = new Transform[Board.BoardManager.BoardSize];
            for (int i = 0; i < Board.BoardManager.BoardSize; i++)
                waypoints[i] = bm.GetWaypoint(i);
            return waypoints;
        }
    }
}
