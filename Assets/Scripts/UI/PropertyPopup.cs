using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Monopoly.UI
{
    /// <summary>
    /// Modal popup for property interactions: buy, auction, mortgage/unmortgage,
    /// and property card detail view. Touch-friendly layout.
    /// </summary>
    public class PropertyPopup : MonoBehaviour
    {
        [Header("Card Display")]
        [SerializeField] private TextMeshProUGUI propertyNameText;
        [SerializeField] private TextMeshProUGUI priceText;
        [SerializeField] private TextMeshProUGUI rentText;
        [SerializeField] private Image colorBanner;
        [SerializeField] private Image cardImage;

        [Header("Action Buttons")]
        [SerializeField] private Button buyButton;
        [SerializeField] private Button auctionButton;
        [SerializeField] private Button mortgageButton;
        [SerializeField] private Button closeButton;

        public void ShowBuyPrompt(Board.PropertyData data, int playerMoney)
        {
            // TODO: Display property card with buy/auction options
        }

        public void ShowPropertyDetail(Board.PropertyData data, int houseCount, bool isMortgaged)
        {
            // TODO: Display full property card with current state
        }

        public void ShowMortgagePrompt(Board.PropertyData data)
        {
            // TODO: Display mortgage/unmortgage option
        }

        public void Hide()
        {
            // TODO: Close popup with animation
        }
    }
}
