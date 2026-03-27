using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Monopoly.UI
{
    /// <summary>
    /// Full-screen trade proposal interface. Both players see live-synced
    /// offer/request panels. Drag-to-add properties, slider for cash.
    /// </summary>
    public class TradePopup : MonoBehaviour
    {
        [Header("Player Panels")]
        [SerializeField] private Transform offeredItemsContainer;
        [SerializeField] private Transform requestedItemsContainer;

        [Header("Cash")]
        [SerializeField] private Slider offeredCashSlider;
        [SerializeField] private Slider requestedCashSlider;
        [SerializeField] private TextMeshProUGUI offeredCashText;
        [SerializeField] private TextMeshProUGUI requestedCashText;

        [Header("Buttons")]
        [SerializeField] private Button proposeButton;
        [SerializeField] private Button acceptButton;
        [SerializeField] private Button rejectButton;
        [SerializeField] private Button cancelButton;

        [Header("Info")]
        [SerializeField] private TextMeshProUGUI targetPlayerNameText;

        public void OpenForInitiator(ulong targetPlayerId)
        {
            // TODO: Show trade screen, load initiator's and target's assets
        }

        public void OpenForTarget(Network.TradeOfferPayload offer)
        {
            // TODO: Show received trade offer, enable accept/reject
        }

        public void UpdateOfferDisplay(Network.TradeOfferPayload offer)
        {
            // TODO: Refresh UI to reflect current offer state
        }

        public void Hide()
        {
            // TODO: Close trade popup
        }
    }
}
