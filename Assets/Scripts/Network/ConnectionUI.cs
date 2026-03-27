using System.Collections;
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

        [Header("Buttons")]
        [SerializeField] private Button hostButton;
        [SerializeField] private Button joinButton;
        [SerializeField] private Button disconnectButton;

        [Header("Display")]
        [SerializeField] private TextMeshProUGUI joinCodeDisplay;
        [SerializeField] private TextMeshProUGUI statusText;
        [SerializeField] private Transform playerListContainer;
        [SerializeField] private GameObject playerListEntryPrefab;

        // ──────────────────────────────────────────────────────────────
        //  Unity Lifecycle
        // ──────────────────────────────────────────────────────────────
        private void Awake()
        {
            // Wire buttons (safe if references aren't assigned)
            if (hostButton != null)        hostButton.onClick.AddListener(HostGame);
            if (joinButton != null)        joinButton.onClick.AddListener(JoinGame);
            if (disconnectButton != null)  disconnectButton.onClick.AddListener(DisconnectGame);
        }

        private void OnEnable()
        {
            var mgr = MonopolyNetworkManager.Instance;
            if (mgr == null) return;

            mgr.OnJoinCodeReceived  += HandleJoinCodeReceived;
            mgr.OnConnectedAsHost   += HandleConnectedAsHost;
            mgr.OnConnectedAsClient += HandleConnectedAsClient;
            mgr.OnConnectionFailed  += HandleConnectionFailed;
            mgr.OnPlayerJoined      += HandlePlayerJoined;
            mgr.OnPlayerLeft        += HandlePlayerLeft;
        }

        private void OnDisable()
        {
            var mgr = MonopolyNetworkManager.Instance;
            if (mgr == null) return;

            mgr.OnJoinCodeReceived  -= HandleJoinCodeReceived;
            mgr.OnConnectedAsHost   -= HandleConnectedAsHost;
            mgr.OnConnectedAsClient -= HandleConnectedAsClient;
            mgr.OnConnectionFailed  -= HandleConnectionFailed;
            mgr.OnPlayerJoined      -= HandlePlayerJoined;
            mgr.OnPlayerLeft        -= HandlePlayerLeft;
        }

        private void Start()
        {
            ShowMainMenu();
            Debug.Log("[ConnectionUI] Ready. Showing main menu.");
        }

        // ──────────────────────────────────────────────────────────────
        //  Public API — wire these to mobile buttons via Inspector
        // ──────────────────────────────────────────────────────────────

        /// <summary>Called by the Host button. Creates a lobby and starts the NGO host.</summary>
        public void HostGame()
        {
            Debug.Log("[ConnectionUI] HostGame() triggered.");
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
            Debug.Log("[ConnectionUI] Connected as Host.");
            ShowLoading(false);
            ShowLobbyPanel();
            SetStatus("Hosting — waiting for players…");
        }

        private void HandleConnectedAsClient()
        {
            Debug.Log("[ConnectionUI] Connected as Client.");
            ShowLoading(false);
            ShowLobbyPanel();
            SetStatus("Connected to host!");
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

        private void SetStatus(string message)
        {
            if (statusText != null)
                statusText.text = message;
            Debug.Log("[ConnectionUI] Status: " + message);
        }

        private void SetButtonsInteractable(bool interactable)
        {
            if (hostButton != null) hostButton.interactable = interactable;
            if (joinButton != null) joinButton.interactable = interactable;
        }

        /// <summary>Refreshes the lobby player list from connected NGO clients.</summary>
        public void UpdatePlayerList()
        {
            if (playerListContainer == null || playerListEntryPrefab == null) return;

            // Clear existing entries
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
