using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// Server-authoritative dice roll via ServerRpc.
    /// Results are verified on the server (no client cheating) and broadcast
    /// to all clients via ClientRpc so animations play everywhere.
    /// </summary>
    public class DiceController : NetworkBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Dice Visuals")]
        [SerializeField] private GameObject die1Object;
        [SerializeField] private GameObject die2Object;
        [SerializeField] private float rollAnimationDuration = 1.0f;

        // ── NetworkVariables (last result, readable by everyone) ─────────
        private NetworkVariable<int> lastDie1 = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int> lastDie2 = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public int LastDie1 => lastDie1.Value;
        public int LastDie2 => lastDie2.Value;
        public int LastTotal => lastDie1.Value + lastDie2.Value;
        public bool LastIsDoubles => lastDie1.Value == lastDie2.Value;

        // ── Local event (subscribed by GameManager on all clients) ────────
        /// <summary>Fired on every client after animation completes. (die1, die2, isDoubles)</summary>
        public event Action<int, int, bool> OnDiceRolled;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            Debug.Log("[DiceController] Spawned.");
        }

        // ── ServerRpc — client asks host to roll ─────────────────────────
        /// <summary>
        /// Called by the local player's MobileInputHandler when they tap Roll.
        /// The GameManager checks it is actually that player's turn before trusting the result.
        /// </summary>
        [ServerRpc(RequireOwnership = false)]
        public void RequestDiceRollServerRpc(ServerRpcParams rpcParams = default)
        {
            ulong requesterId = rpcParams.Receive.SenderClientId;
            Debug.Log($"[DiceController] Roll requested by client {requesterId}.");

            // Guard: only allow rolling during RollDice state and only the active player
            var gm = Core.GameManager.Instance;
            var fsm = FindObjectOfType<Core.GameStateMachine>();
            if (fsm != null && fsm.CurrentState != Core.GameState.RollDice)
            {
                Debug.LogWarning($"[DiceController] Roll rejected — wrong state ({fsm.CurrentState}).");
                return;
            }
            var tm = FindObjectOfType<Core.TurnManager>();
            if (tm != null && tm.ActivePlayerId != requesterId)
            {
                Debug.LogWarning($"[DiceController] Roll rejected — not {requesterId}'s turn.");
                return;
            }

            // Host-side RNG: never trust the client
            int d1 = UnityEngine.Random.Range(1, 7);
            int d2 = UnityEngine.Random.Range(1, 7);
            bool isDoubles = d1 == d2;

            lastDie1.Value = d1;
            lastDie2.Value = d2;

            Debug.Log($"[DiceController] Result: {d1} + {d2} = {d1 + d2} (doubles={isDoubles})");

            // Broadcast to all clients for animation
            BroadcastDiceResultClientRpc(d1, d2);
        }

        // ── ClientRpc — received on every client ──────────────────────────
        [ClientRpc]
        private void BroadcastDiceResultClientRpc(int die1, int die2)
        {
            Debug.Log($"[DiceController] CLIENT received roll: {die1} + {die2}");
            StartCoroutine(AnimateDiceRoll(die1, die2));
        }

        // ── Animation coroutine (runs on every client) ────────────────────
        private IEnumerator AnimateDiceRoll(int result1, int result2)
        {
            Debug.Log("[DiceController] Animating dice roll…");

            // Placeholder spin — Phase 4 will wire up 3D face rotation
            float elapsed = 0f;
            while (elapsed < rollAnimationDuration)
            {
                elapsed += Time.deltaTime;

                if (die1Object != null)
                    die1Object.transform.Rotate(Vector3.one * 360f * Time.deltaTime / rollAnimationDuration);
                if (die2Object != null)
                    die2Object.transform.Rotate(Vector3.one * 360f * Time.deltaTime / rollAnimationDuration);

                yield return null;
            }

            // Show final face values (reset rotation — face-locking wired in Phase 4)
            if (die1Object != null) die1Object.transform.rotation = Quaternion.identity;
            if (die2Object != null) die2Object.transform.rotation = Quaternion.identity;

            bool isDoubles = result1 == result2;
            Debug.Log($"[DiceController] Animation done. Firing OnDiceRolled ({result1},{result2},doubles={isDoubles})");
            OnDiceRolled?.Invoke(result1, result2, isDoubles);
        }
    }
}
