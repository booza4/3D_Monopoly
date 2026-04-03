using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Player
{
    /// <summary>
    /// Synchronized per-player data: wallet, owned properties, jail state, bankruptcy.
    /// All write operations are server-authoritative.
    /// Attach this alongside PlayerToken on the player prefab.
    /// </summary>
    public class PlayerData : NetworkBehaviour
    {
        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<int> money = new NetworkVariable<int>(1500,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private NetworkVariable<bool> isBankrupt = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private NetworkVariable<int> jailTurnsRemaining = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private NetworkVariable<int> getOutOfJailCards = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private NetworkVariable<FixedString64Bytes> displayName =
            new NetworkVariable<FixedString64Bytes>("Player",
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // NetworkList must be initialised in Awake (before OnNetworkSpawn)
        private NetworkList<int> ownedPropertyIndices;

        // ── Public reads ─────────────────────────────────────────────────
        public int    Money                => money.Value;
        public bool   IsBankrupt           => isBankrupt.Value;
        public int    JailTurnsRemaining   => jailTurnsRemaining.Value;
        public int    GetOutOfJailCards    => getOutOfJailCards.Value;
        public string DisplayName          => displayName.Value.ToString();
        public bool   IsInJail             => jailTurnsRemaining.Value > 0;

        // Expose NGO's built-in OwnerClientId through a named helper (avoids shadowing the property)
        public ulong GetOwnerClientId() => OwnerClientId;

        // ── 정적 레지스트리 (UI에서 ClientId로 빠르게 조회) ────────────────────
        private static readonly Dictionary<ulong, PlayerData> _registry = new();

        /// <summary>
        /// 씬 검색 없이 ClientId 로 PlayerData 를 즉시 반환.
        /// OnNetworkSpawn 에서 등록, OnNetworkDespawn 에서 해제.
        /// </summary>
        public static PlayerData FindByClientId(ulong clientId)
            => _registry.TryGetValue(clientId, out var d) ? d : null;

        // ── Events (local, observable by UI) ─────────────────────────────
        public event Action<int, int> OnMoneyChanged;   // (oldVal, newVal)
        public event Action           OnBankrupted;

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            ownedPropertyIndices = new NetworkList<int>();
        }

        public override void OnNetworkSpawn()
        {
            // 정적 레지스트리에 등록 — UI가 ClientId로 즉시 조회 가능
            _registry[OwnerClientId] = this;

            money.OnValueChanged += (prev, next) =>
            {
                Debug.Log($"[PlayerData] Client {OwnerClientId}: money {prev} → {next}");
                OnMoneyChanged?.Invoke(prev, next);
            };
            isBankrupt.OnValueChanged += (_, bankrupt) =>
            {
                if (bankrupt)
                {
                    Debug.Log($"[PlayerData] Client {OwnerClientId} is BANKRUPT.");
                    OnBankrupted?.Invoke();
                }
            };

            Debug.Log($"[PlayerData] Spawned for client {OwnerClientId}. " +
                      $"Starting wallet: ${money.Value}");

            // 서버: GameManager에 자동 등록 (타이밍 이슈 방지)
            if (IsServer)
            {
                var gm = Core.GameManager.GetInstance();
                if (gm != null)
                {
                    gm.RegisterPlayer(OwnerClientId, this);
                    Debug.Log($"[PlayerData] GameManager에 자동 등록 완료 — ClientId={OwnerClientId}");
                }
                else
                {
                    Debug.LogWarning($"[PlayerData] GameManager를 찾을 수 없음 — 지연 등록 시도.");
                    _ = DeferredRegisterAsync(destroyCancellationToken);
                }
            }
        }

        private async Awaitable DeferredRegisterAsync(System.Threading.CancellationToken token)
        {
            try
            {
                float timeout = 10f, elapsed = 0f;
                while (elapsed < timeout)
                {
                    var gm = Core.GameManager.GetInstance();
                    if (gm != null)
                    {
                        gm.RegisterPlayer(OwnerClientId, this);
                        Debug.Log($"[PlayerData] GameManager 지연 등록 완료 — ClientId={OwnerClientId} ({elapsed:F2}s)");
                        return;
                    }
                    elapsed += Time.deltaTime;
                    await Awaitable.NextFrameAsync(token);
                }
                Debug.LogError($"[PlayerData] GameManager 지연 등록 실패 — {timeout}초 타임아웃.");
            }
            catch (System.OperationCanceledException) {}
        }

        public override void OnNetworkDespawn()
        {
            _registry.Remove(OwnerClientId);
        }

        // ── Server Mutators ───────────────────────────────────────────────

        /// <summary>Add money to this player's wallet (server-only).</summary>
        public void AddMoney(int amount)
        {
            if (!IsServer) return;
            if (amount <= 0) return;
            money.Value += amount;
            Debug.Log($"[PlayerData] Client {OwnerClientId}: +${amount} → ${money.Value}");
        }

        /// <summary>
        /// Attempt to deduct money. Returns true on success, false if insufficient funds.
        /// </summary>
        public bool TryDeductMoney(int amount)
        {
            if (!IsServer) return false;
            if (amount <= 0) return true;
            if (money.Value < amount)
            {
                Debug.LogWarning($"[PlayerData] Client {OwnerClientId} cannot afford ${amount} (has ${money.Value}).");
                return false;
            }
            money.Value -= amount;
            Debug.Log($"[PlayerData] Client {OwnerClientId}: -${amount} → ${money.Value}");
            return true;
        }

        /// <summary>
        /// TryDeductMoney 의 명시적 별칭. 잔액 부족 시 false 반환.
        /// 서버 전용 — 클라이언트에서는 SpendMoneyServerRpc 를 사용하세요.
        /// </summary>
        public bool SpendMoney(int amount) => TryDeductMoney(amount);

        // ── ServerRpc — 클라이언트 → 서버 지갑 요청 ──────────────────────
        // 클라이언트가 직접 money NetworkVariable 을 쓸 수 없으므로
        // ServerRpc 를 통해 서버에 요청하고, 서버가 검증 후 처리합니다.

        /// <summary>
        /// [클라이언트 호출] 서버에 amount 만큼 입금을 요청합니다.
        /// 음수·0 값은 서버에서 무시됩니다.
        /// </summary>
        [ServerRpc(RequireOwnership = true)]
        public void AddMoneyServerRpc(int amount)
        {
            if (amount <= 0)
            {
                Debug.LogWarning($"[PlayerData] AddMoneyServerRpc: 유효하지 않은 금액 {amount} — 무시.");
                return;
            }
            AddMoney(amount);
        }

        /// <summary>
        /// [클라이언트 호출] 서버에 amount 만큼 출금을 요청합니다.
        /// 잔액 부족 시 서버가 거절하고 클라이언트에 결과를 알립니다.
        /// </summary>
        [ServerRpc(RequireOwnership = true)]
        public void SpendMoneyServerRpc(int amount)
        {
            if (amount <= 0)
            {
                Debug.LogWarning($"[PlayerData] SpendMoneyServerRpc: 유효하지 않은 금액 {amount} — 무시.");
                return;
            }

            bool success = TryDeductMoney(amount);
            // 결과를 요청자에게만 알림 (OwnerClientId 대상 TargetedClientRpc)
            NotifySpendResultClientRpc(amount, success, new ClientRpcParams
            {
                Send = new ClientRpcSendParams
                {
                    TargetClientIds = new[] { OwnerClientId }
                }
            });
        }

        [ClientRpc]
        private void NotifySpendResultClientRpc(int amount, bool success, ClientRpcParams _ = default)
        {
            if (success)
                Debug.Log($"[PlayerData] 출금 성공 — ${amount} 차감.");
            else
                Debug.LogWarning($"[PlayerData] 출금 실패 — 잔액 부족 (요청: ${amount}, 현재 잔고: ${money.Value}).");
        }

        /// <summary>Register a newly purchased property board index (server-only).</summary>
        public void AddProperty(int propertyIndex)
        {
            if (!IsServer) return;
            if (!ownedPropertyIndices.Contains(propertyIndex))
            {
                ownedPropertyIndices.Add(propertyIndex);
                Debug.Log($"[PlayerData] Client {OwnerClientId}: added property index {propertyIndex}.");
            }
        }

        /// <summary>Remove a property (mortgage sell / bankruptcy) (server-only).</summary>
        public void RemoveProperty(int propertyIndex)
        {
            if (!IsServer) return;
            if (ownedPropertyIndices.Contains(propertyIndex))
            {
                ownedPropertyIndices.Remove(propertyIndex);
                Debug.Log($"[PlayerData] Client {OwnerClientId}: removed property index {propertyIndex}.");
            }
        }

        /// <summary>Place player in jail for 3 turns (server-only).</summary>
        public void SendToJail()
        {
            if (!IsServer) return;
            jailTurnsRemaining.Value = 3;
            Debug.Log($"[PlayerData] Client {OwnerClientId}: sent to jail for 3 turns.");
        }

        /// <summary>Decrement jail timer by one turn (server-only). Returns true when freed.</summary>
        public bool TickJailTurn()
        {
            if (!IsServer) return false;
            if (jailTurnsRemaining.Value > 0)
            {
                jailTurnsRemaining.Value--;
                Debug.Log($"[PlayerData] Client {OwnerClientId}: jail turns remaining → {jailTurnsRemaining.Value}");
            }
            return jailTurnsRemaining.Value <= 0;
        }

        /// <summary>Use a Get Out Of Jail Free card (server-only).</summary>
        public bool UseJailCard()
        {
            if (!IsServer || getOutOfJailCards.Value <= 0) return false;
            getOutOfJailCards.Value--;
            jailTurnsRemaining.Value = 0;
            Debug.Log($"[PlayerData] Client {OwnerClientId}: used jail card.");
            return true;
        }

        /// <summary>Declare this player bankrupt and notify GameManager (server-only).</summary>
        public void DeclareBankrupt()
        {
            if (!IsServer) return;
            isBankrupt.Value = true;
            Debug.Log($"[PlayerData] Client {OwnerClientId}: bankruptcy declared.");
            Core.GameManager.GetInstance()?.EliminatePlayer(OwnerClientId);
        }

        /// <summary>Set the player's display name (server-only).</summary>
        public void SetDisplayName(string name)
        {
            if (!IsServer) return;
            displayName.Value = new FixedString64Bytes(name);
        }
    }
}
