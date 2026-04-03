using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Player
{
    public class PlayerToken : NetworkBehaviour
    {
        [Header("Visual")]
        [SerializeField] private MeshRenderer tokenRenderer;
        [SerializeField] private Material[]   tokenMaterials;

        private PlayerMovement movement;
        private PlayerData     playerData;

        private NetworkVariable<int>  currentTileIndex = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>  tokenMaterialIndex = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool> isInJail = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public int  CurrentTileIndex => currentTileIndex.Value;
        public bool IsInJail         => isInJail.Value;

        private bool waypointsInitialized = false;

        public override void OnNetworkSpawn()
        {
            movement   = GetComponent<PlayerMovement>();
            playerData = GetComponent<PlayerData>();

            transform.localScale = new Vector3(0.4f, 0.4f, 0.4f);

            EnsureTokenMaterials();

            tokenMaterialIndex.OnValueChanged += (_, idx) => ApplyMaterial(idx);
            ApplyMaterial(tokenMaterialIndex.Value);

            if (movement != null)
                _ = EnsureWaypointsInitializedAsync(destroyCancellationToken);
            else
                Debug.LogError($"[PlayerToken] PlayerMovement 컴포넌트 없음: {gameObject.name}!");

            if (IsServer)
            {
                int idx = Mathf.Max(0, NetworkManager.Singleton.ConnectedClientsIds.Count - 1);
                tokenMaterialIndex.Value = Mathf.Clamp(idx, 0, tokenMaterials != null ? tokenMaterials.Length - 1 : 0);
            }

            currentTileIndex.OnValueChanged += OnTileIndexChanged;
        }

        public override void OnNetworkDespawn()
        {
            currentTileIndex.OnValueChanged -= OnTileIndexChanged;
        }

        private void OnTileIndexChanged(int prev, int newIndex)
        {
            if (movement != null && !movement.IsMoving)
            {
                _ = SnapAfterDelayAsync(newIndex, 0.5f, destroyCancellationToken);
            }
        }

        private async Awaitable SnapAfterDelayAsync(int tileIndex, float delay, CancellationToken token)
        {
            try
            {
                await Awaitable.WaitForSecondsAsync(delay, token);
                if (movement != null && !movement.IsMoving)
                {
                    if (!waypointsInitialized)
                        await EnsureWaypointsInitializedAsync(token);

                    movement.SnapToTile(tileIndex);
                }
            }
            catch (OperationCanceledException) {}
        }

        public void SetTileIndex(int tileIndex)
        {
            if (!IsServer) return;
            currentTileIndex.Value = Board.BoardManager.Instance != null
                ? Board.BoardManager.Instance.WrapTileIndex(tileIndex)
                : tileIndex;
        }

        public void SetJailStatus(bool inJail)
        {
            if (!IsServer) return;
            isInJail.Value = inJail;
        }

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
                dest = ((raw % Board.BoardManager.BoardSize) + Board.BoardManager.BoardSize) % Board.BoardManager.BoardSize;
            }

            if (passedGo && playerData != null)
            {
                playerData.AddMoney(Board.BoardManager.GoSalary);
            }

            SetTileIndex(dest);
            AnimateMovementClientRpc(from, dest);
        }

        [ClientRpc]
        public void AnimateMovementClientRpc(int fromTile, int toTile)
        {
            if (movement == null) movement = GetComponent<PlayerMovement>();
            if (movement == null) return;

            if (!movement.HasWaypoints)
            {
                _ = DeferredAnimationAsync(fromTile, toTile, destroyCancellationToken);
            }
            else
            {
                movement.MoveToTile(fromTile, toTile);
            }
        }

        private async Awaitable DeferredAnimationAsync(int fromTile, int toTile, CancellationToken token)
        {
            try
            {
                float timeout = 10f;
                float elapsed = 0f;
                while (movement != null && !movement.HasWaypoints && elapsed < timeout)
                {
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                if (movement != null && movement.HasWaypoints)
                {
                    movement.MoveToTile(fromTile, toTile);
                }
                else
                {
                    movement?.SnapToTile(toTile);
                    if (movement != null) movement.OnArrivedAtTile?.Invoke(toTile);
                }
            }
            catch (OperationCanceledException) {}
        }

        [ClientRpc]
        public void SyncPositionClientRpc(float x, float y, float z)
        {
            if (movement != null && movement.IsMoving) return;
            transform.position = new Vector3(x, y, z);
        }

        /// <summary>
        /// 이동 애니메이션을 강제 중단하고 감옥 타일(10)로 즉시 스냅.
        /// 3연속 더블 등 감옥행 시 호스트/클라이언트 위치 동기화를 보장한다.
        /// </summary>
        [ClientRpc]
        public void ForceSnapToJailClientRpc()
        {
            if (movement != null)
                movement.CancelMovement();

            movement?.SnapToTile(Board.BoardManager.JailTileIndex);
            Debug.Log($"[PlayerToken] ForceSnapToJail — 감옥(타일 10)으로 강제 이동 완료.");
        }

        [ServerRpc]
        public void RequestMoveServerRpc(int steps)
        {
            var tm = Core.TurnManager.Instance;
            if (tm != null && tm.GameInProgress && tm.ActivePlayerId != OwnerClientId) return;
            MoveBySteps(steps);
        }

        private void ApplyMaterial(int idx)
        {
            if (tokenRenderer == null) tokenRenderer = GetComponent<MeshRenderer>();
            if (tokenRenderer == null || tokenMaterials == null || tokenMaterials.Length == 0) return;
            if (idx >= 0 && idx < tokenMaterials.Length) tokenRenderer.material = tokenMaterials[idx];
        }

        private void EnsureTokenMaterials()
        {
            if (tokenMaterials != null && tokenMaterials.Length > 0) return;

            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return;

            Color[] playerColors = {
                new Color(0.90f, 0.22f, 0.21f),
                new Color(0.25f, 0.47f, 0.96f),
                new Color(0.18f, 0.80f, 0.44f),
                new Color(0.95f, 0.77f, 0.06f),
            };
            tokenMaterials = new Material[playerColors.Length];
            for (int i = 0; i < playerColors.Length; i++)
            {
                var mat = new Material(shader);
                mat.SetColor("_BaseColor", playerColors[i]);
                mat.SetColor("_Color", playerColors[i]);
                tokenMaterials[i] = mat;
            }
        }

        private async Awaitable EnsureWaypointsInitializedAsync(CancellationToken token)
        {
            try
            {
                if (waypointsInitialized && movement != null && movement.HasWaypoints) return;

                if (Board.BoardManager.Instance != null && Board.BoardManager.Instance.TileCount > 0)
                {
                    movement.Initialize(GetWaypointsFromBoard(Board.BoardManager.Instance));
                    movement.SnapToTile(currentTileIndex.Value);
                    waypointsInitialized = true;
                    return;
                }

                float timeout = 10f, elapsed = 0f;
                while (elapsed < timeout)
                {
                    if (Board.BoardManager.Instance != null && Board.BoardManager.Instance.TileCount > 0)
                    {
                        movement.Initialize(GetWaypointsFromBoard(Board.BoardManager.Instance));
                        movement.SnapToTile(currentTileIndex.Value);
                        waypointsInitialized = true;
                        return;
                    }
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                var bm = FindFirstObjectByType<Board.BoardManager>();
                if (bm != null && bm.TileCount > 0)
                {
                    movement.Initialize(GetWaypointsFromBoard(bm));
                    movement.SnapToTile(currentTileIndex.Value);
                    waypointsInitialized = true;
                }
            }
            catch (OperationCanceledException) {}
        }

        private Transform[] GetWaypointsFromBoard(Board.BoardManager bm)
        {
            if (bm == null) return null;
            var waypoints = new Transform[Board.BoardManager.BoardSize];
            for (int i = 0; i < Board.BoardManager.BoardSize; i++) waypoints[i] = bm.GetWaypoint(i);
            return waypoints;
        }
    }
}