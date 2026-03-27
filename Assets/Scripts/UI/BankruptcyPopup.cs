using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Monopoly.UI
{
    /// <summary>
    /// Bankruptcy resolution screen. Shows debt owed, available assets
    /// to sell/mortgage/trade, and final surrender option.
    /// </summary>
    public class BankruptcyPopup : MonoBehaviour
    {
        [Header("Debt Info")]
        [SerializeField] private TextMeshProUGUI debtAmountText;
        [SerializeField] private TextMeshProUGUI creditorNameText;
        [SerializeField] private TextMeshProUGUI currentBalanceText;

        [Header("Asset List")]
        [SerializeField] private Transform ownedPropertiesContainer;

        [Header("Action Buttons")]
        [SerializeField] private Button sellHousesButton;
        [SerializeField] private Button mortgageButton;
        [SerializeField] private Button tradeButton;
        [SerializeField] private Button declareBankruptButton;

        public void Show(int debtAmount, string creditorName, Player.PlayerData playerData)
        {
            // TODO: Display debt info, list assets that can be liquidated
        }

        public void UpdateBalance(int currentMoney, int debtRemaining)
        {
            // TODO: Refresh balance display after selling/mortgaging
        }

        public void Hide()
        {
            // TODO: Close popup (player resolved debt or is eliminated)
        }
    }
}
