using System;
using System.Collections;
using Monopoly.Core;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// 서버 권위 주사위 컨트롤러.
    ///
    /// 변경 사항:
    ///  - RequestDiceRollServerRpc: TurnManager 없을 때 무조건 허용 → TurnManager 있으면 턴 검증
    ///  - BroadcastDiceResultClientRpc: 주사위를 굴린 클라이언트 ID(rollerClientId) 포함 전파
    ///  - OnDiceRolled 시그니처: (die1, die2, isDoubles, rollerClientId)
    ///    ※ rollerClientId = 실제로 주사위를 굴린 플레이어 — 모든 클라이언트에서 '누구 차례인지' 파악 가능
    /// </summary>
    public class DiceController : NetworkBehaviour
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Dice Visuals")]
        [SerializeField] private GameObject die1Object;
        [SerializeField] private GameObject die2Object;
        [SerializeField] private float rollAnimationDuration = 1.0f;

        // ── NetworkVariables ─────────────────────────────────────────────
        private NetworkVariable<int> lastDie1 = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int> lastDie2 = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public int  LastDie1      => lastDie1.Value;
        public int  LastDie2      => lastDie2.Value;
        public int  LastTotal     => lastDie1.Value + lastDie2.Value;
        public bool LastIsDoubles => lastDie1.Value == lastDie2.Value;

        // ── 이벤트 ─────────────────────────────────────────────────────
        /// <summary>
        /// 주사위 애니메이션 완료 후 모든 클라이언트에서 발화.
        /// 파라미터: (die1, die2, isDoubles, rollerClientId)
        /// rollerClientId = 주사위를 굴린 플레이어의 ClientId
        /// </summary>
        public event Action<int, int, bool, ulong> OnDiceRolled;

        // ────────────────────────────────────────────────────────────────
        public override void OnNetworkSpawn()
        {
            Debug.Log("[DiceController] 스폰 완료.");
        }

        // ── ServerRpc ────────────────────────────────────────────────────
        /// <summary>
        /// 클라이언트가 Roll 버튼을 눌렀을 때 호출.
        /// 서버에서 TurnManager가 있으면 턴 검증, 없으면 무조건 허용(개인 테스트 모드).
        /// </summary>
        [ServerRpc(RequireOwnership = false)]
        public void RequestDiceRollServerRpc(ServerRpcParams rpcParams = default)
        {
            ulong requesterId = rpcParams.Receive.SenderClientId;
            Debug.Log($"[DiceController] 롤 요청 from ClientId={requesterId}");

            // ── 턴 검증 (TurnManager가 씬에 있고 게임이 진행 중일 때만) ──
            var tm = TurnManager.Instance;
            if (tm != null && tm.GameInProgress)
            {
                if (tm.ActivePlayerId != requesterId)
                {
                    Debug.LogWarning($"[DiceController] 롤 거부 — ClientId={requesterId}의 차례 아님 " +
                                     $"(현재 턴: {tm.ActivePlayerId}).");
                    return;
                }
            }
            else
            {
                Debug.Log("[DiceController] TurnManager 없음 또는 게임 미시작 — 제약 없이 롤 허용.");
            }

            // 서버에서 주사위 값 생성 (클라이언트를 절대 신뢰하지 않음)
            int  d1        = UnityEngine.Random.Range(1, 7);
            int  d2        = UnityEngine.Random.Range(1, 7);
            bool isDoubles = d1 == d2;

            lastDie1.Value = d1;
            lastDie2.Value = d2;

            Debug.Log($"[DiceController] 결과: {d1}+{d2}={d1+d2} (doubles={isDoubles}) | roller={requesterId}");

            // 롤한 클라이언트 ID도 함께 브로드캐스트
            BroadcastDiceResultClientRpc(d1, d2, requesterId);
        }

        // ── ClientRpc ────────────────────────────────────────────────────
        /// <summary>
        /// 모든 클라이언트에서 실행. rollerClientId = 주사위를 굴린 플레이어.
        /// </summary>
        [ClientRpc]
        private void BroadcastDiceResultClientRpc(int die1, int die2, ulong rollerClientId)
        {
            Debug.Log($"[DiceController] 클라이언트 수신: {die1}+{die2} (roller={rollerClientId})");
            StartCoroutine(AnimateDiceRoll(die1, die2, rollerClientId));
        }

        // ── 애니메이션 코루틴 ────────────────────────────────────────────
        private IEnumerator AnimateDiceRoll(int result1, int result2, ulong rollerClientId)
        {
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

            if (die1Object != null) die1Object.transform.rotation = Quaternion.identity;
            if (die2Object != null) die2Object.transform.rotation = Quaternion.identity;

            bool isDoubles = result1 == result2;
            Debug.Log($"[DiceController] 애니메이션 완료. OnDiceRolled 발화 " +
                      $"({result1},{result2},doubles={isDoubles},roller={rollerClientId})");

            // rollerClientId 포함 이벤트 발화
            OnDiceRolled?.Invoke(result1, result2, isDoubles, rollerClientId);
        }
    }
}
