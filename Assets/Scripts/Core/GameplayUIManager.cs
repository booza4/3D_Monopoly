using System.Threading;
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

        // ── 지갑 UI ──────────────────────────────────────────────────────
        // ┌─ Unity 연결 가이드 ─────────────────────────────────────────────
        // │ 1. Hierarchy에서 GameplayCanvas 하위에 UI > Text(TMP) 생성
        // │    이름 예: "MoneyText"
        // │ 2. 위치/크기: Anchor=TopLeft, Pos (20,-20), Width=300, Height=60
        // │ 3. 폰트 크기: 32~40, Bold, Color: 흰색 또는 노란색
        // │ 4. 이 GameplayUIManager 의 Inspector에서
        // │    [Money Text] 슬롯에 위에서 만든 MoneyText 오브젝트를 드래그
        // └────────────────────────────────────────────────────────────────
        [Header("Wallet Display")]
        [Tooltip("로컬 플레이어의 소지금을 표시할 TMP 텍스트 (Unity Inspector에서 연결)")]
        [SerializeField] private TextMeshProUGUI moneyText;

        // ── 구매 팝업 UI ──────────────────────────────────────────────────
        [Header("Purchase Popup")]
        [Tooltip("부동산 구매 팝업 패널 GameObject (기본 비활성 — SetActive false)")]
        [SerializeField] private GameObject      purchasePopupPanel;
        [Tooltip("팝업 제목 텍스트 ('이 땅을 구매하시겠습니까?')")]
        [SerializeField] private TextMeshProUGUI purchaseTitleText;
        [Tooltip("부동산 가격 표시 텍스트 ('가격: $ 0')")]
        [SerializeField] private TextMeshProUGUI purchasePriceText;
        [Tooltip("구매(Buy) 버튼")]
        [SerializeField] private Button          buyButton;
        [Tooltip("패스(Pass) 버튼")]
        [SerializeField] private Button          passButton;

        // ── 상태 ─────────────────────────────────────────────────────────
        private Board.DiceController  diceController;
        private Player.PlayerData     _localPlayerData;   // 로컬 플레이어 지갑 참조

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
                _ = DeferredDiceControllerSubscriptionAsync(destroyCancellationToken);
            }

            // TurnManager 이벤트 구독 (씬에 있으면)
            _ = DeferredTurnManagerSubscriptionAsync(destroyCancellationToken);

            // 로컬 플레이어 PlayerData 지갑 구독 (NGO 스폰 이후 가능)
            _ = DeferredPlayerDataSubscriptionAsync(destroyCancellationToken);
        }

        private void OnDestroy()
        {
            if (diceController != null)
                diceController.OnDiceRolled -= HandleDiceRolled;

            if (TurnManager.Instance != null)
                TurnManager.Instance.OnTurnBegan -= HandleTurnBegan;

            // 지갑 이벤트 구독 해제 (메모리 누수 방지)
            if (_localPlayerData != null)
                _localPlayerData.OnMoneyChanged -= HandleMoneyChanged;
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
            if (moneyText      != null) moneyText.text      = "자금: $---";  // 로드 전 플레이스홀더
        }

        // ── DiceController 지연 구독 ──────────────────────────────────────
        private async Awaitable DeferredDiceControllerSubscriptionAsync(CancellationToken token)
        {
            try
            {
                float timeout = 15f, elapsed = 0f;
                while (diceController == null && elapsed < timeout)
                {
                    diceController = FindFirstObjectByType<Board.DiceController>();
                    if (diceController != null)
                    {
                        diceController.OnDiceRolled += HandleDiceRolled;
                        Debug.Log($"[GameplayUIManager] ✔ DiceController 지연 구독 ({elapsed:F2}s).");
                        return;
                    }
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }
                if (diceController == null)
                    Debug.LogError("[GameplayUIManager] ✖ DiceController를 찾지 못함.");
            }
            catch (System.OperationCanceledException) {}
        }

        // ── PlayerData 지갑 지연 구독 ─────────────────────────────────────
        /// <summary>
        /// NGO가 로컬 플레이어 오브젝트를 스폰할 때까지 기다린 뒤
        /// PlayerData.OnMoneyChanged 이벤트를 구독하고 초기 잔액을 표시한다.
        /// NetworkManager가 없는 에디터 단독 실행 환경에서도 안전하게 작동한다.
        /// </summary>
        private async Awaitable DeferredPlayerDataSubscriptionAsync(CancellationToken token)
        {
            try
            {
                float timeout = 20f;

                // ── 1단계: NetworkManager 등장 대기 ─────────────────────────
                float elapsed = 0f;
                while (NetworkManager.Singleton == null && elapsed < timeout)
                {
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                if (NetworkManager.Singleton == null)
                {
                    Debug.LogWarning("[GameplayUIManager] NetworkManager를 찾지 못함 — 지갑 UI 비활성.");
                    return;
                }

                // ── 2단계: 로컬 클라이언트 연결 대기 ───────────────────────
                elapsed = 0f;
                while (!NetworkManager.Singleton.IsListening && elapsed < timeout)
                {
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                // ── 3단계: 로컬 플레이어 오브젝트 스폰 대기 ────────────────
                elapsed = 0f;
                NetworkObject localPlayerObj = null;
                while (localPlayerObj == null && elapsed < timeout)
                {
                    localPlayerObj = NetworkManager.Singleton.LocalClient?.PlayerObject;

                    // 폴백: IsOwner로 PlayerData 탐색
                    if (localPlayerObj == null)
                    {
                        foreach (var pd in FindObjectsByType<Player.PlayerData>(FindObjectsSortMode.None))
                        {
                            if (pd.IsOwner) { localPlayerObj = pd.NetworkObject; break; }
                        }
                    }

                    if (localPlayerObj == null)
                    {
                        elapsed += Time.deltaTime;
                        await Awaitable.NextFrameAsync(token);
                    }
                }

                if (localPlayerObj == null)
                {
                    Debug.LogWarning("[GameplayUIManager] 로컬 PlayerObject를 찾지 못함 — " +
                                     "PlayerPrefab에 NetworkObject 컴포넌트가 있는지 확인하세요.");
                    return;
                }

                // ── 4단계: PlayerData 컴포넌트 획득 ────────────────────────
                _localPlayerData = localPlayerObj.GetComponent<Player.PlayerData>();
                if (_localPlayerData == null)
                {
                    Debug.LogWarning("[GameplayUIManager] PlayerObject에 PlayerData가 없음 — " +
                                     "'Monopoly → 3. PlayerPrefab에 PlayerData 자동 부착' 실행 후 재시도.");
                    return;
                }

                // ── 5단계: 이벤트 구독 + 초기 잔액 표시 ───────────────────
                _localPlayerData.OnMoneyChanged += HandleMoneyChanged;
                RefreshMoneyUI(_localPlayerData.Money);

                Debug.Log($"[GameplayUIManager] ✔ 지갑 UI 연결 완료 — " +
                          $"ClientId={_localPlayerData.OwnerClientId}, 잔액=${_localPlayerData.Money}");
            }
            catch (System.OperationCanceledException) {}
        }

        // ── 잔액 변경 콜백 ────────────────────────────────────────────────
        /// <summary>PlayerData.OnMoneyChanged(oldVal, newVal) 수신 시 호출.</summary>
        private void HandleMoneyChanged(int oldVal, int newVal)
        {
            RefreshMoneyUI(newVal);
            Debug.Log($"[GameplayUIManager] 잔액 변경: ${oldVal} → ${newVal}");
        }

        /// <summary>moneyText UI를 최신 잔액으로 갱신.</summary>
        private void RefreshMoneyUI(int amount)
        {
            if (moneyText == null) return;
            moneyText.text = $"자금: ${amount:N0}";
        }

        // ── TurnManager 지연 구독 ─────────────────────────────────────────
        private async Awaitable DeferredTurnManagerSubscriptionAsync(CancellationToken token)
        {
            try
            {
                float timeout = 15f, elapsed = 0f;
                while (TurnManager.Instance == null && elapsed < timeout)
                {
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }

                if (TurnManager.Instance != null)
                {
                    TurnManager.Instance.OnTurnBegan += HandleTurnBegan;
                    bool isMyTurn = TurnManager.Instance.IsMyTurn;
                    SetRollButtonState(isMyTurn);
                    Debug.Log($"[GameplayUIManager] TurnManager 구독 완료. 내 턴={isMyTurn}");
                }
                else
                {
                    Debug.Log("[GameplayUIManager] TurnManager 없음 — 버튼 항상 활성 (단일 플레이어 모드).");
                }
            }
            catch (System.OperationCanceledException) {}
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
            if (rollDiceLabel  != null) rollDiceLabel.text  = "이동 중…";
            if (rollDiceButton != null) rollDiceButton.interactable = false;

            // ── 이동은 서버가 GameManager.HandleDiceRolled → BeginTokenMovement 으로 처리 ──
            // 여기서 RequestMoveServerRpc 를 호출하면 MoveBySteps 가 중복 실행되어
            // 더블 판정 경로(OnMovementComplete → EndCurrentTurn)가 깨진다.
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

        /// <summary>
        /// GameManager.NotifyRollDicePhaseClientRpc 에서 호출됨.
        /// RollDice 상태 진입 시 (첫 굴림 / 더블 추가 굴림 모두)
        /// 해당 플레이어의 주사위 버튼을 활성화한다.
        /// </summary>
        public void OnRollDicePhase(ulong activePlayerId)
        {
            bool isMyTurn = NetworkManager.Singleton != null &&
                            NetworkManager.Singleton.LocalClientId == activePlayerId;

            SetRollButtonState(isMyTurn);

            if (isMyTurn)
                Debug.Log("[GameplayUIManager] RollDice 상태 진입 — 주사위 버튼 활성화.");
        }

        /// <summary>
        /// GameManager.NotifyMovementCompleteClientRpc 에서 호출.
        /// 이동 완료 시 ROLLING/이동 중 UI를 해제한다.
        /// </summary>
        public void OnTokenMovementComplete()
        {
            if (rollDiceLabel  != null) rollDiceLabel.text  = "완료";
            if (rollDiceButton != null) rollDiceButton.interactable = false;
        }

        public void Show() { if (gameplayCanvas != null) gameplayCanvas.gameObject.SetActive(true); }
        public void Hide() { if (gameplayCanvas != null) gameplayCanvas.gameObject.SetActive(false); }
    }
}
