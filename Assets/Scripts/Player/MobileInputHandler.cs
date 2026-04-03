using System.Threading;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem.EnhancedTouch;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;

namespace Monopoly.Player
{
    /// <summary>
    /// Processes mobile touch input for the LOCAL player only.
    /// Touch → game action mapping:
    ///   Tap        → roll dice (when in RollDice state)
    ///   Double-Tap → inspect tile under finger
    ///   Swipe      → camera pan (forwarded as OnSwipe event)
    ///   Pinch      → camera zoom (forwarded as OnPinch event)
    ///   Long Press → property context menu
    /// </summary>
    public class MobileInputHandler : MonoBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Settings")]
        [SerializeField] private float     longPressThreshold = 0.5f;
        [SerializeField] private float     swipeThreshold     = 50f;
        [SerializeField] private float     doubleTapWindow    = 0.3f;
        [SerializeField] private LayerMask boardLayerMask;
        [SerializeField] private Camera    mainCamera;

        [Header("References")]
        [SerializeField] private Board.DiceController diceController;
        [SerializeField] private PlayerToken          playerToken;

        // ── Events for other systems ──────────────────────────────────────
        public System.Action<Vector3> OnTileTapped;
        public System.Action<Vector3> OnTileDoubleTapped;
        public System.Action<Vector2> OnSwipe;
        public System.Action<float>   OnPinch;
        public System.Action<Vector3> OnLongPress;

        // ── Internal state ────────────────────────────────────────────────
        private float  lastTapTime;
        private bool   longPressActive;
        private float  touchStartTime;
        private Vector2 touchStartPos;
        private CancellationTokenSource longPressCts;

        // ────────────────────────────────────────────────────────────────
        private void Awake()
        {
            if (mainCamera == null)
                mainCamera = Camera.main;
        }

        private void OnEnable()
        {
            EnhancedTouchSupport.Enable();
            Touch.onFingerDown += HandleFingerDown;
            Touch.onFingerUp   += HandleFingerUp;
            Touch.onFingerMove += HandleFingerMove;
            Debug.Log("[MobileInputHandler] Touch input enabled.");
        }

        private void OnDisable()
        {
            Touch.onFingerDown -= HandleFingerDown;
            Touch.onFingerUp   -= HandleFingerUp;
            Touch.onFingerMove -= HandleFingerMove;
            EnhancedTouchSupport.Disable();
            Debug.Log("[MobileInputHandler] Touch input disabled.");
        }

        // ── EnhancedTouch Callbacks ───────────────────────────────────────
        private void HandleFingerDown(Finger finger)
        {
            if (finger.index != 0) return;     // primary finger only for tap/press

            touchStartTime = Time.unscaledTime;
            touchStartPos  = finger.screenPosition;
            longPressActive = false;

            longPressCts?.Cancel();
            longPressCts?.Dispose();
            longPressCts = new CancellationTokenSource();
            var linked = CancellationTokenSource.CreateLinkedTokenSource(longPressCts.Token, destroyCancellationToken);
            _ = LongPressDetectorAsync(finger.screenPosition, linked.Token);
        }

        private void HandleFingerUp(Finger finger)
        {
            if (finger.index != 0) return;

            longPressCts?.Cancel();
            longPressCts?.Dispose();
            longPressCts = null;

            if (longPressActive) return;  // was a long-press, not a tap

            float holdDuration = Time.unscaledTime - touchStartTime;
            float displacement = Vector2.Distance(finger.screenPosition, touchStartPos);

            if (displacement > swipeThreshold)
            {
                // Swipe — delta already forwarded in HandleFingerMove
                return;
            }

            if (holdDuration < longPressThreshold)
            {
                // Tap (check double-tap)
                float timeSinceLastTap = Time.unscaledTime - lastTapTime;
                if (timeSinceLastTap < doubleTapWindow)
                {
                    ProcessDoubleTap(finger.screenPosition);
                    lastTapTime = 0f;
                }
                else
                {
                    lastTapTime = Time.unscaledTime;
                    ProcessTap(finger.screenPosition);
                }
            }
        }

        private void HandleFingerMove(Finger finger)
        {
            // Two-finger pinch
            if (Touch.activeFingers.Count == 2)
            {
                Finger f0 = Touch.activeFingers[0];
                Finger f1 = Touch.activeFingers[1];

                float currentDist  = Vector2.Distance(f0.screenPosition, f1.screenPosition);
                float prevDist     = Vector2.Distance(
                    f0.screenPosition - f0.currentTouch.delta,
                    f1.screenPosition - f1.currentTouch.delta);

                float pinchDelta = currentDist - prevDist;
                if (Mathf.Abs(pinchDelta) > 0.1f)
                    ProcessPinch(pinchDelta);

                return;
            }

            // Single-finger swipe
            if (finger.index == 0 && finger.currentTouch.delta.magnitude > 1f)
                ProcessSwipe(finger.currentTouch.delta);
        }

        // ── Gesture Processors ────────────────────────────────────────────
        private void ProcessTap(Vector2 screenPosition)
        {
            Debug.Log($"[MobileInputHandler] Tap at {screenPosition}");

            // If it's the local player's turn and we're in RollDice state → roll dice
            var fsm = FindFirstObjectByType<Core.GameStateMachine>();
            var tm  = FindFirstObjectByType<Core.TurnManager>();

            bool isMyTurn = playerToken != null &&
                            tm != null &&
                            tm.ActivePlayerId == playerToken.OwnerClientId;
            bool inRollState = fsm != null && fsm.CurrentState == Core.GameState.RollDice;

            if (isMyTurn && inRollState)
            {
                Debug.Log("[MobileInputHandler] Tap → requesting dice roll.");
                diceController?.RequestDiceRollServerRpc();
                return;
            }

            // Otherwise raycast for tile info
            var hit = RaycastBoard(screenPosition);
            if (hit.HasValue)
                OnTileTapped?.Invoke(hit.Value.point);
        }

        private void ProcessDoubleTap(Vector2 screenPosition)
        {
            Debug.Log($"[MobileInputHandler] Double-tap at {screenPosition}");
            var hit = RaycastBoard(screenPosition);
            if (hit.HasValue)
                OnTileDoubleTapped?.Invoke(hit.Value.point);
        }

        private void ProcessSwipe(Vector2 delta)
        {
            OnSwipe?.Invoke(delta);
        }

        private void ProcessPinch(float pinchDelta)
        {
            OnPinch?.Invoke(pinchDelta);
        }

        private void ProcessLongPress(Vector2 screenPosition)
        {
            Debug.Log($"[MobileInputHandler] Long press at {screenPosition}");
            var hit = RaycastBoard(screenPosition);
            if (hit.HasValue)
                OnLongPress?.Invoke(hit.Value.point);
        }

        // ── Long-Press Awaitable ─────────────────────────────────────────
        private async Awaitable LongPressDetectorAsync(Vector2 startPos, CancellationToken token)
        {
            try
            {
                await Awaitable.WaitForSecondsAsync(longPressThreshold, token);
                if (Touch.activeFingers.Count > 0)
                {
                    float drift = Vector2.Distance(Touch.activeFingers[0].screenPosition, startPos);
                    if (drift < swipeThreshold)
                    {
                        longPressActive = true;
                        ProcessLongPress(startPos);
                    }
                }
            }
            catch (System.OperationCanceledException) {}
        }

        // ── Raycast Helper ────────────────────────────────────────────────
        private RaycastHit? RaycastBoard(Vector2 screenPos)
        {
            if (mainCamera == null) return null;
            Ray ray = mainCamera.ScreenPointToRay(screenPos);
            if (Physics.Raycast(ray, out RaycastHit hit, 200f, boardLayerMask))
                return hit;
            return null;
        }
    }
}
