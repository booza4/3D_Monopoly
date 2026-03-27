using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    /// <summary>
    /// Top-level game orchestrator. Runs on the Host; manages player registration,
    /// state-machine transitions, and win/bankruptcy conditions.
    /// </summary>
    public class GameManager : NetworkBehaviour
    {
        // ── Singleton ────────────────────────────────────────────────────
        public static GameManager Instance { get; private set; }

        // ── Inspector ────────────────────────────────────────────────────
        [Header("References")]
        [SerializeField] private GameStateMachine stateMachine;
        [SerializeField] private TurnManager      turnManager;
        [SerializeField] private Board.BoardManager boardManager;

        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<int>  playersRemaining = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool> gameStarted      = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Server-local state ───────────────────────────────────────────
        private readonly Dictionary<ulong, Player.PlayerData> playerDataMap = new();
        private readonly List<ulong> activePlayers = new();

        // ── Public reads ─────────────────────────────────────────────────
        public bool  GameStarted      => gameStarted.Value;
        public int   PlayersRemaining => playersRemaining.Value;

        // ── Events (local) ───────────────────────────────────────────────
        public event Action<ulong>        OnPlayerEliminated;
        public event Action<ulong>        OnGameOver;           // winner clientId
        public event Action<string>       OnGameOverMessage;

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public override void OnNetworkSpawn()
        {
            if (!IsServer) return;

            // Subscribe to FSM events
            stateMachine.OnTurnStart  += HandleTurnStart;
            stateMachine.OnPostTurn   += HandlePostTurn;
            stateMachine.OnGameOver   += HandleGameOverState;

            // Subscribe to TurnManager so we can progress states
            turnManager.OnSentToJail += SendPlayerToJail;
            turnManager.OnTimerExpired += () =>
                Debug.Log("[GameManager] Turn timer expired — TurnManager already handled auto-advance.");

            Debug.Log("[GameManager] Spawned as Host.");
        }

        public override void OnNetworkDespawn()
        {
            if (!IsServer) return;
            stateMachine.OnTurnStart  -= HandleTurnStart;
            stateMachine.OnPostTurn   -= HandlePostTurn;
            stateMachine.OnGameOver   -= HandleGameOverState;
        }

        // ── Public API ───────────────────────────────────────────────────

        /// <summary>Register a PlayerData component for a connected client.</summary>
        public void RegisterPlayer(ulong clientId, Player.PlayerData data)
        {
            if (!IsServer) return;
            if (!playerDataMap.ContainsKey(clientId))
            {
                playerDataMap[clientId] = data;
                activePlayers.Add(clientId);
                playersRemaining.Value = activePlayers.Count;
                Debug.Log($"[GameManager] Registered player {clientId}. Total: {activePlayers.Count}");
            }
        }

        /// <summary>Transition from Lobby to active gameplay.</summary>
        public void StartGame()
        {
            if (!IsServer) return;
            if (gameStarted.Value)
            {
                Debug.LogWarning("[GameManager] StartGame called but game already started.");
                return;
            }

            Debug.Log("[GameManager] Starting game with " + activePlayers.Count + " player(s).");
            gameStarted.Value = true;

            // Shuffle player order (simple random for fairness)
            var order = activePlayers.OrderBy(_ => UnityEngine.Random.value).ToList();
            turnManager.SetPlayerOrder(order);

            stateMachine.TransitionTo(GameState.TurnStart);
        }

        /// <summary>
        /// Called by DiceController after movement is complete to advance the state.
        /// Doubles grant an extra roll; otherwise move to TileAction.
        /// </summary>
        public void OnMovementComplete(bool isDoubles)
        {
            if (!IsServer) return;
            Debug.Log($"[GameManager] Movement complete. IsDoubles={isDoubles}");

            if (isDoubles)
            {
                bool jailed = turnManager.RegisterDoublesRoll();
                if (!jailed)
                {
                    Debug.Log("[GameManager] Doubles — granting extra roll.");
                    stateMachine.TransitionTo(GameState.RollDice);
                    return;
                }
                // Jailed is handled inside TurnManager — it will BeginTurn for next player
                return;
            }

            stateMachine.TransitionTo(GameState.TileAction);
        }

        /// <summary>
        /// Called by tile-action handlers once the tile effect is resolved.
        /// Advances to CheckBankrupt → PostTurn → next TurnStart.
        /// </summary>
        public void EndCurrentTurn()
        {
            if (!IsServer) return;
            Debug.Log("[GameManager] EndCurrentTurn called.");
            stateMachine.TransitionTo(GameState.CheckBankrupt);
        }

        /// <summary>Eliminate a bankrupt player and check win condition.</summary>
        public void EliminatePlayer(ulong clientId)
        {
            if (!IsServer) return;
            if (!activePlayers.Contains(clientId)) return;

            activePlayers.Remove(clientId);
            turnManager.RemovePlayer(clientId);
            playersRemaining.Value = activePlayers.Count;

            Debug.Log($"[GameManager] Player {clientId} eliminated. Remaining: {activePlayers.Count}");
            OnPlayerEliminated?.Invoke(clientId);
            NotifyEliminationClientRpc(clientId);

            CheckWinCondition();
        }

        /// <summary>Retrieve PlayerData for a client (server-side).</summary>
        public Player.PlayerData GetPlayerData(ulong clientId) =>
            playerDataMap.TryGetValue(clientId, out var d) ? d : null;

        // ── FSM Handlers (server) ────────────────────────────────────────
        private void HandleTurnStart()
        {
            if (!IsServer) return;
            Debug.Log("[GameManager] FSM → TurnStart. Prompting active player to roll.");
            stateMachine.TransitionTo(GameState.RollDice);
        }

        private void HandlePostTurn()
        {
            if (!IsServer) return;
            Debug.Log("[GameManager] FSM → PostTurn. Ending turn via TurnManager.");
            turnManager.EndTurn();
            // TurnManager.BeginTurn triggers OnTurnBegan → GameManager gets next TurnStart
            stateMachine.TransitionTo(GameState.TurnStart);
        }

        private void HandleGameOverState()
        {
            if (activePlayers.Count > 0)
            {
                ulong winner = activePlayers[0];
                Debug.Log("[GameManager] Game over! Winner: " + winner);
                OnGameOver?.Invoke(winner);
                NotifyGameOverClientRpc(winner);
            }
        }

        private void SendPlayerToJail(ulong clientId)
        {
            if (!IsServer) return;
            var data = GetPlayerData(clientId);
            if (data != null)
            {
                Debug.Log($"[GameManager] Sending player {clientId} to jail (3 doubles).");
                // Tile index 10 = Jail in standard Monopoly layout
                var token = GetTokenForPlayer(clientId);
                token?.SetJailStatus(true);
                token?.SetTileIndex(10);
            }
        }

        private void CheckWinCondition()
        {
            if (!IsServer) return;
            Debug.Log($"[GameManager] CheckWinCondition: {activePlayers.Count} player(s) left.");
            if (activePlayers.Count <= 1)
                stateMachine.TransitionTo(GameState.GameOver);
        }

        // ── Helpers ──────────────────────────────────────────────────────
        private Player.PlayerToken GetTokenForPlayer(ulong clientId)
        {
            if (NetworkManager.Singleton.SpawnManager.GetPlayerNetworkObject(clientId) is NetworkObject nObj)
                return nObj.GetComponent<Player.PlayerToken>();
            return null;
        }

        // ── ClientRpcs (notifications to all clients) ────────────────────
        [ClientRpc]
        private void NotifyEliminationClientRpc(ulong eliminatedClientId)
        {
            Debug.Log($"[GameManager] CLIENT: Player {eliminatedClientId} has been eliminated.");
        }

        [ClientRpc]
        private void NotifyGameOverClientRpc(ulong winnerClientId)
        {
            Debug.Log($"[GameManager] CLIENT: Game over! Winner is client {winnerClientId}.");
            OnGameOverMessage?.Invoke($"Player {winnerClientId} wins!");
        }
    }
}
