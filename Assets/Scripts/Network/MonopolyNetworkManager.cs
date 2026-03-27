using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Networking.Transport.Relay;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

namespace Monopoly.Network
{
    /// <summary>
    /// Manages NGO session lifecycle: UGS initialisation, anonymous mobile auth,
    /// Relay allocation, Lobby create/join, Host/Client startup, connection approval,
    /// disconnect handling, and Android background reconnection.
    /// </summary>
    public class MonopolyNetworkManager : MonoBehaviour
    {
        // ──────────────────────────────────────────────────────────────
        //  Singleton
        // ──────────────────────────────────────────────────────────────
        public static MonopolyNetworkManager Instance { get; private set; }

        // ──────────────────────────────────────────────────────────────
        //  Inspector Fields
        // ──────────────────────────────────────────────────────────────
        [Header("Settings")]
        [SerializeField] private int maxPlayers = 4;

        [Header("Lobby")]
        [SerializeField] private string lobbyName = "MonopolyRoom";

        // ──────────────────────────────────────────────────────────────
        //  State
        // ──────────────────────────────────────────────────────────────
        private string joinCode;
        private Lobby activeLobby;

        // Lobby heartbeat so the host lobby doesn't expire
        private float lobbyHeartbeatTimer;
        private const float LobbyHeartbeatInterval = 15f;

        public string JoinCode => joinCode;
        public bool IsAuthenticated => AuthenticationService.Instance != null &&
                                       AuthenticationService.Instance.IsSignedIn;

        // ──────────────────────────────────────────────────────────────
        //  Events (observed by ConnectionUI / game systems)
        // ──────────────────────────────────────────────────────────────
        public event Action<string> OnJoinCodeReceived;
        public event Action OnConnectedAsHost;
        public event Action OnConnectedAsClient;
        public event Action<string> OnConnectionFailed;
        public event Action<ulong> OnPlayerJoined;
        public event Action<ulong> OnPlayerLeft;

        // ──────────────────────────────────────────────────────────────
        //  Unity Lifecycle
        // ──────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            Debug.Log("[MonopolyNetworkManager] Singleton initialised.");
        }

        private void Start()
        {
            // Subscribe to NGO connection callbacks
            NetworkManager.Singleton.ConnectionApprovalCallback  += HandleConnectionApproval;
            NetworkManager.Singleton.OnClientConnectedCallback   += OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback  += OnClientDisconnected;
        }

        private void Update()
        {
            // Keep host lobby alive with periodic heartbeats
            if (activeLobby != null && NetworkManager.Singleton.IsHost)
            {
                lobbyHeartbeatTimer -= Time.deltaTime;
                if (lobbyHeartbeatTimer <= 0f)
                {
                    lobbyHeartbeatTimer = LobbyHeartbeatInterval;
                    _ = SendLobbyHeartbeat();
                }
            }
        }

        private void OnDestroy()
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.ConnectionApprovalCallback  -= HandleConnectionApproval;
                NetworkManager.Singleton.OnClientConnectedCallback   -= OnClientConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback  -= OnClientDisconnected;
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  UGS Initialisation & Authentication
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Initialises Unity Gaming Services and signs in anonymously.
        /// Safe to call multiple times — skips if already authenticated.
        /// </summary>
        public async Task InitialiseAndAuthAsync()
        {
            if (UnityServices.State == ServicesInitializationState.Initialized &&
                AuthenticationService.Instance.IsSignedIn)
            {
                Debug.Log("[Auth] Already signed in as: " + AuthenticationService.Instance.PlayerId);
                return;
            }

            Debug.Log("[Auth] Initialising Unity Services…");
            await UnityServices.InitializeAsync();
            Debug.Log("[Auth] Unity Services initialised.");

            if (!AuthenticationService.Instance.IsSignedIn)
            {
                Debug.Log("[Auth] Signing in anonymously…");
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
                Debug.Log("[Auth] Signed in — PlayerId: " + AuthenticationService.Instance.PlayerId);
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  HOST FLOW
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Authenticate → Allocate Relay → Create Lobby → Start NGO Host.
        /// </summary>
        public async void StartHost()
        {
            Debug.Log("[Host] StartHost() called.");
            try
            {
                await InitialiseAndAuthAsync();

                // 1. Allocate a Relay server for (maxPlayers - 1) non-host connections
                Debug.Log("[Host] Allocating Relay…");
                Allocation allocation = await RelayService.Instance.CreateAllocationAsync(maxPlayers - 1);
                joinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
                Debug.Log("[Host] Relay allocated. Join Code: " + joinCode);
                OnJoinCodeReceived?.Invoke(joinCode);

                // 2. Configure NGO's UnityTransport to use Relay
                var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
                transport.SetRelayServerData(new RelayServerData(allocation, "dtls"));
                Debug.Log("[Host] UnityTransport configured for Relay (DTLS).");

                // 3. Create a Lobby and store the join code in its data
                Debug.Log("[Host] Creating Lobby '" + lobbyName + "'…");
                var lobbyOptions = new CreateLobbyOptions
                {
                    IsPrivate = false,
                    Data = new Dictionary<string, DataObject>
                    {
                        { "RelayJoinCode", new DataObject(DataObject.VisibilityOptions.Public, joinCode) }
                    }
                };
                activeLobby = await LobbyService.Instance.CreateLobbyAsync(lobbyName, maxPlayers, lobbyOptions);
                lobbyHeartbeatTimer = LobbyHeartbeatInterval;
                Debug.Log("[Host] Lobby created — LobbyId: " + activeLobby.Id);

                // 4. Start NGO as Host
                NetworkManager.Singleton.StartHost();
                Debug.Log("[Host] NGO Host started. Waiting for clients…");
                OnConnectedAsHost?.Invoke();
            }
            catch (Exception e)
            {
                string msg = "[Host] StartHost failed: " + e.Message;
                Debug.LogError(msg);
                OnConnectionFailed?.Invoke(msg);
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  CLIENT FLOW
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Authenticate → Query Lobby by join code → Join Relay → Start NGO Client.
        /// </summary>
        public async void StartClient(string inputJoinCode)
        {
            Debug.Log("[Client] StartClient() called with code: " + inputJoinCode);
            try
            {
                await InitialiseAndAuthAsync();

                // 1. Query public lobbies for one that has the matching Relay join code
                Debug.Log("[Client] Querying lobbies for matching join code…");
                var queryOptions = new QueryLobbiesOptions
                {
                    Count = 10,
                    Filters = new List<QueryFilter>
                    {
                        new QueryFilter(QueryFilter.FieldOptions.AvailableSlots, "0", QueryFilter.OpOptions.GT)
                    }
                };
                QueryResponse queryResponse = await LobbyService.Instance.QueryLobbiesAsync(queryOptions);
                Debug.Log("[Client] Found " + queryResponse.Results.Count + " open lobbies.");

                Lobby targetLobby = null;
                foreach (var lobby in queryResponse.Results)
                {
                    if (lobby.Data != null &&
                        lobby.Data.TryGetValue("RelayJoinCode", out var codeEntry) &&
                        codeEntry.Value == inputJoinCode)
                    {
                        targetLobby = lobby;
                        break;
                    }
                }

                if (targetLobby == null)
                {
                    // Fallback: join by the Relay code directly without a lobby match
                    Debug.LogWarning("[Client] No matching Lobby found — attempting direct Relay join.");
                }
                else
                {
                    Debug.Log("[Client] Joining Lobby: " + targetLobby.Id);
                    activeLobby = await LobbyService.Instance.JoinLobbyByIdAsync(targetLobby.Id);
                    Debug.Log("[Client] Lobby joined successfully.");
                }

                // 2. Join the Relay allocation using the provided code
                Debug.Log("[Client] Joining Relay with code: " + inputJoinCode);
                JoinAllocation joinAllocation = await RelayService.Instance.JoinAllocationAsync(inputJoinCode);
                Debug.Log("[Client] Relay joined. AllocationId: " + joinAllocation.AllocationId);

                // 3. Configure NGO transport
                var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
                transport.SetRelayServerData(new RelayServerData(joinAllocation, "dtls"));
                Debug.Log("[Client] UnityTransport configured for Relay join.");

                // 4. Start NGO as Client
                NetworkManager.Singleton.StartClient();
                Debug.Log("[Client] NGO Client started. Connecting to host…");
                OnConnectedAsClient?.Invoke();
            }
            catch (Exception e)
            {
                string msg = "[Client] StartClient failed: " + e.Message;
                Debug.LogError(msg);
                OnConnectionFailed?.Invoke(msg);
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  Disconnect
        // ──────────────────────────────────────────────────────────────
        public async void Disconnect()
        {
            Debug.Log("[Network] Disconnect() called.");
            try
            {
                if (activeLobby != null)
                {
                    if (NetworkManager.Singleton.IsHost)
                    {
                        await LobbyService.Instance.DeleteLobbyAsync(activeLobby.Id);
                        Debug.Log("[Network] Lobby deleted (host left).");
                    }
                    else
                    {
                        await LobbyService.Instance.RemovePlayerAsync(
                            activeLobby.Id,
                            AuthenticationService.Instance.PlayerId);
                        Debug.Log("[Network] Player removed from lobby.");
                    }
                    activeLobby = null;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Network] Lobby cleanup failed: " + e.Message);
            }
            finally
            {
                if (NetworkManager.Singleton.IsHost || NetworkManager.Singleton.IsClient)
                    NetworkManager.Singleton.Shutdown();
                Debug.Log("[Network] NGO shutdown complete.");
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  Connection Approval (Host-side)
        // ──────────────────────────────────────────────────────────────
        private void HandleConnectionApproval(
            NetworkManager.ConnectionApprovalRequest request,
            NetworkManager.ConnectionApprovalResponse response)
        {
            int currentPlayers = NetworkManager.Singleton.ConnectedClientsIds.Count;
            bool approved = currentPlayers < maxPlayers;
            response.Approved = approved;
            response.CreatePlayerObject = false; // Spawn player objects manually later
            Debug.Log($"[Approval] Client {request.ClientNetworkId} — approved={approved} ({currentPlayers}/{maxPlayers})");
        }

        // ──────────────────────────────────────────────────────────────
        //  NGO Callbacks
        // ──────────────────────────────────────────────────────────────
        private void OnClientConnected(ulong clientId)
        {
            Debug.Log($"[Network] Client connected — ClientId: {clientId}");
            OnPlayerJoined?.Invoke(clientId);
        }

        private void OnClientDisconnected(ulong clientId)
        {
            Debug.Log($"[Network] Client disconnected — ClientId: {clientId}");
            OnPlayerLeft?.Invoke(clientId);
        }

        // ──────────────────────────────────────────────────────────────
        //  Android App Backgrounding
        // ──────────────────────────────────────────────────────────────
        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
            {
                Debug.Log("[Network] App paused (backgrounded). Maintaining connection…");
                // On mobile, NGO keeps the UDP socket alive as long as the OS allows.
                // If the OS kills the socket, the client will time out and receive
                // OnClientDisconnect — handle reconnection flow there.
            }
            else
            {
                Debug.Log("[Network] App resumed. Connection state: " +
                          (NetworkManager.Singleton.IsConnectedClient ? "Connected" : "Disconnected"));
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  Lobby Heartbeat (prevents 30-second lobby expiry)
        // ──────────────────────────────────────────────────────────────
        private async Task SendLobbyHeartbeat()
        {
            try
            {
                await LobbyService.Instance.SendHeartbeatPingAsync(activeLobby.Id);
                Debug.Log("[Lobby] Heartbeat sent.");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Lobby] Heartbeat failed: " + e.Message);
            }
        }
    }
}
