using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// Concrete tile for buyable properties (streets, railroads, utilities).
    /// NetworkVariables track owner, house count, and mortgage — all server-write.
    /// Landing logic: unowned → prompt buy; owned + unmortgaged → charge rent.
    /// </summary>
    public class PropertyTile : TileBase
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Property Configuration")]
        [SerializeField] private PropertyData propertyData;

        // ── NetworkVariables ─────────────────────────────────────────────
        // ulong.MaxValue == "no owner"
        private NetworkVariable<ulong> ownerClientId = new NetworkVariable<ulong>(ulong.MaxValue,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>   houseCount    = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool>  isMortgaged   = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Public reads ─────────────────────────────────────────────────
        public PropertyData Data         => propertyData;
        public ulong        PropertyOwnerId => ownerClientId.Value;
        public int          HouseCount    => houseCount.Value;
        public bool         IsMortgaged   => isMortgaged.Value;
        public bool         IsOwned       => ownerClientId.Value != ulong.MaxValue;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            ownerClientId.OnValueChanged += (_, newOwner) =>
                Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' owner changed → {newOwner}");
            houseCount.OnValueChanged += (_, n) =>
                Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' houses → {n}");
        }

        // ── Landing Logic (server-only, called by BoardManager) ───────────
        public override void OnPlayerLanded(Player.PlayerData playerData)
        {
            if (!IsServer) return;
            if (propertyData == null) return;

            ulong landerId = playerData.GetOwnerClientId();

            if (!IsOwned)
            {
                // Unowned — notify all clients to show the buy/pass prompt
                Debug.Log($"[PropertyTile] '{propertyData.propertyName}' is unowned. " +
                          $"Client {landerId} may buy for ${propertyData.purchasePrice}.");
                NotifyUnownedClientRpc(landerId, propertyData.purchasePrice);
            }
            else if (ownerClientId.Value == landerId)
            {
                Debug.Log($"[PropertyTile] Client {landerId} landed on their own property.");
            }
            else if (isMortgaged.Value)
            {
                Debug.Log($"[PropertyTile] '{propertyData.propertyName}' is mortgaged — no rent.");
            }
            else
            {
                // Owned by someone else — charge rent
                int rent = CalculateRent();
                Debug.Log($"[PropertyTile] Charging ${rent} rent to client {landerId} " +
                          $"(owner: {ownerClientId.Value}).");

                bool paid = playerData.TryDeductMoney(rent);
                if (paid)
                {
                    var ownerData = Core.GameManager.Instance?.GetPlayerData(ownerClientId.Value);
                    ownerData?.AddMoney(rent);
                    Debug.Log($"[PropertyTile] Rent transferred: ${rent} to client {ownerClientId.Value}.");
                    NotifyRentChargedClientRpc(landerId, ownerClientId.Value, rent);
                }
                else
                {
                    Debug.Log($"[PropertyTile] Client {landerId} cannot afford rent — declaring bankrupt.");
                    playerData.DeclareBankrupt();
                }
            }
        }

        public override void OnPlayerPassed(Player.PlayerData playerData)
        {
            // Properties have no effect on passing; GO tile handles salary.
        }

        // ── Rent Calculation ─────────────────────────────────────────────
        /// <summary>Returns the current rent owed when landing here (unmortgaged).</summary>
        public int CalculateRent()
        {
            if (propertyData == null || isMortgaged.Value) return 0;

            // Railroad: rent scales with number of railroads owned by same player
            if (propertyData.colorGroup == ColorGroup.Railroad)
            {
                int rrCount = CountOwnedInGroup(ColorGroup.Railroad);
                int[] rrRents = { 0, 25, 50, 100, 200 };
                return rrCount <= 4 ? rrRents[rrCount] : rrRents[4];
            }

            // Utility: 4× or 10× last dice roll handled by GameManager in Phase 4
            if (propertyData.colorGroup == ColorGroup.Utility)
            {
                return propertyData.baseRent; // placeholder — dice-multiplied in full pass
            }

            // Standard property — base rent doubled if owner has full color group
            if (houseCount.Value == 0)
            {
                bool monopoly = OwnsFullColorGroup();
                return monopoly ? propertyData.baseRent * 2 : propertyData.baseRent;
            }

            return houseCount.Value switch
            {
                1 => propertyData.rent1House,
                2 => propertyData.rent2Houses,
                3 => propertyData.rent3Houses,
                4 => propertyData.rent4Houses,
                5 => propertyData.rentHotel,
                _ => propertyData.baseRent
            };
        }

        // ── Server-only Mutators ─────────────────────────────────────────

        /// <summary>Assign this property to a new owner (server-only).</summary>
        public void SetOwner(ulong clientId)
        {
            if (!IsServer) return;
            ownerClientId.Value = clientId;
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' ownership set to client {clientId}.");
        }

        /// <summary>Increment house count up to 5 (hotel = 5) — server-only.</summary>
        public void AddHouse()
        {
            if (!IsServer) return;
            if (houseCount.Value >= 5)
            {
                Debug.LogWarning($"[PropertyTile] '{propertyData?.propertyName}' already has a hotel.");
                return;
            }
            houseCount.Value++;
            string label = houseCount.Value == 5 ? "hotel" : $"{houseCount.Value} house(s)";
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' → {label}.");
        }

        /// <summary>Mortgage or un-mortgage this property (server-only).</summary>
        public void SetMortgaged(bool mortgaged)
        {
            if (!IsServer) return;
            isMortgaged.Value = mortgaged;
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' mortgage → {mortgaged}.");
        }

        /// <summary>Server-only: the landing player buys this property.</summary>
        public void BuyProperty(ulong buyerClientId)
        {
            if (!IsServer || IsOwned) return;
            var data = Core.GameManager.Instance?.GetPlayerData(buyerClientId);
            if (data == null) return;

            bool paid = data.TryDeductMoney(propertyData.purchasePrice);
            if (!paid)
            {
                Debug.LogWarning($"[PropertyTile] Client {buyerClientId} cannot afford ${propertyData.purchasePrice}.");
                return;
            }

            SetOwner(buyerClientId);
            data.AddProperty(BoardIndex);
            Debug.Log($"[PropertyTile] Client {buyerClientId} bought '{propertyData.propertyName}' for ${propertyData.purchasePrice}.");
            NotifyPurchasedClientRpc(buyerClientId, propertyData.propertyName, propertyData.purchasePrice);
        }

        // ── Helpers ──────────────────────────────────────────────────────
        private bool OwnsFullColorGroup()
        {
            var owner  = ownerClientId.Value;
            var group  = propertyData.colorGroup;
            var allTiles = FindObjectsByType<PropertyTile>(FindObjectsSortMode.None);
            return allTiles.All(t =>
                t.propertyData != null &&
                t.propertyData.colorGroup == group &&
                t.ownerClientId.Value == owner);
        }

        private int CountOwnedInGroup(ColorGroup group)
        {
            var owner    = ownerClientId.Value;
            var allTiles = FindObjectsByType<PropertyTile>(FindObjectsSortMode.None);
            return allTiles.Count(t =>
                t.propertyData != null &&
                t.propertyData.colorGroup == group &&
                t.ownerClientId.Value == owner);
        }

        // ── ClientRpcs (UI notifications — wired to popups in Phase 4) ───
        [ClientRpc]
        private void NotifyUnownedClientRpc(ulong landerId, int price)
        {
            Debug.Log($"[PropertyTile] CLIENT: Tile unowned — lander {landerId} can buy for ${price}.");
        }

        [ClientRpc]
        private void NotifyRentChargedClientRpc(ulong payerId, ulong receiverId, int amount)
        {
            Debug.Log($"[PropertyTile] CLIENT: Client {payerId} paid ${amount} rent to {receiverId}.");
        }

        [ClientRpc]
        private void NotifyPurchasedClientRpc(ulong buyerId, string propName, int price)
        {
            Debug.Log($"[PropertyTile] CLIENT: Client {buyerId} purchased '{propName}' for ${price}.");
        }
    }
}
