using System;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    public enum GameState
    {
        LobbyWaiting,
        TurnStart,
        RollDice,
        MoveToken,
        TileAction,
        PostTurn,
        CheckBankrupt,
        Bankruptcy,
        GameOver
    }

    /// <summary>
    /// Finite state machine controlling game phase transitions.
    /// NetworkVariable<GameState> is Server-write / Everyone-read, keeping
    /// all clients in lock-step with the authoritative host.
    /// </summary>
    public class GameStateMachine : NetworkBehaviour
    {
        // ── NetworkVariable ──────────────────────────────────────────────
        private NetworkVariable<GameState> currentState = new NetworkVariable<GameState>(
            GameState.LobbyWaiting,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

        public GameState CurrentState => currentState.Value;

        // ── Events (local — subscribed by GameManager, UI, subsystems) ───
        public event Action<GameState, GameState> OnStateChanged; // (prev, next)
        public event Action OnTurnStart;
        public event Action OnRollDice;
        public event Action OnMoveToken;
        public event Action OnTileAction;
        public event Action OnCheckBankrupt;
        public event Action OnPostTurn;
        public event Action OnGameOver;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            currentState.OnValueChanged += HandleStateChanged;
            Debug.Log("[FSM] Spawned. Initial state: " + currentState.Value);
        }

        public override void OnNetworkDespawn()
        {
            currentState.OnValueChanged -= HandleStateChanged;
        }

        // ── Public API — call from Host/Server only ──────────────────────
        /// <summary>Transition to a new state. Logs and fires change events on all clients.</summary>
        public void TransitionTo(GameState newState)
        {
            if (!IsServer)
            {
                Debug.LogWarning("[FSM] TransitionTo called on non-server — ignored.");
                return;
            }

            if (currentState.Value == newState)
            {
                Debug.LogWarning($"[FSM] Already in state {newState} — forcing re-entry.");
                // Force re-entry by firing events directly
                HandleStateChanged(newState, newState);
                return;
            }

            Debug.Log($"[FSM] {currentState.Value} → {newState}");
            currentState.Value = newState;
        }

        // ── Callback (fires on every client when NetworkVariable changes) ─
        private void HandleStateChanged(GameState previous, GameState next)
        {
            Debug.Log($"[FSM] State changed: {previous} → {next}");
            OnStateChanged?.Invoke(previous, next);

            switch (next)
            {
                case GameState.TurnStart:   OnTurnStart?.Invoke();  break;
                case GameState.RollDice:    OnRollDice?.Invoke();   break;
                case GameState.MoveToken:   OnMoveToken?.Invoke();  break;
                case GameState.TileAction:     OnTileAction?.Invoke();    break;
                case GameState.CheckBankrupt:  OnCheckBankrupt?.Invoke(); break;
                case GameState.PostTurn:       OnPostTurn?.Invoke();      break;
                case GameState.GameOver:    OnGameOver?.Invoke();   break;
            }
        }
    }
}
