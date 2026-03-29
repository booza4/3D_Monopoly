using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// Timed auction system when a player declines to purchase a property.
    /// All non-bankrupt players can bid. Host resolves highest bidder.
    /// </summary>
    public class AuctionManager : NetworkBehaviour
    {
        public static AuctionManager Instance { get; private set; }

        [Header("Settings")]
#pragma warning disable CS0414
        [SerializeField] private float biddingTimerDuration = 15f;
#pragma warning restore CS0414

        private NetworkVariable<int> auctionPropertyIndex = new NetworkVariable<int>();
        private NetworkVariable<int> currentHighBid = new NetworkVariable<int>();
        private NetworkVariable<ulong> currentHighBidder = new NetworkVariable<ulong>();
        private NetworkVariable<float> biddingTimeRemaining = new NetworkVariable<float>();
        private NetworkVariable<bool> isAuctionActive = new NetworkVariable<bool>();

        public System.Action<int> OnAuctionStarted;   // property index
        public System.Action<ulong, int> OnAuctionEnded; // winner, winning bid

        public void StartAuction(int propertyIndex)
        {
            // TODO: Server-only — initialize auction state, notify all clients
        }

        [ServerRpc(RequireOwnership = false)]
        public void PlaceBidServerRpc(int bidAmount, ServerRpcParams rpcParams = default)
        {
            // TODO: Validate bid > current high bid, update state, reset timer
        }

        private void ResolveAuction()
        {
            // TODO: Server-only — award property to highest bidder, deduct funds
        }

        [ClientRpc]
        private void UpdateAuctionDisplayClientRpc(int highBid, ulong highBidderId)
        {
            // TODO: Update auction UI on all clients
        }
    }
}
