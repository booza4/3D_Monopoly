using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace Monopoly.UI
{
    /// <summary>
    /// Persistent mobile HUD showing current player info, turn indicator,
    /// action buttons (roll, trade, mortgage, build), and player balances.
    /// Sized for touch targets (minimum 48dp tap areas).
    /// </summary>
    public class HUDController : MonoBehaviour
    {
        [Header("Top Bar")]
        [SerializeField] private TextMeshProUGUI currentPlayerText;
        [SerializeField] private TextMeshProUGUI turnTimerText;
        [SerializeField] private TextMeshProUGUI moneyText;

        [Header("Action Buttons")]
        [SerializeField] private Button rollDiceButton;
        [SerializeField] private Button tradeButton;
        [SerializeField] private Button mortgageButton;
        [SerializeField] private Button buildButton;
        [SerializeField] private Button endTurnButton;

        [Header("Player Panel")]
        [SerializeField] private Transform playerInfoContainer;

        public void UpdateCurrentPlayer(string playerName, int money)
        {
            // TODO: Update top bar with active player info
        }

        public void UpdateTimer(float timeRemaining)
        {
            // TODO: Update turn timer display
        }

        public void SetActionButtonsInteractable(bool isMyTurn)
        {
            // TODO: Enable/disable buttons based on whose turn it is
        }

        public void UpdatePlayerList()
        {
            // TODO: Refresh all player info panels (name, money, properties)
        }
    }
}
