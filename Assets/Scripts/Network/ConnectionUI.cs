using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Monopoly.Network
{
    /// <summary>
    /// Lobby UI controller — touch-optimised.
    /// Exposes public HostGame() and JoinGame() for wiring to mobile UI buttons.
    /// Listens to MonopolyNetworkManager events to update the display.
    /// </summary>
    public class ConnectionUI : MonoBehaviour
    {
        // ──────────────────────────────────────────────────────────────
        //  Inspector Fields
        // ──────────────────────────────────────────────────────────────
        [Header("Panels")]
        [SerializeField] private GameObject mainMenuPanel;
        [SerializeField] private GameObject lobbyPanel;
        [SerializeField] private GameObject loadingPanel;

        [Header("Inputs")]
        [SerializeField] private TMP_InputField joinCodeInput;

        [Header("Buttons — Relay")]
        [SerializeField] private Button hostButton;
        [SerializeField] private Button joinButton;
        [SerializeField] private Button disconnectButton;

        [Header("Buttons — Local Test (no Relay)")]
        [SerializeField] private Button localHostButton;
        [SerializeField] private Button localClientButton;

        [Header("Display")]
        [SerializeField] private TextMeshProUGUI joinCodeDisplay;
        [SerializeField] private TextMeshProUGUI statusText;
        [SerializeField] private Transform playerListContainer;
        [SerializeField] private GameObject playerListEntryPrefab;

        // ──────────────────────────────────────────────────────────────
        //  Private State
        // ──────────────────────────────────────────────────────────────

        // The root Canvas GameObject (ConnectionCanvas). Cached in Awake()
        // via transform.root so it is always correct regardless of hierarchy depth.
        private GameObject _canvasRoot;

        // Whether we have successfully subscribed to MonopolyNetworkManager events.
        private bool _subscribedToEvents;

        // ──────────────────────────────────────────────────────────────
        //  Unity Lifecycle
        // ──────────────────────────────────────────────────────────────
        private void Awake()
        {
            // Cache the root Canvas GameObject BEFORE any SetActive calls.
            _canvasRoot = transform.root.gameObject;
            Debug.Log($"[ConnectionUI] Awake — cached _canvasRoot: '{_canvasRoot.name}'");

            // Remove before adding to guarantee exactly one runtime listener.
            if (hostButton != null)
            {
                hostButton.onClick.RemoveListener(HostGame);
                hostButton.onClick.AddListener(HostGame);
            }
            if (joinButton != null)
            {
                joinButton.onClick.RemoveListener(JoinGame);
                joinButton.onClick.AddListener(JoinGame);
            }
            if (disconnectButton != null)
            {
                disconnectButton.onClick.RemoveListener(DisconnectGame);
                disconnectButton.onClick.AddListener(DisconnectGame);
            }
            // ── Local Test 버튼 ──
            if (localHostButton != null)
            {
                localHostButton.onClick.RemoveListener(LocalHost);
                localHostButton.onClick.AddListener(LocalHost);
            }
            if (localClientButton != null)
            {
                localClientButton.onClick.RemoveListener(LocalClient);
                localClientButton.onClick.AddListener(LocalClient);
            }
        }

        private void Start()
        {
            // Subscribe in Start (not OnEnable) to guarantee MonopolyNetworkManager
            // singleton is initialised (Awake order is not guaranteed).
            SubscribeToEvents();
            ShowMainMenu();
            Debug.Log("[ConnectionUI] Ready. Showing main menu.");
        }

        private void OnDestroy()
        {
            UnsubscribeFromEvents();
        }

        // ──────────────────────────────────────────────────────────────
        //  Event Subscription (robust, idempotent)
        // ──────────────────────────────────────────────────────────────
        // We subscribe in Start() and never unsubscribe on OnDisable.
        // This is critical because HideCanvas() deactivates our parent,
        // which would trigger OnDisable → unsubscribe → events lost.
        // The events MUST stay connected so we can re-show the canvas
        // when the player disconnects.

        private void SubscribeToEvents()
        {
            if (_subscribedToEvents) return;
            var mgr = MonopolyNetworkManager.Instance;
            if (mgr == null)
            {
                Debug.LogWarning("[ConnectionUI] MonopolyNetworkManager.Instance is null — cannot subscribe to events yet.");
                return;
            }

            mgr.OnJoinCodeReceived  += HandleJoinCodeReceived;
            mgr.OnConnectedAsHost   += HandleConnectedAsHost;
            mgr.OnConnectedAsClient += HandleConnectedAsClient;
            mgr.OnConnectionFailed  += HandleConnectionFailed;
            mgr.OnPlayerJoined      += HandlePlayerJoined;
            mgr.OnPlayerLeft        += HandlePlayerLeft;
            _subscribedToEvents = true;
            Debug.Log("[ConnectionUI] Subscribed to MonopolyNetworkManager events.");
        }

        private void UnsubscribeFromEvents()
        {
            if (!_subscribedToEvents) return;
            var mgr = MonopolyNetworkManager.Instance;
            if (mgr == null) return;

            mgr.OnJoinCodeReceived  -= HandleJoinCodeReceived;
            mgr.OnConnectedAsHost   -= HandleConnectedAsHost;
            mgr.OnConnectedAsClient -= HandleConnectedAsClient;
            mgr.OnConnectionFailed  -= HandleConnectionFailed;
            mgr.OnPlayerJoined      -= HandlePlayerJoined;
            mgr.OnPlayerLeft        -= HandlePlayerLeft;
            _subscribedToEvents = false;
            Debug.Log("[ConnectionUI] Unsubscribed from MonopolyNetworkManager events.");
        }

        // ──────────────────────────────────────────────────────────────
        //  Public API — wire these to mobile buttons via Inspector
        // ──────────────────────────────────────────────────────────────

        /// <summary>Called by the Host button. Creates a lobby and starts the NGO host.</summary>
        public void HostGame()
        {
            Debug.Log("[ConnectionUI] HostGame() triggered.");

            // Late-subscribe in case Start() ran before the singleton was ready.
            SubscribeToEvents();

            SetStatus("Initialising services…");
            ShowLoading(true);
            SetButtonsInteractable(false);
            MonopolyNetworkManager.Instance.StartHost();
        }

        /// <summary>Called by the Join button. Joins an existing lobby via the entered code.</summary>
        public void JoinGame()
        {
            string code = joinCodeInput != null ? joinCodeInput.text.Trim().ToUpper() : string.Empty;
            if (string.IsNullOrEmpty(code))
            {
                SetStatus("Please enter a join code.");
                Debug.LogWarning("[ConnectionUI] JoinGame() called with empty join code.");
                return;
            }

            Debug.Log("[ConnectionUI] JoinGame() triggered with code: " + code);

            // Late-subscribe in case Start() ran before the singleton was ready.
            SubscribeToEvents();

            SetStatus("Connecting…");
            ShowLoading(true);
            SetButtonsInteractable(false);
            MonopolyNetworkManager.Instance.StartClient(code);
        }

        /// <summary>Called by the Disconnect button. Leaves the lobby and shuts down NGO.</summary>
        public void DisconnectGame()
        {
            Debug.Log("[ConnectionUI] DisconnectGame() triggered.");
            MonopolyNetworkManager.Instance.Disconnect();
            ShowMainMenu();
            SetStatus("Disconnected.");
        }

        // ── Local Test (Relay 없이 127.0.0.1 직접 접속) ─────────────────

        /// <summary>
        /// [LOCAL HOST] — Relay 없이 127.0.0.1 로컬 호스트로 즉시 시작.
        /// NetworkManager의 Transport가 UnityTransport일 때 127.0.0.1:7777로 동작.
        /// </summary>
        public void LocalHost()
        {
            Debug.Log("[ConnectionUI] LocalHost() — NetworkManager.StartHost() 호출 (no Relay).");
            SubscribeToEvents();
            SetStatus("로컬 호스트 시작 중…");
            SetButtonsInteractable(false);

            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm == null)
            {
                SetStatus("NetworkManager를 찾을 수 없습니다!");
                SetButtonsInteractable(true);
                return;
            }

            // UnityTransport를 127.0.0.1 로 강제 설정 (이미 기본값이지만 명시적으로 보장)
            var transport = nm.GetComponent<Unity.Netcode.Transports.UTP.UnityTransport>();
            if (transport != null)
                transport.SetConnectionData("127.0.0.1", 7777);

            bool ok = nm.StartHost();
            if (ok)
            {
                Debug.Log("[ConnectionUI] LocalHost: StartHost 성공.");
                SetStatus("로컬 호스트 실행 중 (127.0.0.1:7777)");
                HideCanvas();
            }
            else
            {
                Debug.LogError("[ConnectionUI] LocalHost: StartHost 실패!");
                SetStatus("StartHost 실패. 이미 실행 중인지 확인하세요.");
                SetButtonsInteractable(true);
            }
        }

        /// <summary>
        /// [LOCAL CLIENT] — Relay 없이 127.0.0.1 로컬 클라이언트로 즉시 접속.
        /// 같은 PC에서 두 번째 에디터 인스턴스 또는 빌드 클라이언트 테스트에 사용.
        /// </summary>
        public void LocalClient()
        {
            Debug.Log("[ConnectionUI] LocalClient() — NetworkManager.StartClient() 호출 (no Relay).");
            SubscribeToEvents();
            SetStatus("로컬 클라이언트 접속 중…");
            SetButtonsInteractable(false);

            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm == null)
            {
                SetStatus("NetworkManager를 찾을 수 없습니다!");
                SetButtonsInteractable(true);
                return;
            }

            // UnityTransport를 127.0.0.1 로 강제 설정
            var transport = nm.GetComponent<Unity.Netcode.Transports.UTP.UnityTransport>();
            if (transport != null)
                transport.SetConnectionData("127.0.0.1", 7777);

            bool ok = nm.StartClient();
            if (ok)
            {
                Debug.Log("[ConnectionUI] LocalClient: StartClient 성공 — 즉시 캔버스 숨김.");
                SetStatus("로컬 서버에 연결됨 (127.0.0.1:7777)");
                // 로컬 직접 접속은 MonopolyNetworkManager Relay 이벤트가 발생하지 않으므로
                // LocalHost()와 동일하게 StartClient() 성공 즉시 UI를 닫는다.
                HideCanvas();
            }
            else
            {
                Debug.LogError("[ConnectionUI] LocalClient: StartClient 실패!");
                SetStatus("StartClient 실패. 호스트가 먼저 실행 중인지 확인하세요.");
                SetButtonsInteractable(true);
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  MonopolyNetworkManager Event Handlers
        // ──────────────────────────────────────────────────────────────
        private void HandleJoinCodeReceived(string code)
        {
            Debug.Log("[ConnectionUI] Join code received: " + code);
            if (joinCodeDisplay != null)
                joinCodeDisplay.text = "Code: " + code;
            SetStatus("Lobby created! Share the code.");
        }

        private void HandleConnectedAsHost()
        {
            Debug.Log("[ConnectionUI] HandleConnectedAsHost — hiding canvas.");
            ShowLoading(false);
            HideCanvas();
        }

        private void HandleConnectedAsClient()
        {
            Debug.Log("[ConnectionUI] HandleConnectedAsClient — hiding canvas.");
            ShowLoading(false);
            HideCanvas();
        }

        private void HandleConnectionFailed(string error)
        {
            Debug.LogError("[ConnectionUI] Connection failed: " + error);
            ShowLoading(false);
            SetButtonsInteractable(true);
            SetStatus("Connection failed. Try again.");
        }

        private void HandlePlayerJoined(ulong clientId)
        {
            Debug.Log($"[ConnectionUI] Player joined — ClientId: {clientId}");
            UpdatePlayerList();
        }

        private void HandlePlayerLeft(ulong clientId)
        {
            Debug.Log($"[ConnectionUI] Player left — ClientId: {clientId}");
            UpdatePlayerList();
        }

        // ──────────────────────────────────────────────────────────────
        //  UI Helpers
        // ──────────────────────────────────────────────────────────────
        private void ShowMainMenu()
        {
            ShowCanvas();
            if (mainMenuPanel != null) mainMenuPanel.SetActive(true);
            if (lobbyPanel    != null) lobbyPanel.SetActive(false);
            ShowLoading(false);
            SetButtonsInteractable(true);
            Debug.Log("[ConnectionUI] Main menu shown.");
        }

        private void ShowLobbyPanel()
        {
            if (mainMenuPanel != null) mainMenuPanel.SetActive(false);
            if (lobbyPanel    != null) lobbyPanel.SetActive(true);
            Debug.Log("[ConnectionUI] Lobby panel shown.");
        }

        private void ShowLoading(bool show)
        {
            if (loadingPanel != null) loadingPanel.SetActive(show);
        }

        /// <summary>
        /// Disables the entire root Canvas so the game camera is fully unblocked.
        /// Uses _canvasRoot cached in Awake (= transform.root = ConnectionCanvas).
        /// </summary>
        private void HideCanvas()
        {
            if (_canvasRoot != null)
            {
                _canvasRoot.SetActive(false);
                Debug.Log($"[ConnectionUI] Canvas '{_canvasRoot.name}' hidden — game started.");
            }
            else
            {
                Debug.LogError("[ConnectionUI] HideCanvas: _canvasRoot is null!");
            }
        }

        /// <summary>Restores the root Canvas when the player disconnects and returns to menu.</summary>
        private void ShowCanvas()
        {
            if (_canvasRoot != null)
            {
                _canvasRoot.SetActive(true);
                Debug.Log($"[ConnectionUI] Canvas '{_canvasRoot.name}' shown.");
            }
        }

        private void SetStatus(string message)
        {
            if (statusText != null)
                statusText.text = message;
            Debug.Log("[ConnectionUI] Status: " + message);
        }

        private void SetButtonsInteractable(bool interactable)
        {
            if (hostButton        != null) hostButton.interactable        = interactable;
            if (joinButton        != null) joinButton.interactable        = interactable;
            if (localHostButton   != null) localHostButton.interactable   = interactable;
            if (localClientButton != null) localClientButton.interactable = interactable;
        }

        /// <summary>Refreshes the lobby player list from connected NGO clients.</summary>
        public void UpdatePlayerList()
        {
            if (playerListContainer == null || playerListEntryPrefab == null) return;

            foreach (Transform child in playerListContainer)
                Destroy(child.gameObject);

            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm == null) return;

            int slot = 1;
            foreach (ulong clientId in nm.ConnectedClientsIds)
            {
                GameObject entry = Instantiate(playerListEntryPrefab, playerListContainer);
                var label = entry.GetComponentInChildren<TextMeshProUGUI>();
                if (label != null)
                    label.text = $"Player {slot} (ID: {clientId})";
                slot++;
            }

            Debug.Log("[ConnectionUI] Player list refreshed — " + nm.ConnectedClientsIds.Count + " player(s).");
        }
    }
}
