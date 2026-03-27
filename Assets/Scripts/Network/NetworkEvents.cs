using Unity.Netcode;

namespace Monopoly.Network
{
    /// <summary>
    /// Custom network event definitions and INetworkSerializable structs
    /// for game-specific data exchange (trade offers, auction bids, etc.).
    /// </summary>
    public struct DiceResultPayload : INetworkSerializable
    {
        public int Die1;
        public int Die2;
        public bool IsDoubles;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Die1);
            serializer.SerializeValue(ref Die2);
            serializer.SerializeValue(ref IsDoubles);
        }
    }

    public struct TradeOfferPayload : INetworkSerializable
    {
        public ulong InitiatorId;
        public ulong TargetId;
        public int OfferedCash;
        public int RequestedCash;
        // TODO: Add property lists via NetworkSerializable arrays

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref InitiatorId);
            serializer.SerializeValue(ref TargetId);
            serializer.SerializeValue(ref OfferedCash);
            serializer.SerializeValue(ref RequestedCash);
        }
    }

    public struct AuctionBidPayload : INetworkSerializable
    {
        public ulong BidderId;
        public int PropertyIndex;
        public int BidAmount;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref BidderId);
            serializer.SerializeValue(ref PropertyIndex);
            serializer.SerializeValue(ref BidAmount);
        }
    }
}
