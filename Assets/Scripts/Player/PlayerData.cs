using System;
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
            Debug.Log($"[PlayerData] Spawned for client {OwnerClientId}. Starting money: ${money.Value}");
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
            Core.GameManager.Instance?.EliminatePlayer(OwnerClientId);
        }

        /// <summary>Set the player's display name (server-only).</summary>
        public void SetDisplayName(string name)
        {
            if (!IsServer) return;
            displayName.Value = new FixedString64Bytes(name);
        }
    }
}
