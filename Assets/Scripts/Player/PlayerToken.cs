using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Player
{
    /// <summary>
    /// Networked player token on the board.
    /// - currentTileIndex: server-write NetworkVariable, clients read to stay in sync.
    /// - AnimateMovementClientRpc: tells every client's PlayerMovement to animate.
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

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            movement   = GetComponent<PlayerMovement>();
            playerData = GetComponent<PlayerData>();

            // Apply material to differentiate player tokens visually
            tokenMaterialIndex.OnValueChanged += (_, idx) => ApplyMaterial(idx);
            ApplyMaterial(tokenMaterialIndex.Value);

            // Register with BoardManager waypoints
            if (movement != null && Board.BoardManager.Instance != null)
                movement.Initialize(GetWaypointsFromBoard());

            // Register with GameManager on server
            if (IsServer && Core.GameManager.Instance != null && playerData != null)
                Core.GameManager.Instance.RegisterPlayer(OwnerClientId, playerData);

            // Assign a colour index based on connection order
            if (IsServer)
            {
                int idx = NetworkManager.Singleton.ConnectedClientsIds.Count - 1;
                tokenMaterialIndex.Value = Mathf.Clamp(idx, 0, tokenMaterials != null ? tokenMaterials.Length - 1 : 0);
            }

            Debug.Log($"[PlayerToken] Spawned. Owner={OwnerClientId}, IsOwner={IsOwner}");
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
        /// </summary>
        public void MoveBySteps(int steps)
        {
            if (!IsServer) return;

            int from = currentTileIndex.Value;

            // Compute destination and GO-passing flag in a single call
            int dest;
            bool passedGo;
            if (Board.BoardManager.Instance != null)
            {
                dest = Board.BoardManager.Instance.CalculateDestination(from, steps, out passedGo);
            }
            else
            {
                int raw = from + steps;
                passedGo = raw >= Board.BoardManager.BoardSize;
                dest = ((raw % Board.BoardManager.BoardSize) + Board.BoardManager.BoardSize)
                       % Board.BoardManager.BoardSize;
            }

            // Grant GO salary
            if (passedGo && playerData != null)
            {
                playerData.AddMoney(Board.BoardManager.GoSalary);
                Debug.Log($"[PlayerToken] Client {OwnerClientId} passed GO — +${Board.BoardManager.GoSalary}");
            }

            SetTileIndex(dest);
            AnimateMovementClientRpc(from, dest);
        }

        // ── ClientRpc ────────────────────────────────────────────────────

        /// <summary>Broadcast movement to every client so animation plays everywhere.</summary>
        [ClientRpc]
        public void AnimateMovementClientRpc(int fromTile, int toTile)
        {
            Debug.Log($"[PlayerToken] CLIENT: Animating move {fromTile} → {toTile} for owner {OwnerClientId}");
            if (movement != null)
            {
                movement.MoveToTile(fromTile, toTile);
                // Landing processing is triggered by PlayerMovement.OnArrivedAtTile event on server
            }
        }

        // ── ServerRpc — local player requests to move (via DiceController result) ──
        [ServerRpc]
        public void RequestMoveServerRpc(int steps)
        {
            Debug.Log($"[PlayerToken] Server: MoveRequest from {OwnerClientId} by {steps} steps.");
            MoveBySteps(steps);
        }

        // ── Helpers ──────────────────────────────────────────────────────
        private void ApplyMaterial(int idx)
        {
            if (tokenRenderer == null || tokenMaterials == null || tokenMaterials.Length == 0) return;
            if (idx >= 0 && idx < tokenMaterials.Length)
                tokenRenderer.material = tokenMaterials[idx];
        }

        private Transform[] GetWaypointsFromBoard()
        {
            var bm = Board.BoardManager.Instance;
            if (bm == null) return null;

            var waypoints = new Transform[Board.BoardManager.BoardSize];
            for (int i = 0; i < Board.BoardManager.BoardSize; i++)
                waypoints[i] = bm.GetWaypoint(i);
            return waypoints;
        }
    }
}
