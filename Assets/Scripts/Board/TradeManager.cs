using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// Manages the trade flow between two players: offer, counter-offer,
    /// accept, reject. Host validates and executes all asset swaps.
    /// </summary>
    public class TradeManager : NetworkBehaviour
    {
        public static TradeManager Instance { get; private set; }

        public System.Action<Network.TradeOfferPayload> OnTradeOfferReceived;
        public System.Action OnTradeCompleted;
        public System.Action OnTradeCancelled;

        [ServerRpc(RequireOwnership = false)]
        public void ProposeTradeServerRpc(Network.TradeOfferPayload offer, ServerRpcParams rpcParams = default)
        {
            // TODO: Validate offer, forward to target player via ClientRpc
        }

        [ServerRpc(RequireOwnership = false)]
        public void AcceptTradeServerRpc(ServerRpcParams rpcParams = default)
        {
            // TODO: Validate both parties, execute asset swap
        }

        [ServerRpc(RequireOwnership = false)]
        public void RejectTradeServerRpc(ServerRpcParams rpcParams = default)
        {
            // TODO: Cancel trade, notify both parties
        }

        [ClientRpc]
        private void ShowTradeOfferClientRpc(Network.TradeOfferPayload offer, ClientRpcParams rpcParams = default)
        {
            // TODO: Display trade popup on target client
        }

        private void ExecuteTradeSwap(Network.TradeOfferPayload offer)
        {
            // TODO: Server-only — transfer properties and cash between players
        }
    }
}
