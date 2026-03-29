using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Core
{
    /// <summary>
    /// 멀티플레이 턴 관리자 (서버 권위).
    ///
    /// 책임:
    ///  - activePlayerId(NetworkVariable) 로 현재 턴 플레이어 ID를 모든 클라이언트에 동기화
    ///  - 플레이어 참가 순서로 턴 순서 자동 결정
    ///  - 이동 완료 후 AdvanceTurnServerRpc 를 수신해 다음 턴으로 전환
    ///
    /// NGO 흐름:
    ///   서버 스폰 → AutoInitPlayerOrder() → BeginTurn(첫 번째 플레이어)
    ///   → activePlayerId 변경 → OnValueChanged → 모든 클라이언트에 UI 갱신
    ///   이동 완료 → PlayerToken.EndMyTurnServerRpc() → AdvanceTurn() → 반복
    /// </summary>
    public class TurnManager : NetworkBehaviour
    {
        // ── Singleton ────────────────────────────────────────────────────
        public static TurnManager Instance { get; private set; }

        // ── Inspector ────────────────────────────────────────────────────
        [Header("Settings")]
        [Tooltip("0 이하면 타이머 비활성화")]
        [SerializeField] private float turnTimeLimit = 60f;

        // ── NetworkVariables ─────────────────────────────────────────────
        // 현재 턴인 플레이어 ID. ulong.MaxValue = 게임 미시작.
        private NetworkVariable<ulong> activePlayerId = new NetworkVariable<ulong>(
            ulong.MaxValue,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private NetworkVariable<int> turnIndex = new NetworkVariable<int>(
            0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // ── 서버 전용 상태 ────────────────────────────────────────────────
        private List<ulong> playerOrder = new List<ulong>();
        private bool      timerRunning;
        private float     timerRemaining;
        private Coroutine _autoInitCoroutine;   // 코루틴 핸들 (생명주기 안전 종료용)

        // ── 공개 읽기 ────────────────────────────────────────────────────
        /// <summary>현재 턴인 클라이언트 ID (모든 클라이언트에서 읽기 가능)</summary>
        public ulong  ActivePlayerId => activePlayerId.Value;

        /// <summary>이 클라이언트가 현재 차례인지 여부 (로컬 판단용)</summary>
        public bool   IsMyTurn =>
            NetworkManager.Singleton != null &&
            NetworkManager.Singleton.IsListening &&
            activePlayerId.Value == NetworkManager.Singleton.LocalClientId;

        /// <summary>게임이 시작됐는지 (첫 턴이 배정됐는지)</summary>
        public bool   GameInProgress => activePlayerId.Value != ulong.MaxValue;

        // ── 이벤트 (로컬 — 모든 클라이언트에서 발화) ────────────────────
        public event Action<ulong> OnTurnBegan;   // 새 턴 시작 (ID = 새 활성 플레이어)
        public event Action<ulong> OnTurnEnded;   // 턴 종료

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        public override void OnNetworkSpawn()
        {
            // NetworkVariable 변경 시 이벤트 발화 → UI 갱신
            activePlayerId.OnValueChanged += OnActivePlayerChanged;

            if (IsServer)
            {
                // 코루틴 핸들을 저장해 생명주기에서 안전하게 중단 가능하게 함
                _autoInitCoroutine = StartCoroutine(AutoInitPlayerOrder());
            }

            Debug.Log($"[TurnManager] Spawned. IsServer={IsServer}. " +
                      $"ActivePlayer={activePlayerId.Value}");
        }

        public override void OnNetworkDespawn()
        {
            activePlayerId.OnValueChanged -= OnActivePlayerChanged;

            // 실행 중인 코루틴 중단 (에디터 Stop 또는 오브젝트 파괴 시 NullRef 방지)
            if (_autoInitCoroutine != null)
            {
                StopCoroutine(_autoInitCoroutine);
                _autoInitCoroutine = null;
            }
        }

        private void OnDestroy()
        {
            // OnNetworkDespawn이 호출되지 않는 에지 케이스 이중 보호
            if (_autoInitCoroutine != null)
            {
                StopCoroutine(_autoInitCoroutine);
                _autoInitCoroutine = null;
            }
            if (Instance == this) Instance = null;
        }

        // ── 자동 초기화 ──────────────────────────────────────────────────
        /// <summary>
        /// 서버가 스폰된 뒤 플레이어 PlayerObject가 모두 등록될 때까지
        /// 짧게 기다린 후 참가 순서로 턴 리스트를 구성하고 게임을 시작한다.
        /// </summary>
        private IEnumerator AutoInitPlayerOrder()
        {
            // Host의 ClientId(0)은 스폰과 동시에 ConnectedClientsIds에 포함된다.
            // 따라서 Count==0 조건은 즉시 false — Client(두 번째 플레이어)가
            // 합류할 때까지 Count < 2 로 대기해야 목록에 두 명이 모두 들어간다.
            float waited = 0f;
            while (waited < 30f)
            {
                // ▼ 매 프레임: 오브젝트나 NetworkManager 파괴 여부 체크
                if (this == null || !this.isActiveAndEnabled) yield break;
                if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) yield break;

                if (NetworkManager.Singleton.ConnectedClientsIds.Count >= 2) break;

                waited += Time.deltaTime;
                yield return null;
            }

            // WaitForSeconds 재개 전 다시 null 체크
            if (this == null || !this.isActiveAndEnabled) yield break;
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) yield break;

            // 플레이어 스폰 오브젝트가 완전히 등록되도록 추가 대기
            yield return new WaitForSeconds(0.5f);

            // WaitForSeconds 이후 다시 null 체크 (대기 도중 Stop 방어)
            if (this == null || !this.isActiveAndEnabled) yield break;
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) yield break;

            var ids = new List<ulong>(NetworkManager.Singleton.ConnectedClientsIds);
            if (ids.Count == 0)
            {
                Debug.LogWarning("[TurnManager] AutoInit: ConnectedClientsIds를 가져오셈으나 비어 있음 — 취소.");
                yield break;
            }

            SetPlayerOrder(ids);
            BeginTurn(playerOrder[0]);
            _autoInitCoroutine = null;   // 완료 함수해 핑들 정리
            Debug.Log($"[TurnManager] AutoInit 완료: {playerOrder.Count}명 — 순서: " +
                      string.Join(", ", playerOrder));
        }

        // ── 서버 API ──────────────────────────────────────────────────────

        /// <summary>플레이어 순서 설정 (외부에서 호출 가능, 서버만).</summary>
        public void SetPlayerOrder(List<ulong> orderedIds)
        {
            if (!IsServer) return;
            playerOrder = new List<ulong>(orderedIds);
            turnIndex.Value = 0;
            Debug.Log("[TurnManager] 플레이어 순서: " + string.Join(", ", playerOrder));
        }

        /// <summary>특정 플레이어의 턴을 시작한다 (서버만).</summary>
        public void BeginTurn(ulong playerId)
        {
            if (!IsServer) return;

            activePlayerId.Value = playerId;

            if (turnTimeLimit > 0f)
            {
                timerRemaining = turnTimeLimit;
                timerRunning   = true;
            }

            Debug.Log($"[TurnManager] ▶ 턴 시작: ClientId={playerId}");

            // 모든 클라이언트에 UI 갱신 요청
            NotifyTurnChangedClientRpc(playerId);
        }

        /// <summary>플레이어를 턴 목록에서 제거 (파산 등).</summary>
        public void RemovePlayer(ulong clientId)
        {
            if (!IsServer) return;
            int idx = playerOrder.IndexOf(clientId);
            playerOrder.Remove(clientId);
            Debug.Log($"[TurnManager] 플레이어 {clientId} 제거. 남은 수: {playerOrder.Count}");

            if (playerOrder.Count == 0) return;

            // turnIndex 보정
            if (idx >= 0 && idx < turnIndex.Value)
                turnIndex.Value = Mathf.Max(0, turnIndex.Value - 1);
            turnIndex.Value = turnIndex.Value % playerOrder.Count;
        }

        // ── ServerRpc ── 클라이언트가 이동 완료 후 호출 ─────────────────

        /// <summary>
        /// 클라이언트가 이동 완료 후 직접 호출하는 경로 (RequireOwnership=false).
        /// 서버가 발신자 = 현재 액티브 플레이어인지 검증 후 턴 전환.
        /// </summary>
        [ServerRpc(RequireOwnership = false)]
        public void AdvanceTurnServerRpc(ServerRpcParams rpcParams = default)
        {
            ulong senderId = rpcParams.Receive.SenderClientId;

            if (senderId != activePlayerId.Value)
            {
                Debug.LogWarning($"[TurnManager] AdvanceTurn 거부 — {senderId}는 현재 턴 플레이어가 아님 " +
                                 $"(현재: {activePlayerId.Value}).");
                return;
            }

            Debug.Log($"[TurnManager] AdvanceTurn 수신 from {senderId}. 다음 플레이어로 전환.");
            OnTurnEnded?.Invoke(activePlayerId.Value);
            AdvanceToNextPlayer();
        }

        /// <summary>
        /// 서버 내부(예: PlayerToken.MoveBySteps)에서 직접 호출하는 턴 종료.
        /// callerClientId = 방금 이동을 완료한 플레이어.
        /// </summary>
        public void EndTurnFromServer(ulong callerClientId)
        {
            if (!IsServer) return;

            if (callerClientId != activePlayerId.Value)
            {
                Debug.LogWarning($"[TurnManager] EndTurnFromServer 거부 — " +
                                 $"{callerClientId}는 현재 턴 플레이어가 아님 (현재: {activePlayerId.Value}).");
                return;
            }

            timerRunning = false;
            Debug.Log($"[TurnManager] EndTurnFromServer — ClientId={callerClientId}. 다음 턴으로.");
            OnTurnEnded?.Invoke(callerClientId);
            AdvanceToNextPlayer();
        }

        // ── 타이머 ────────────────────────────────────────────────────────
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

        // ── 내부 헬퍼 ────────────────────────────────────────────────────
        private void AdvanceToNextPlayer()
        {
            if (playerOrder.Count == 0)
            {
                Debug.LogWarning("[TurnManager] 플레이어 목록이 비어 있음.");
                return;
            }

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

        // ── ClientRpc ── UI 갱신 ────────────────────────────────────────
        [ClientRpc]
        private void NotifyTurnChangedClientRpc(ulong newActivePlayerId)
        {
            bool isMyTurn = NetworkManager.Singleton != null &&
                            NetworkManager.Singleton.LocalClientId == newActivePlayerId;

            Debug.Log($"[TurnManager] 📢 턴 변경 → ClientId={newActivePlayerId} | 내 턴={isMyTurn}");

            // GameplayUIManager 버튼 상태 갱신
            if (GameplayUIManager.Instance != null)
                GameplayUIManager.Instance.OnTurnChanged(newActivePlayerId, isMyTurn);
        }
    }
}
