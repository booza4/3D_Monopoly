using UnityEngine;

namespace Monopoly.Board
{
    public enum ColorGroup
    {
        Brown,
        LightBlue,
        Pink,
        Orange,
        Red,
        Yellow,
        Green,
        DarkBlue,
        Railroad,
        Utility
    }

    /// <summary>
    /// ScriptableObject holding static property card data.
    /// One asset per property on the board.
    /// </summary>
    [CreateAssetMenu(fileName = "NewProperty", menuName = "Monopoly/Property Data")]
    public class PropertyData : ScriptableObject
    {
        [Header("Identity")]
        public string propertyName;
        public ColorGroup colorGroup;
        public int boardIndex;

        [Header("Costs")]
        public int purchasePrice;
        public int mortgageValue;
        public int houseCost;

        [Header("Rent Table")]
        public int baseRent;
        public int rent1House;
        public int rent2Houses;
        public int rent3Houses;
        public int rent4Houses;
        public int rentHotel;

        [Header("Visual")]
        public Color bannerColor;
        public Sprite cardImage;
    }
}
