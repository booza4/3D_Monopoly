using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    public class GameManager : NetworkBehaviour
    {
        public static GameManager Instance { get; private set; }

        [Header("References")]
        [SerializeField] private GameStateMachine      stateMachine;
        [SerializeField] private TurnManager           turnManager;
        [SerializeField] private Board.BoardManager    boardManager;
        [SerializeField] private Board.DiceController  diceController;

        private NetworkVariable<int>  playersRemaining = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool> gameStarted      = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly Dictionary<ulong, Player.PlayerData> playerDataMap = new();
        private readonly List<ulong> activePlayers = new();
        private int  consecutiveDoubles  = 0;
        private bool isJailRoll          = false;
        private bool lastRollWasDoubles  = false;
        private bool movementInProgress  = false;

        public bool  GameStarted      => gameStarted.Value;
        public int   PlayersRemaining => playersRemaining.Value;

        public event Action<ulong>  OnPlayerEliminated;
        public event Action<ulong>  OnGameOver;
        public event Action<string> OnGameOverMessage;

        /// <summary>
        /// Null-safe 싱글턴 접근자. Instance가 null이면 씬에서 자동 탐색.
        /// GameManager.Instance 대신 이 메서드를 사용하면 타이밍 이슈를 방지할 수 있다.
        /// </summary>
        public static GameManager GetInstance()
        {
            if (Instance != null) return Instance;
            Instance = FindFirstObjectByType<GameManager>();
            if (Instance != null)
                Debug.Log("[GameManager] GetInstance: FindFirstObjectByType 폴백으로 인스턴스 복구 완료.");
            return Instance;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public override void OnNetworkSpawn()
        {
            if (!IsServer) return;

            stateMachine.OnTurnStart     += HandleTurnStart;
            stateMachine.OnRollDice      += HandleRollDice;
            stateMachine.OnTileAction    += HandleTileAction;
            stateMachine.OnCheckBankrupt += HandleCheckBankrupt;
            stateMachine.OnPostTurn      += HandlePostTurn;
            stateMachine.OnGameOver      += HandleGameOverState;

            turnManager.OnTurnBegan += _ => consecutiveDoubles = 0;
            turnManager.OnTurnEnded += _ => Debug.Log("[GameManager] 턴 종료 이벤트 수신.");
        }

        public override void OnNetworkDespawn()
        {
            if (!IsServer) return;
            stateMachine.OnTurnStart     -= HandleTurnStart;
            stateMachine.OnRollDice      -= HandleRollDice;
            stateMachine.OnTileAction    -= HandleTileAction;
            stateMachine.OnCheckBankrupt -= HandleCheckBankrupt;
            stateMachine.OnPostTurn      -= HandlePostTurn;
            stateMachine.OnGameOver      -= HandleGameOverState;
        }

        public void RegisterPlayer(ulong clientId, Player.PlayerData data)
        {
            if (!IsServer) return;
            if (!playerDataMap.ContainsKey(clientId))
            {
                playerDataMap[clientId] = data;
                activePlayers.Add(clientId);
                playersRemaining.Value = activePlayers.Count;

                if (!gameStarted.Value && activePlayers.Count >= 2)
                    _ = AutoStartAfterDelayAsync(0.5f, destroyCancellationToken);
            }
        }

        private async Awaitable AutoStartAfterDelayAsync(float delay, CancellationToken token)
        {
            try
            {
                await Awaitable.WaitForSecondsAsync(delay, token);
                if (!gameStarted.Value && activePlayers.Count >= 2)
                    StartGame();
            }
            catch (OperationCanceledException) {}
        }

        public void StartGame()
        {
            if (!IsServer) return;
            if (gameStarted.Value) return;

            gameStarted.Value = true;

            var order = activePlayers.OrderBy(_ => UnityEngine.Random.value).ToList();
            turnManager.SetPlayerOrder(order);

            stateMachine.TransitionTo(GameState.TurnStart);
        }

        public void ProcessDiceResult(int die1, int die2, bool isDoubles, ulong rollerClientId)
        {
            if (!IsServer) return;

            int totalSteps = die1 + die2;
            ulong activeId = turnManager.ActivePlayerId;

            if (isJailRoll)
            {
                isJailRoll = false;
                HandleJailDiceResult(activeId, totalSteps, isDoubles);
                return;
            }

            movementInProgress = true;
            stateMachine.TransitionTo(GameState.MoveToken);

            var token = GetTokenForPlayer(activeId);
            if (token == null)
            {
                OnMovementComplete(isDoubles);
                return;
            }

            BeginTokenMovement(activeId, token, totalSteps, isDoubles);
        }

        public void OnMovementComplete(bool isDoubles)
        {
            if (!IsServer) return;
            if (!movementInProgress) return;
            movementInProgress = false;

            if (isDoubles)
            {
                consecutiveDoubles++;
                if (consecutiveDoubles >= 3)
                {
                    consecutiveDoubles = 0;
                    lastRollWasDoubles = false;
                    ulong currentId = turnManager.ActivePlayerId;
                    SendPlayerToJail(currentId);
                    NotifyMovementCompleteClientRpc();
                    turnManager.EndTurnFromServer(currentId);
                    stateMachine.TransitionTo(GameState.TurnStart);
                    return;
                }
                lastRollWasDoubles = true;
            }
            else
            {
                lastRollWasDoubles = false;
            }

            NotifyMovementCompleteClientRpc();
            stateMachine.TransitionTo(GameState.TileAction);
        }

        public void EndCurrentTurn()
        {
            if (!IsServer) return;

            if (lastRollWasDoubles)
            {
                lastRollWasDoubles = false;
                stateMachine.TransitionTo(GameState.RollDice);
                return;
            }

            stateMachine.TransitionTo(GameState.CheckBankrupt);
        }

        public void EliminatePlayer(ulong clientId)
        {
            if (!IsServer) return;
            if (!activePlayers.Contains(clientId)) return;

            activePlayers.Remove(clientId);
            turnManager.RemovePlayer(clientId);
            playersRemaining.Value = activePlayers.Count;

            OnPlayerEliminated?.Invoke(clientId);
            NotifyEliminationClientRpc(clientId);
            CheckWinCondition();
        }

        public Player.PlayerData GetPlayerData(ulong clientId) => playerDataMap.TryGetValue(clientId, out var d) ? d : null;

        private void HandleTurnStart()
        {
            if (!IsServer) return;

            ulong activeId = turnManager.ActivePlayerId;
            var playerData = GetPlayerData(activeId);

            if (playerData != null && playerData.IsInJail)
            {
                isJailRoll = true;
                stateMachine.TransitionTo(GameState.RollDice);
                return;
            }

            isJailRoll = false;
            stateMachine.TransitionTo(GameState.RollDice);
        }

        private void HandleRollDice()
        {
            if (!IsServer) return;
            NotifyRollDicePhaseClientRpc(turnManager.ActivePlayerId);
        }

        private void HandleJailDiceResult(ulong playerId, int totalSteps, bool isDoubles)
        {
            var playerData = GetPlayerData(playerId);
            var token = GetTokenForPlayer(playerId);

            if (isDoubles)
            {
                ReleaseFromJail(playerId);
                movementInProgress = true;
                stateMachine.TransitionTo(GameState.MoveToken);
                if (token != null) BeginTokenMovement(playerId, token, totalSteps, false);
                else OnMovementComplete(false);
                return;
            }

            bool freed = playerData.TickJailTurn();
            if (freed)
            {
                playerData.TryDeductMoney(50);
                ReleaseFromJail(playerId);
                movementInProgress = true;
                stateMachine.TransitionTo(GameState.MoveToken);
                if (token != null) BeginTokenMovement(playerId, token, totalSteps, false);
                else OnMovementComplete(false);
            }
            else
            {
                stateMachine.TransitionTo(GameState.CheckBankrupt);
            }
        }

        private void ReleaseFromJail(ulong clientId)
        {
            var playerData = GetPlayerData(clientId);
            var token = GetTokenForPlayer(clientId);
            if (playerData != null)
            {
                while (playerData.JailTurnsRemaining > 0) playerData.TickJailTurn();
            }
            token?.SetJailStatus(false);
        }

        private void BeginTokenMovement(ulong playerId, Player.PlayerToken token, int totalSteps, bool isDoubles)
        {
            var movement = token.GetComponent<Player.PlayerMovement>();
            if (movement != null)
            {
                bool doublesCapture = isDoubles;
                bool arrived = false;
                System.Action<int> onArrived = null;
                onArrived = (tileIndex) =>
                {
                    if (arrived) return;
                    arrived = true;
                    movement.OnArrivedAtTile -= onArrived;
                    
                    Vector3 pos = token.transform.position;
                    token.SyncPositionClientRpc(pos.x, pos.y, pos.z);

                    if (boardManager != null)
                        boardManager.ProcessPlayerLanding(playerId, tileIndex);

                    OnMovementComplete(doublesCapture);
                };
                movement.OnArrivedAtTile += onArrived;

                _ = MovementSafetyTimeoutAsync(movement, onArrived, doublesCapture, playerId, token, 15f, destroyCancellationToken);
            }
            else
            {
                OnMovementComplete(isDoubles);
                return;
            }

            token.MoveBySteps(totalSteps);
        }

        private void HandleTileAction()
        {
            if (!IsServer) return;
            var token = GetTokenForPlayer(turnManager.ActivePlayerId);
            int tileIndex = token != null ? token.CurrentTileIndex : -1;
            var tile = boardManager != null ? boardManager.GetTile(tileIndex) : null;

            if (tile == null)
            {
                EndCurrentTurn();
                return;
            }

            EndCurrentTurn();
        }

        private void HandleCheckBankrupt()
        {
            if (!IsServer) return;
            ulong activeId = turnManager.ActivePlayerId;
            var playerData = GetPlayerData(activeId);

            if (playerData == null)
            {
                stateMachine.TransitionTo(GameState.PostTurn);
                return;
            }

            if (playerData.Money <= 0)
            {
                EliminatePlayer(activeId);
                if (activePlayers.Count > 1) stateMachine.TransitionTo(GameState.PostTurn);
            }
            else
            {
                stateMachine.TransitionTo(GameState.PostTurn);
            }
        }

        private void HandlePostTurn()
        {
            if (!IsServer) return;
            turnManager.EndTurnFromServer(turnManager.ActivePlayerId);
            stateMachine.TransitionTo(GameState.TurnStart);
        }

        private void HandleGameOverState()
        {
            if (activePlayers.Count > 0)
            {
                ulong winner = activePlayers[0];
                OnGameOver?.Invoke(winner);
                NotifyGameOverClientRpc(winner);
            }
        }

        private void SendPlayerToJail(ulong clientId)
        {
            if (!IsServer) return;
            var data = GetPlayerData(clientId);
            var token = GetTokenForPlayer(clientId);
            data?.SendToJail();
            token?.SetJailStatus(true);
            token?.SetTileIndex(10);
            token?.ForceSnapToJailClientRpc();
        }

        private void CheckWinCondition()
        {
            if (!IsServer) return;
            if (activePlayers.Count <= 1) stateMachine.TransitionTo(GameState.GameOver);
        }

        private async Awaitable MovementSafetyTimeoutAsync(
            Player.PlayerMovement movement,
            System.Action<int> onArrived,
            bool isDoubles,
            ulong activeId,
            Player.PlayerToken token,
            float timeout,
            CancellationToken tokenSource)
        {
            try
            {
                float startWait = 0f;
                while (startWait < 2f)
                {
                    if (movement.IsMoving) break;
                    startWait += Time.deltaTime;
                    await Awaitable.NextFrameAsync(tokenSource);
                }

                if (!movement.IsMoving)
                {
                    movement.OnArrivedAtTile -= onArrived;
                    int tileIdxEarly = token.CurrentTileIndex;
                    movement.SnapToTile(tileIdxEarly);
                    Vector3 posEarly = token.transform.position;
                    token.SyncPositionClientRpc(posEarly.x, posEarly.y, posEarly.z);
                    if (boardManager != null) boardManager.ProcessPlayerLanding(activeId, tileIdxEarly);
                    OnMovementComplete(isDoubles);
                    return;
                }

                float elapsed = 0f;
                while (elapsed < timeout)
                {
                    if (!movement.IsMoving) return;
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(tokenSource);
                }

                movement.OnArrivedAtTile -= onArrived;
                int tileIdx = token.CurrentTileIndex;
                movement.SnapToTile(tileIdx);
                Vector3 pos = token.transform.position;
                token.SyncPositionClientRpc(pos.x, pos.y, pos.z);

                if (boardManager != null) boardManager.ProcessPlayerLanding(activeId, tileIdx);
                OnMovementComplete(isDoubles);
            }
            catch (OperationCanceledException) {}
        }

        private Player.PlayerToken GetTokenForPlayer(ulong clientId)
        {
            if (NetworkManager.Singleton == null || NetworkManager.Singleton.SpawnManager == null) return null;
            var nObj = NetworkManager.Singleton.SpawnManager.GetPlayerNetworkObject(clientId);
            return nObj != null ? nObj.GetComponent<Player.PlayerToken>() : null;
        }

        [ClientRpc]
        private void NotifyRollDicePhaseClientRpc(ulong activePlayerId)
        {
            GameplayUIManager.Instance?.OnRollDicePhase(activePlayerId);
        }

        [ClientRpc]
        private void NotifyMovementCompleteClientRpc()
        {
            GameplayUIManager.Instance?.OnTokenMovementComplete();
        }

        [ClientRpc]
        private void NotifyEliminationClientRpc(ulong eliminatedClientId) {}

        [ClientRpc]
        private void NotifyGameOverClientRpc(ulong winnerClientId)
        {
            OnGameOverMessage?.Invoke($"Player {winnerClientId} wins!");
        }
    }
}