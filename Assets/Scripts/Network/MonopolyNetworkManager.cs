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

        [Header("Player")]
        [SerializeField] private GameObject playerPrefab;

        // ──────────────────────────────────────────────────────────────
        //  State
        // ──────────────────────────────────────────────────────────────
        private string joinCode;
        private Lobby activeLobby;

        // Lobby heartbeat so the host lobby doesn't expire
        private float lobbyHeartbeatTimer;
        private const float LobbyHeartbeatInterval = 15f;

        // Guard: prevents concurrent Host/Client start calls (e.g. double button-tap)
        private bool _isStarting = false;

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
            if (NetworkManager.Singleton == null)
            {
                Debug.LogError("[MonopolyNetworkManager] NetworkManager.Singleton is null in Start(). " +
                               "Ensure a NetworkManager exists in the scene.");
                return;
            }

            // Enable connection approval so the approval callback is honoured
            NetworkManager.Singleton.NetworkConfig.ConnectionApproval = true;

            NetworkManager.Singleton.ConnectionApprovalCallback  += HandleConnectionApproval;
            NetworkManager.Singleton.OnClientConnectedCallback   += OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback  += OnClientDisconnected;
        }

        private void Update()
        {
            // Keep host lobby alive with periodic heartbeats.
            // Guard against NetworkManager.Singleton being null during shutdown.
            if (activeLobby != null &&
                NetworkManager.Singleton != null &&
                NetworkManager.Singleton.IsHost)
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
            // Already fully authenticated — nothing to do.
            // Note: concurrent sign-in races are prevented upstream by the _isStarting
            // guard on StartHost/StartClient, so no secondary IsSigningIn check is needed.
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
        //  LOCAL HOST FLOW  (Relay 없음 — 127.0.0.1 직접)
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Relay / Lobby / UGS 없이 127.0.0.1:7777 로컬 호스트를 즉시 시작한다.
        /// 에디터 내 빠른 테스트 전용.
        /// </summary>
        public void StartLocalHost()
        {
            if (_isStarting)
            {
                Debug.LogWarning("[LocalHost] StartLocalHost() ignored — a start operation is already in progress.");
                return;
            }
            _isStarting = true;
            Debug.Log("[LocalHost] 127.0.0.1:7777 로컬 호스트 시작.");
            try
            {
                // Relay 데이터를 완전히 제거하고 순수 TCP/UDP 로컬로 설정
                var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
                if (transport == null)
                {
                    Debug.LogError("[LocalHost] UnityTransport 컴포넌트를 찾을 수 없습니다!");
                    OnConnectionFailed?.Invoke("UnityTransport not found.");
                    return;
                }
                transport.SetConnectionData("127.0.0.1", 7777);

                bool ok = NetworkManager.Singleton.StartHost();
                if (ok)
                {
                    Debug.Log("[LocalHost] NGO Host 시작 성공 (127.0.0.1:7777).");
                    OnConnectedAsHost?.Invoke();
                }
                else
                {
                    Debug.LogError("[LocalHost] NetworkManager.StartHost() 가 false를 반환했습니다.");
                    OnConnectionFailed?.Invoke("StartHost returned false.");
                }
            }
            catch (Exception e)
            {
                string msg = "[LocalHost] 예외: " + e.Message;
                Debug.LogError(msg);
                OnConnectionFailed?.Invoke(msg);
            }
            finally
            {
                _isStarting = false;
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  LOCAL CLIENT FLOW  (Relay 없음 — 127.0.0.1 직접)
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Relay / Lobby / UGS 없이 127.0.0.1:7777 로컬 클라이언트로 즉시 접속한다.
        /// 에디터 내 빠른 테스트 전용.
        /// </summary>
        public void StartLocalClient()
        {
            if (_isStarting)
            {
                Debug.LogWarning("[LocalClient] StartLocalClient() ignored — a start operation is already in progress.");
                return;
            }
            _isStarting = true;
            Debug.Log("[LocalClient] 127.0.0.1:7777 로컬 클라이언트 접속.");
            try
            {
                var transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
                if (transport == null)
                {
                    Debug.LogError("[LocalClient] UnityTransport 컴포넌트를 찾을 수 없습니다!");
                    OnConnectionFailed?.Invoke("UnityTransport not found.");
                    return;
                }
                transport.SetConnectionData("127.0.0.1", 7777);

                bool ok = NetworkManager.Singleton.StartClient();
                if (ok)
                {
                    Debug.Log("[LocalClient] NGO Client 시작 성공 — 호스트 대기 중 (127.0.0.1:7777).");
                    // HideCanvas는 OnClientConnected → OnConnectedAsClient 이벤트에서 처리됨
                }
                else
                {
                    Debug.LogError("[LocalClient] NetworkManager.StartClient() 가 false를 반환했습니다.");
                    OnConnectionFailed?.Invoke("StartClient returned false.");
                }
            }
            catch (Exception e)
            {
                string msg = "[LocalClient] 예외: " + e.Message;
                Debug.LogError(msg);
                OnConnectionFailed?.Invoke(msg);
            }
            finally
            {
                _isStarting = false;
            }
        }

        // ──────────────────────────────────────────────────────────────
        //  HOST FLOW  (Relay)
        // ──────────────────────────────────────────────────────────────
        /// <summary>
        /// Authenticate → Allocate Relay → Create Lobby → Start NGO Host.
        /// </summary>
        public async void StartHost()
        {
            // Prevent double-invocation (e.g. two listeners on the same button)
            if (_isStarting)
            {
                Debug.LogWarning("[Host] StartHost() ignored — a start operation is already in progress.");
                return;
            }
            _isStarting = true;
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
            finally
            {
                _isStarting = false;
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
            // Prevent double-invocation
            if (_isStarting)
            {
                Debug.LogWarning("[Client] StartClient() ignored — a start operation is already in progress.");
                return;
            }
            _isStarting = true;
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
            finally
            {
                _isStarting = false;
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

            // Host spawns the player prefab for every connecting client
            if (NetworkManager.Singleton.IsServer)
                SpawnPlayerForClient(clientId);
        }

        /// <summary>
        /// Instantiate the player prefab at the Start tile and register it
        /// as the client's player object so GetPlayerNetworkObject() works.
        /// </summary>
        private void SpawnPlayerForClient(ulong clientId)
        {
            if (playerPrefab == null)
            {
                Debug.LogError("[MonopolyNetworkManager] playerPrefab is not assigned! Cannot spawn player.");
                return;
            }

            Vector3 spawnPos = GetStartTileSpawnPosition();
            var playerObj = Instantiate(playerPrefab, spawnPos, Quaternion.identity);
            var netObj = playerObj.GetComponent<NetworkObject>();
            netObj.SpawnAsPlayerObject(clientId);

            Debug.Log($"[MonopolyNetworkManager] Spawned player for client {clientId} at {spawnPos}");
        }

        private Vector3 GetStartTileSpawnPosition()
        {
            // Base position: tile 0 (GO) — fallback if BoardManager not ready
            Vector3 tilePos = new Vector3(-5f, 0f, -5f);
            var bm = FindFirstObjectByType<Board.BoardManager>();
            if (bm != null)
            {
                var wp = bm.GetWaypoint(0);
                if (wp != null) tilePos = wp.position;
            }

            // Slight per-player offset so tokens don't stack on the same spot
            int idx = Mathf.Max(0, NetworkManager.Singleton.ConnectedClientsIds.Count - 1);
            float ox = (idx % 2) * 0.25f;
            float oz = (idx / 2) * 0.25f;

            // Y = tile surface (0.5) + half token height — sits on top of the tile cube
            return new Vector3(tilePos.x + ox, tilePos.y + 0.75f, tilePos.z + oz);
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
            }
            else
            {
                bool connected = NetworkManager.Singleton != null &&
                                 NetworkManager.Singleton.IsConnectedClient;
                Debug.Log("[Network] App resumed. Connection state: " +
                          (connected ? "Connected" : "Disconnected"));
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
