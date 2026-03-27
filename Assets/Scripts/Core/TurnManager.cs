using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    /// <summary>
    /// Manages per-turn logic: active player, turn timer, doubles tracking,
    /// and jail-on-third-doubles. Fully server-authoritative.
    /// </summary>
    public class TurnManager : NetworkBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Settings")]
        [SerializeField] private float turnTimeLimit = 60f;

        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<float>  turnTimer     = new NetworkVariable<float>(0f,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>    doublesCount  = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<ulong>  activePlayerId = new NetworkVariable<ulong>(ulong.MaxValue,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>    turnIndex     = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Local state (server only) ────────────────────────────────────
        private List<ulong> playerOrder = new List<ulong>();
        private bool timerRunning;

        // ── Public accessors ─────────────────────────────────────────────
        public ulong  ActivePlayerId => activePlayerId.Value;
        public float  TurnTimer      => turnTimer.Value;
        public int    DoublesCount   => doublesCount.Value;

        // ── Events ───────────────────────────────────────────────────────
        public event Action<ulong> OnTurnBegan;       // local, fired on all clients
        public event Action<ulong> OnTurnEnded;
        public event Action<ulong> OnSentToJail;      // third doubles
        public event Action        OnTimerExpired;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            activePlayerId.OnValueChanged += (_, id) => OnTurnBegan?.Invoke(id);
        }

        // ── Server API ───────────────────────────────────────────────────

        /// <summary>Set the ordered player list (called once by GameManager.StartGame).</summary>
        public void SetPlayerOrder(List<ulong> orderedIds)
        {
            if (!IsServer) return;
            playerOrder = new List<ulong>(orderedIds);
            Debug.Log("[TurnManager] Player order set: " + string.Join(", ", playerOrder));
        }

        /// <summary>Begin a new turn for the given client.</summary>
        public void BeginTurn(ulong playerId)
        {
            if (!IsServer) return;

            activePlayerId.Value = playerId;
            doublesCount.Value   = 0;
            turnTimer.Value      = turnTimeLimit;
            timerRunning         = true;

            Debug.Log($"[TurnManager] Turn started for client {playerId}. Timer: {turnTimeLimit}s");
        }

        /// <summary>Call after a doubles roll. Returns true if this is the 3rd doubles (→ jail).</summary>
        public bool RegisterDoublesRoll()
        {
            if (!IsServer) return false;

            doublesCount.Value++;
            Debug.Log($"[TurnManager] Doubles #{doublesCount.Value} for client {activePlayerId.Value}");

            if (doublesCount.Value >= 3)
            {
                Debug.Log("[TurnManager] Third doubles — sending player to jail!");
                timerRunning = false;
                OnSentToJail?.Invoke(activePlayerId.Value);
                AdvanceToNextPlayer();
                return true;
            }
            return false;
        }

        /// <summary>Explicitly end the current turn and advance to next player.</summary>
        public void EndTurn()
        {
            if (!IsServer) return;

            timerRunning = false;
            ulong ended  = activePlayerId.Value;
            Debug.Log($"[TurnManager] EndTurn called for client {ended}.");
            OnTurnEnded?.Invoke(ended);
            AdvanceToNextPlayer();
        }

        /// <summary>Remove a player from turn order (bankruptcy).</summary>
        public void RemovePlayer(ulong clientId)
        {
            if (!IsServer) return;
            playerOrder.Remove(clientId);
            Debug.Log($"[TurnManager] Player {clientId} removed from turn order. Remaining: {playerOrder.Count}");

            // Clamp turn index in case we removed the last entry
            if (playerOrder.Count > 0)
                turnIndex.Value = turnIndex.Value % playerOrder.Count;
        }

        // ── Timer (server Update) ────────────────────────────────────────
        private void Update()
        {
            if (!IsServer || !timerRunning) return;

            turnTimer.Value -= Time.deltaTime;
            if (turnTimer.Value <= 0f)
            {
                turnTimer.Value = 0f;
                timerRunning    = false;
                Debug.Log("[TurnManager] Turn timer expired — auto-ending turn.");
                OnTimerExpired?.Invoke();
                EndTurn();
            }
        }

        // ── Internal ─────────────────────────────────────────────────────
        private void AdvanceToNextPlayer()
        {
            if (playerOrder.Count == 0)
            {
                Debug.LogWarning("[TurnManager] No players in order list.");
                return;
            }

            turnIndex.Value     = (turnIndex.Value + 1) % playerOrder.Count;
            ulong nextId        = playerOrder[turnIndex.Value];
            Debug.Log($"[TurnManager] Advancing to player index {turnIndex.Value} — ClientId: {nextId}");
            BeginTurn(nextId);
        }
    }
}
