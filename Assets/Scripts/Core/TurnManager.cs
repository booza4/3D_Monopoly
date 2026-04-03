using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    public class TurnManager : NetworkBehaviour
    {
        public static TurnManager Instance { get; private set; }

        [Header("Settings")]
        [Tooltip("0 이하면 타이머 비활성화")]
        [SerializeField] private float turnTimeLimit = 60f;

        private NetworkVariable<ulong> activePlayerId = new NetworkVariable<ulong>(
            ulong.MaxValue,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private NetworkVariable<int> turnIndex = new NetworkVariable<int>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private List<ulong> playerOrder = new List<ulong>();
        private bool timerRunning;
        private float timerRemaining;
        private CancellationTokenSource _autoInitCts;

        public ulong ActivePlayerId => activePlayerId.Value;
        public bool IsMyTurn => NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && activePlayerId.Value == NetworkManager.Singleton.LocalClientId;
        public bool GameInProgress => activePlayerId.Value != ulong.MaxValue;

        public event Action<ulong> OnTurnBegan;
        public event Action<ulong> OnTurnEnded;

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public override void OnNetworkSpawn()
        {
            activePlayerId.OnValueChanged += OnActivePlayerChanged;

            if (IsServer)
            {
                _autoInitCts = new CancellationTokenSource();
                var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_autoInitCts.Token, destroyCancellationToken);
                _ = AutoInitPlayerOrderAsync(linkedCts.Token);
            }

            Debug.Log($"[TurnManager] Spawned. IsServer={IsServer}. ActivePlayer={activePlayerId.Value}");
        }

        public override void OnNetworkDespawn()
        {
            activePlayerId.OnValueChanged -= OnActivePlayerChanged;

            if (_autoInitCts != null)
            {
                _autoInitCts.Cancel();
                _autoInitCts.Dispose();
                _autoInitCts = null;
            }
        }

        private void OnDestroy()
        {
            if (_autoInitCts != null)
            {
                _autoInitCts.Cancel();
                _autoInitCts.Dispose();
                _autoInitCts = null;
            }
            if (Instance == this) Instance = null;
        }

        private async Awaitable AutoInitPlayerOrderAsync(CancellationToken token)
        {
            try
            {
                float waited = 0f;
                while (waited < 30f)
                {
                    if (this == null || !this.isActiveAndEnabled) return;
                    if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) return;

                    if (NetworkManager.Singleton.ConnectedClientsIds.Count >= 2) break;

                    waited += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                if (this == null || !this.isActiveAndEnabled) return;
                if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) return;

                await Awaitable.WaitForSecondsAsync(0.5f, token);

                if (this == null || !this.isActiveAndEnabled) return;
                if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) return;

                var ids = new List<ulong>(NetworkManager.Singleton.ConnectedClientsIds);
                if (ids.Count == 0)
                {
                    Debug.LogWarning("[TurnManager] AutoInit: ConnectedClientsIds가 비어 있음 — 취소.");
                    return;
                }

                SetPlayerOrder(ids);
                BeginTurn(playerOrder[0]);
                Debug.Log($"[TurnManager] AutoInit 완료: {playerOrder.Count}명 — 순서: " + string.Join(", ", playerOrder));
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[TurnManager] AutoInitPlayerOrderAsync 취소됨.");
            }
        }

        public void SetPlayerOrder(List<ulong> orderedIds)
        {
            if (!IsServer) return;
            playerOrder = new List<ulong>(orderedIds);
            turnIndex.Value = 0;
            Debug.Log("[TurnManager] 플레이어 순서: " + string.Join(", ", playerOrder));
        }

        public void BeginTurn(ulong playerId)
        {
            if (!IsServer) return;

            activePlayerId.Value = playerId;

            if (turnTimeLimit > 0f)
            {
                timerRemaining = turnTimeLimit;
                timerRunning = true;
            }

            Debug.Log($"[TurnManager] ▶ 턴 시작: ClientId={playerId}");
            NotifyTurnChangedClientRpc(playerId);
        }

        public void RemovePlayer(ulong clientId)
        {
            if (!IsServer) return;
            int idx = playerOrder.IndexOf(clientId);
            playerOrder.Remove(clientId);
            Debug.Log($"[TurnManager] 플레이어 {clientId} 제거. 남은 수: {playerOrder.Count}");

            if (playerOrder.Count == 0) return;

            if (idx >= 0 && idx < turnIndex.Value)
                turnIndex.Value = Mathf.Max(0, turnIndex.Value - 1);
            turnIndex.Value = turnIndex.Value % playerOrder.Count;
        }

        [ServerRpc(RequireOwnership = false)]
        public void AdvanceTurnServerRpc(ServerRpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (senderId != activePlayerId.Value) return;

            Debug.Log($"[TurnManager] AdvanceTurn 수신 from {senderId}. 다음 플레이어로 전환.");
            OnTurnEnded?.Invoke(activePlayerId.Value);
            AdvanceToNextPlayer();
        }

        public void EndTurnFromServer(ulong callerClientId)
        {
            if (!IsServer) return;
            if (callerClientId != activePlayerId.Value) return;

            timerRunning = false;
            Debug.Log($"[TurnManager] EndTurnFromServer — ClientId={callerClientId}. 다음 턴으로.");
            OnTurnEnded?.Invoke(callerClientId);
            AdvanceToNextPlayer();
        }

        private void Update()
        {
            if (!IsServer || !timerRunning || turnTimeLimit <= 0f) return;

            timerRemaining -= Time.deltaTime;
            if (timerRemaining <= 0f)
            {
                timerRunning = false;
                Debug.Log("[TurnManager] 타이머 만료 — 강제로 턴 넘김.");
                OnTurnEnded?.Invoke(activePlayerId.Value);
                AdvanceToNextPlayer();
            }
        }

        private void AdvanceToNextPlayer()
        {
            if (playerOrder.Count == 0) return;

            timerRunning = false;
            turnIndex.Value = (turnIndex.Value + 1) % playerOrder.Count;
            ulong nextId = playerOrder[turnIndex.Value];
            Debug.Log($"[TurnManager] 다음 턴: index={turnIndex.Value}, ClientId={nextId}");
            BeginTurn(nextId);
        }

        private void OnActivePlayerChanged(ulong prev, ulong next)
        {
            Debug.Log($"[TurnManager] 활성 플레이어 변경: {prev} → {next} | 내 턴={IsMyTurn}");
            OnTurnBegan?.Invoke(next);
        }

        [ClientRpc]
        private void NotifyTurnChangedClientRpc(ulong newActivePlayerId)
        {
            bool isMyTurn = NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClientId == newActivePlayerId;
            Debug.Log($"[TurnManager] 📢 턴 변경 → ClientId={newActivePlayerId} | 내 턴={isMyTurn}");

            if (GameplayUIManager.Instance != null)
                GameplayUIManager.Instance.OnTurnChanged(newActivePlayerId, isMyTurn);
        }
    }
}