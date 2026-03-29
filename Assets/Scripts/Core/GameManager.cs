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
        [SerializeField] private GameStateMachine      stateMachine;
        [SerializeField] private TurnManager           turnManager;
        [SerializeField] private Board.BoardManager    boardManager;
        [SerializeField] private Board.DiceController  diceController;

        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<int>  playersRemaining = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool> gameStarted      = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Server-local state ───────────────────────────────────────────
        private readonly Dictionary<ulong, Player.PlayerData> playerDataMap = new();
        private readonly List<ulong> activePlayers = new();
        private int consecutiveDoubles = 0;   // 연속 더블 카운터 (3회 = 감옥)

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

            // TurnManager 이벤트 구독 (TurnManager에 정의된 것만)
            turnManager.OnTurnBegan  += _ => consecutiveDoubles = 0;  // 새 턴 시작 시 더블 카운터 초기화
            turnManager.OnTurnEnded  += _ => Debug.Log("[GameManager] 턴 종료 이벤트 수신.");

            // ── KEY: connect dice roll results to player movement ──
            // DiceController is a NetworkBehaviour — it may not be spawned yet when
            // OnNetworkSpawn runs on the server. We try immediately, and if it fails
            // we kick off a deferred coroutine that retries every frame until found.
            TrySubscribeDiceController();
            if (diceController == null)
            {
                Debug.LogWarning("[GameManager] DiceController not ready yet — starting deferred subscription.");
                StartCoroutine(DeferredDiceControllerSubscription());
            }

            Debug.Log("[GameManager] Spawned as Host.");
        }

        public override void OnNetworkDespawn()
        {
            if (!IsServer) return;
            stateMachine.OnTurnStart  -= HandleTurnStart;
            stateMachine.OnPostTurn   -= HandlePostTurn;
            stateMachine.OnGameOver   -= HandleGameOverState;

            if (diceController != null)
            {
                diceController.OnDiceRolled -= HandleDiceRolled;
                diceController = null;
            }
        }

        // ── DiceController subscription helpers ────────────────────────

        /// <summary>
        /// One attempt to locate and subscribe to DiceController.
        /// Safe to call multiple times — guards against double-subscription.
        /// </summary>
        private void TrySubscribeDiceController()
        {
            if (diceController != null) return;   // already subscribed

            // 1) Inspector reference
            // 2) Scene search (works only after the NetworkObject is spawned)
            var found = diceController != null
                ? diceController
                : FindFirstObjectByType<Board.DiceController>();

            if (found == null) return;   // not spawned yet — caller will retry

            diceController = found;
            diceController.OnDiceRolled += HandleDiceRolled;
            Debug.Log($"[GameManager] ✔ Subscribed to DiceController.OnDiceRolled (object: '{diceController.gameObject.name}').");
        }

        /// <summary>
        /// Retries every frame until DiceController is found and subscribed.
        /// Gives up after a generous timeout so it doesn't run forever.
        /// </summary>
        private System.Collections.IEnumerator DeferredDiceControllerSubscription()
        {
            float timeout = 15f;
            float elapsed = 0f;

            while (diceController == null && elapsed < timeout)
            {
                TrySubscribeDiceController();

                if (diceController != null)
                {
                    Debug.Log($"[GameManager] Deferred subscription succeeded after {elapsed:F2}s.");
                    yield break;
                }

                elapsed += Time.deltaTime;
                yield return null;
            }

            if (diceController == null)
                Debug.LogError("[GameManager] ✖ DiceController not found after " + timeout +
                               "s — dice→movement pipeline is BROKEN. " +
                               "Make sure DiceController is in the scene and is a spawned NetworkObject.");
        }

        /// <summary>
        /// Called by DiceController from its own OnNetworkSpawn so GameManager
        /// can subscribe immediately without waiting for the deferred coroutine.
        /// </summary>
        public void NotifyDiceControllerReady(Board.DiceController dc)
        {
            if (!IsServer) return;
            if (diceController != null) return;   // already set — nothing to do

            diceController = dc;
            diceController.OnDiceRolled += HandleDiceRolled;
            Debug.Log($"[GameManager] ✔ Subscribed via NotifyDiceControllerReady ('{dc.gameObject.name}').");
        }

        // ── Public API ───────────────────────────────────────────────────────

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

                // Client가 합류한 뒤에야 게임 시작 — 1명만 있을 때는 대기
                // (TurnManager.AutoInitPlayerOrder 역시 Count < 2 를 기다리므로 타이밍이 맞아야 함)
                if (!gameStarted.Value && activePlayers.Count >= 2)
                {
                    StartCoroutine(AutoStartAfterDelay(0.5f));
                }
            }
        }

        private System.Collections.IEnumerator AutoStartAfterDelay(float delay)
        {
            Debug.Log($"[GameManager] Auto-start in {delay}s… ({activePlayers.Count}명 등록됨)");
            yield return new WaitForSeconds(delay);
            // TurnManager.AutoInitPlayerOrder가 BeginTurn을 이미 호출했으면
            // (GameInProgress == true) 일 가능성이 있지만, StartGame은
            // gameStarted.Value flag만 지치므로 중복 호출을 방지한다.
            if (!gameStarted.Value && activePlayers.Count >= 2)
                StartGame();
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
        /// 이동 완료 후 호출. 더블이면 추가 굴림, 아니면 즉시 턴 종료.
        /// ※ TileAction 상태를 거치면 핸들러가 없어 FSM이 멈추므로 직접 전환한다.
        ///   칸 이벤트(임대료, 부동산)가 구현되면 TileAction 경로를 추가할 것.
        /// </summary>
        public void OnMovementComplete(bool isDoubles)
        {
            if (!IsServer) return;
            Debug.Log($"[GameManager] Movement complete. IsDoubles={isDoubles}");

            if (isDoubles)
            {
                consecutiveDoubles++;
                Debug.Log($"[GameManager] 더블! 연속 횟수: {consecutiveDoubles}");

                if (consecutiveDoubles >= 3)
                {
                    // 3연속 더블 → 감옥
                    consecutiveDoubles = 0;
                    ulong currentId = turnManager.ActivePlayerId;
                    Debug.Log($"[GameManager] 3연속 더블 — 플레이어 {currentId} 감옥 이동.");
                    SendPlayerToJail(currentId);
                    turnManager.EndTurnFromServer(currentId);
                    stateMachine.TransitionTo(GameState.TurnStart);
                    return;
                }

                // 더블 성공 (3회 미만) → 추가 굴림 허용
                Debug.Log("[GameManager] Doubles — granting extra roll.");
                stateMachine.TransitionTo(GameState.RollDice);
                return;
            }

            // 일반 이동 완료 → 즉시 턴 종료 (TileAction 핸들러 미구현 상태)
            Debug.Log("[GameManager] 이동 완료 → 즉시 턴 종료.");
            turnManager.EndTurnFromServer(turnManager.ActivePlayerId);
            stateMachine.TransitionTo(GameState.TurnStart);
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

        /// <summary>
        /// SERVER-ONLY: Called when DiceController finishes its animation on all clients.
        /// Finds the active player's token and commands it to move.
        /// </summary>
        private void HandleDiceRolled(int die1, int die2, bool isDoubles, ulong rollerClientId)
        {
            if (!IsServer) return;

            int totalSteps = die1 + die2;
            ulong activeId = turnManager.ActivePlayerId;

            Debug.Log($"[GameManager] Dice rolled: {die1}+{die2}={totalSteps} (doubles={isDoubles}) for client {activeId}");

            // Transition FSM to MoveToken so other systems know the token is in motion
            stateMachine.TransitionTo(GameState.MoveToken);

            // Find the active player's PlayerToken and command movement
            var token = GetTokenForPlayer(activeId);
            if (token == null)
            {
                Debug.LogError($"[GameManager] No PlayerToken found for client {activeId}!");
                OnMovementComplete(isDoubles);
                return;
            }

            // Subscribe to movement-complete callback (one-shot)
            var movement = token.GetComponent<Player.PlayerMovement>();
            if (movement != null)
            {
                // Use a local capture to make this a one-shot callback
                bool doublesCapture = isDoubles;
                bool arrived = false;
                System.Action<int> onArrived = null;
                onArrived = (tileIndex) =>
                {
                    if (arrived) return; // guard against double-fire
                    arrived = true;
                    movement.OnArrivedAtTile -= onArrived;
                    Debug.Log($"[GameManager] Player {activeId} arrived at tile {tileIndex}.");

                    // Sync final world position to all clients for visual consistency
                    Vector3 pos = token.transform.position;
                    token.SyncPositionClientRpc(pos.x, pos.y, pos.z);

                    // Process landing (rent, property, chance, etc.)
                    if (boardManager != null)
                        boardManager.ProcessPlayerLanding(activeId, tileIndex);

                    OnMovementComplete(doublesCapture);
                };
                movement.OnArrivedAtTile += onArrived;

                // Safety timeout: if OnArrivedAtTile never fires, force completion
                StartCoroutine(MovementSafetyTimeout(movement, onArrived, doublesCapture, activeId, token, 15f));
            }
            else
            {
                Debug.LogError($"[GameManager] No PlayerMovement on token for client {activeId}!");
                OnMovementComplete(isDoubles);
                return;
            }

            // ── DIAGNOSTIC: log token state before commanding movement ──
            var tokenMove = token.GetComponent<Player.PlayerMovement>();
            Debug.Log($"[GameManager] ▶ Calling MoveBySteps({totalSteps}) on token for client {activeId}. " +
                      $"Token={token.gameObject.name}, " +
                      $"movement={(tokenMove == null ? "NULL" : "OK")}, " +
                      $"HasWaypoints={(tokenMove != null ? tokenMove.HasWaypoints.ToString() : "N/A")}, " +
                      $"IsMoving={(tokenMove != null ? tokenMove.IsMoving.ToString() : "N/A")}, " +
                      $"currentTile={token.CurrentTileIndex}");

            token.MoveBySteps(totalSteps);
        }

        private void HandlePostTurn()
        {
            if (!IsServer) return;
            // EndTurnFromServer는 OnMovementComplete에서 이미 호출됨.
            // PostTurn 상태가 혹시라도 활성화되면 TurnStart만 발화한다.
            Debug.Log("[GameManager] FSM → PostTurn → TurnStart.");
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

        /// <summary>
        /// Safety net: if OnArrivedAtTile doesn't fire within the timeout,
        /// force-complete the movement so the game doesn't deadlock.
        /// </summary>
        private System.Collections.IEnumerator MovementSafetyTimeout(
            Player.PlayerMovement movement,
            System.Action<int> onArrived,
            bool isDoubles,
            ulong activeId,
            Player.PlayerToken token,
            float timeout)
        {
            // ── BUG FIX: Wait for movement to actually START before polling IsMoving.
            // MoveBySteps → AnimateMovementClientRpc → MoveToTile runs on the next frame
            // via ClientRpc dispatch. Without this wait the first IsMoving check sees false
            // and the coroutine exits immediately, killing the safety net.
            float startWait = 0f;
            while (startWait < 1f)               // wait up to 1 second for IsMoving == true
            {
                if (movement.IsMoving) break;
                startWait += Time.deltaTime;
                yield return null;
            }

            if (!movement.IsMoving)
            {
                // Movement never started — log and bail out gracefully
                Debug.LogWarning($"[GameManager] SafetyTimeout: movement never started for client {activeId} " +
                                 $"(IsMoving still false after {startWait:F2}s). " +
                                 "Check: AnimateMovementClientRpc fired? HasWaypoints? DeferredAnimation?");
                // Still need to unsubscribe and advance state to avoid deadlock
                movement.OnArrivedAtTile -= onArrived;
                int tileIdxEarly = token.CurrentTileIndex;
                movement.SnapToTile(tileIdxEarly);
                Vector3 posEarly = token.transform.position;
                token.SyncPositionClientRpc(posEarly.x, posEarly.y, posEarly.z);
                if (boardManager != null)
                    boardManager.ProcessPlayerLanding(activeId, tileIdxEarly);
                OnMovementComplete(isDoubles);
                yield break;
            }

            // Movement is running — now wait for it to finish (or timeout)
            float elapsed = 0f;
            while (elapsed < timeout)
            {
                // If movement finished normally, this coroutine is no longer needed
                if (!movement.IsMoving)
                    yield break;

                elapsed += Time.deltaTime;
                yield return null;
            }

            // Timed out — force completion
            Debug.LogError($"[GameManager] Movement safety timeout ({timeout}s) for client {activeId}! Forcing completion.");
            movement.OnArrivedAtTile -= onArrived;

            int tileIdx = token.CurrentTileIndex;

            // Snap to correct position
            movement.SnapToTile(tileIdx);
            Vector3 pos = token.transform.position;
            token.SyncPositionClientRpc(pos.x, pos.y, pos.z);

            if (boardManager != null)
                boardManager.ProcessPlayerLanding(activeId, tileIdx);

            OnMovementComplete(isDoubles);
        }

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
