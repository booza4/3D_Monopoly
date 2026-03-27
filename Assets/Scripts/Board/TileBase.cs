using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    public enum TileType
    {
        Property,
        Railroad,
        Utility,
        CommunityChest,
        Chance,
        IncomeTax,
        LuxuryTax,
        Go,
        Jail,
        GoToJail,
        FreeParking
    }

    /// <summary>
    /// Abstract base class for all board tiles.
    /// Non-property tiles (Tax, Jail, Go, etc.) inherit and implement the two abstract methods.
    /// </summary>
    public abstract class TileBase : NetworkBehaviour
    {
        [Header("Tile Info")]
        [SerializeField] private string   tileName;
        [SerializeField] private TileType tileType;
        [SerializeField] private int      boardIndex;

        public string   TileName   => tileName;
        public TileType Type       => tileType;
        public int      BoardIndex => boardIndex;

        /// <summary>
        /// Called server-side when a player token stops on this tile.
        /// Implement the tile's landing effect (e.g. charge tax, send to jail).
        /// </summary>
        public abstract void OnPlayerLanded(Player.PlayerData playerData);

        /// <summary>
        /// Called server-side for each tile a token passes over (not stops on).
        /// Normally only the GO tile uses this to grant the $200 salary.
        /// </summary>
        public abstract void OnPlayerPassed(Player.PlayerData playerData);
    }
}
