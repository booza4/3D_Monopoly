using System.Collections;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace Monopoly.Core
{
    /// <summary>
    /// 인게임 HUD 컨트롤러 — 턴 시스템 연동 버전.
    ///
    /// 턴 파이프라인 (NGO):
    ///   TurnManager.NotifyTurnChangedClientRpc → OnTurnChanged() → 버튼 활성/비활성
    ///   내 턴일 때 Roll 버튼 → RequestDiceRollServerRpc
    ///     → BroadcastDiceResultClientRpc(die1, die2, rollerClientId)
    ///     → HandleDiceRolled(die1, die2, isDoubles, rollerClientId)
    ///     → rollerClientId == 내 ClientId 일 때만 RequestMoveServerRpc 호출
    ///     → 서버: MoveBySteps → AnimateMovementClientRpc (모든 클라이언트 애니메이션)
    ///     → 이동 완료 → TurnManager.AdvanceTurnServerRpc (다음 플레이어로)
    /// </summary>
    public class GameplayUIManager : MonoBehaviour
    {
        // ── Singleton ────────────────────────────────────────────────────
        public static GameplayUIManager Instance { get; private set; }

        // ── Inspector ────────────────────────────────────────────────────
        [Header("Canvas")]
        [SerializeField] private Canvas gameplayCanvas;

        [Header("Controls")]
        [SerializeField] private Button          rollDiceButton;
        [SerializeField] private TextMeshProUGUI rollDiceLabel;
        [SerializeField] private TextMeshProUGUI diceResultText;
        [SerializeField] private TextMeshProUGUI turnInfoText;

        // ── 상태 ─────────────────────────────────────────────────────────
        private Board.DiceController diceController;

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        private void Start()
        {
            SetupUIDefaults();

            diceController = FindFirstObjectByType<Board.DiceController>();
            if (diceController != null)
            {
                diceController.OnDiceRolled += HandleDiceRolled;
                Debug.Log("[GameplayUIManager] DiceController 즉시 구독 완료.");
            }
            else
            {
                Debug.LogWarning("[GameplayUIManager] DiceController 없음 — 지연 구독 시작.");
                StartCoroutine(DeferredDiceControllerSubscription());
            }

            // TurnManager 이벤트 구독 (씬에 있으면)
            StartCoroutine(DeferredTurnManagerSubscription());
        }

        private void OnDestroy()
        {
            if (diceController != null)
                diceController.OnDiceRolled -= HandleDiceRolled;

            if (TurnManager.Instance != null)
                TurnManager.Instance.OnTurnBegan -= HandleTurnBegan;
        }

        // ── UI 초기화 ─────────────────────────────────────────────────────
        private void SetupUIDefaults()
        {
            if (rollDiceButton != null)
            {
                rollDiceButton.onClick.RemoveListener(OnRollDiceClicked);
                rollDiceButton.onClick.AddListener(OnRollDiceClicked);
                rollDiceButton.gameObject.SetActive(true);
                rollDiceButton.interactable = true; // TurnManager 없으면 항상 허용
            }
            if (rollDiceLabel  != null) rollDiceLabel.text  = "ROLL DICE";
            if (diceResultText != null) diceResultText.text = "";
            if (turnInfoText   != null) turnInfoText.text   = "";
        }

        // ── DiceController 지연 구독 ──────────────────────────────────────
        private System.Collections.IEnumerator DeferredDiceControllerSubscription()
        {
            float timeout = 15f, elapsed = 0f;
            while (diceController == null && elapsed < timeout)
            {
                diceController = FindFirstObjectByType<Board.DiceController>();
                if (diceController != null)
                {
                    diceController.OnDiceRolled += HandleDiceRolled;
                    Debug.Log($"[GameplayUIManager] ✔ DiceController 지연 구독 ({elapsed:F2}s).");
                    yield break;
                }
                elapsed += Time.deltaTime;
                yield return null;
            }
            if (diceController == null)
                Debug.LogError("[GameplayUIManager] ✖ DiceController를 찾지 못함.");
        }

        // ── TurnManager 지연 구독 ─────────────────────────────────────────
        private System.Collections.IEnumerator DeferredTurnManagerSubscription()
        {
            float timeout = 15f, elapsed = 0f;
            while (TurnManager.Instance == null && elapsed < timeout)
            {
                elapsed += Time.deltaTime;
                yield return null;
            }

            if (TurnManager.Instance != null)
            {
                TurnManager.Instance.OnTurnBegan += HandleTurnBegan;
                // 현재 상태로 버튼 초기화
                bool isMyTurn = TurnManager.Instance.IsMyTurn;
                SetRollButtonState(isMyTurn);
                Debug.Log($"[GameplayUIManager] TurnManager 구독 완료. 내 턴={isMyTurn}");
            }
            else
            {
                Debug.Log("[GameplayUIManager] TurnManager 없음 — 버튼 항상 활성 (단일 플레이어 모드).");
            }
        }

        // ── 턴 변경 콜백 ─────────────────────────────────────────────────
        /// <summary>TurnManager.NotifyTurnChangedClientRpc 에서 호출됨.</summary>
        public void OnTurnChanged(ulong newActivePlayerId, bool isMyTurn)
        {
            SetRollButtonState(isMyTurn);

            string who = isMyTurn ? "내 턴!" : $"플레이어 {newActivePlayerId} 의 차례";
            if (turnInfoText != null) turnInfoText.text = who;
            Debug.Log($"[GameplayUIManager] OnTurnChanged → {who}");
        }

        private void HandleTurnBegan(ulong playerId)
        {
            bool isMyTurn = NetworkManager.Singleton != null &&
                            NetworkManager.Singleton.LocalClientId == playerId;
            OnTurnChanged(playerId, isMyTurn);
        }

        private void SetRollButtonState(bool canRoll)
        {
            if (rollDiceButton != null) rollDiceButton.interactable = canRoll;
            if (rollDiceLabel  != null) rollDiceLabel.text = canRoll ? "ROLL DICE" : "대기 중…";
        }

        // ── Roll Dice 버튼 ────────────────────────────────────────────────
        private void OnRollDiceClicked()
        {
            Debug.Log("[GameplayUIManager] ROLL DICE 버튼 클릭.");

            // TurnManager가 있을 때 추가 클라이언트-사이드 턴 체크
            var tm = TurnManager.Instance;
            if (tm != null && tm.GameInProgress && !tm.IsMyTurn)
            {
                Debug.LogWarning("[GameplayUIManager] 내 차례가 아닙니다 — 롤 무시.");
                return;
            }

            if (diceController == null)
                diceController = FindFirstObjectByType<Board.DiceController>();

            if (diceController != null)
            {
                diceController.RequestDiceRollServerRpc();
                if (rollDiceLabel  != null) rollDiceLabel.text  = "ROLLING…";
                if (rollDiceButton != null) rollDiceButton.interactable = false;
            }
            else
            {
                Debug.LogError("[GameplayUIManager] DiceController를 찾을 수 없음!");
            }
        }

        // ── 주사위 결과 수신 ─────────────────────────────────────────────
        /// <summary>
        /// OnDiceRolled 이벤트 (모든 클라이언트에서 발화).
        /// rollerClientId = 실제로 주사위를 굴린 플레이어.
        /// 오직 이 클라이언트가 롤러일 때만 RequestMoveServerRpc를 호출한다.
        /// → 이 로직이 "기차놀이 버그"를 제거하는 핵심.
        /// </summary>
        private void HandleDiceRolled(int die1, int die2, bool isDoubles, ulong rollerClientId)
        {
            int    totalSteps = die1 + die2;
            string result     = $"{die1} + {die2} = {totalSteps}";
            if (isDoubles) result += "  DOUBLES!";

            Debug.Log($"[GameplayUIManager] 주사위 결과: {result} | roller={rollerClientId} | " +
                      $"내 ClientId={NetworkManager.Singleton?.LocalClientId}");

            // ── UI 갱신 (모든 클라이언트 공통) ──────────────────────────
            if (diceResultText != null) diceResultText.text = result;

            // ── 이동 명령: 오직 주사위를 굴린 클라이언트만 ───────────────
            bool iAmTheRoller = NetworkManager.Singleton != null &&
                                NetworkManager.Singleton.LocalClientId == rollerClientId;

            if (!iAmTheRoller)
            {
                Debug.Log($"[GameplayUIManager] 내가 롤하지 않았으므로 이동 명령 생략 " +
                          $"(roller={rollerClientId}).");
                return;
            }

            // 내가 롤한 클라이언트 → 서버에 이동 요청
            Debug.Log($"[GameplayUIManager] 내가 롤어 — RequestMoveServerRpc({totalSteps}) 호출.");
            TriggerLocalPlayerMovement(totalSteps);
        }

        // ── 이동 트리거 ──────────────────────────────────────────────────
        /// <summary>
        /// 로컬 플레이어 토큰을 찾아 RequestMoveServerRpc 를 호출한다.
        /// [ServerRpc] 기본 RequireOwnership=true 이므로 Owner 클라이언트만 호출 가능.
        /// </summary>
        private void TriggerLocalPlayerMovement(int steps)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening)
            {
                Debug.LogWarning("[GameplayUIManager] NetworkManager 미실행 — 이동 불가.");
                return;
            }

            // 방법 1: LocalClient.PlayerObject
            NetworkObject localNetObj = nm.LocalClient?.PlayerObject;

            // 방법 2: IsOwner 탐색 (폴백)
            if (localNetObj == null)
            {
                Debug.LogWarning("[GameplayUIManager] LocalClient.PlayerObject null — IsOwner 토큰 탐색.");
                foreach (var t in FindObjectsByType<Player.PlayerToken>(FindObjectsSortMode.None))
                {
                    if (t.IsOwner) { localNetObj = t.NetworkObject; break; }
                }
            }

            if (localNetObj == null)
            {
                Debug.LogError("[GameplayUIManager] ✖ 로컬 플레이어 NetworkObject를 찾을 수 없음! " +
                               "Player Prefab 스폰 및 NetworkObject 컴포넌트 확인 요망.");
                return;
            }

            var token = localNetObj.GetComponent<Player.PlayerToken>();
            if (token == null)
            {
                Debug.LogError($"[GameplayUIManager] ✖ '{localNetObj.gameObject.name}'에 PlayerToken 없음!");
                return;
            }

            Debug.Log($"[GameplayUIManager] ▶ RequestMoveServerRpc({steps}) — " +
                      $"token='{token.gameObject.name}', tile={token.CurrentTileIndex}");

            token.RequestMoveServerRpc(steps);
        }

        // ── 공개 메서드 ──────────────────────────────────────────────────
        public void Show() { if (gameplayCanvas != null) gameplayCanvas.gameObject.SetActive(true); }
        public void Hide() { if (gameplayCanvas != null) gameplayCanvas.gameObject.SetActive(false); }
    }
}
