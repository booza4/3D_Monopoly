using System;
using System.Threading;
using Monopoly.Core;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    public class DiceController : NetworkBehaviour
    {
        [Header("Dice Visuals")]
        [SerializeField] private GameObject die1Object;
        [SerializeField] private GameObject die2Object;
        [SerializeField] private float rollAnimationDuration = 1.0f;

        private NetworkVariable<int> lastDie1 = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int> lastDie2 = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public int LastDie1 => lastDie1.Value;
        public int LastDie2 => lastDie2.Value;
        public int LastTotal => lastDie1.Value + lastDie2.Value;
        public bool LastIsDoubles => lastDie1.Value == lastDie2.Value;

        public event Action<int, int, bool, ulong> OnDiceRolled;

        public override void OnNetworkSpawn()
        {
            Debug.Log($"[DiceController] 스폰 완료. IsServer={IsServer}, IsClient={IsClient}");
        }

        [ServerRpc(RequireOwnership = false)]
        public void RequestDiceRollServerRpc(ServerRpcParams rpcParams = default)
        {
            ulong requesterId = rpcParams.Receive.SenderClientId;
            Debug.Log($"[DiceController] ★ 롤 요청 수신. ClientId={requesterId}");
            
            var tm = TurnManager.Instance;
            if (tm != null && tm.GameInProgress && tm.ActivePlayerId != requesterId)
            {
                Debug.LogWarning($"[DiceController] 롤 거부 — ClientId={requesterId}의 차례 아님");
                return;
            }

            int d1 = UnityEngine.Random.Range(1, 7);
            int d2 = UnityEngine.Random.Range(1, 7);
            bool isDoubles = d1 == d2;

            lastDie1.Value = d1;
            lastDie2.Value = d2;

            Debug.Log($"[DiceController] ★ 주사위 결과 생성: {d1}+{d2}={d1 + d2} (doubles={isDoubles}) | roller={requesterId}");

            BroadcastDiceResultClientRpc(d1, d2, requesterId);
            
            _ = ServerProcessDiceResultAsync(d1, d2, isDoubles, requesterId, destroyCancellationToken);
        }

        private async Awaitable ServerProcessDiceResultAsync(int die1, int die2, bool isDoubles, ulong rollerClientId, CancellationToken token)
        {
            try
            {
                await Awaitable.WaitForSecondsAsync(rollAnimationDuration, token);

                GameManager gm = GameManager.GetInstance();

                if (gm == null)
                {
                    Debug.LogWarning("[DiceController] GameManager.GetInstance() null — 1초 대기 후 재시도…");
                    await Awaitable.WaitForSecondsAsync(1f, token);
                    gm = GameManager.GetInstance();
                }

                if (gm != null)
                {
                    Debug.Log($"[DiceController] ★★★ GameManager.ProcessDiceResult 호출! " +
                              $"({die1}+{die2}={die1 + die2}, doubles={isDoubles}, roller={rollerClientId})");
                    gm.ProcessDiceResult(die1, die2, isDoubles, rollerClientId);
                }
                else
                {
                    Debug.LogError("[DiceController] ✖✖✖ GameManager를 어디서도 찾을 수 없음!");
                }
            }
            catch (OperationCanceledException)
            {
                Debug.Log("[DiceController] 서버 주사위 처리가 취소되었습니다.");
            }
        }

        [ClientRpc]
        private void BroadcastDiceResultClientRpc(int die1, int die2, ulong rollerClientId)
        {
            Debug.Log($"[DiceController] 클라이언트 수신: {die1}+{die2} (roller={rollerClientId})");
            _ = AnimateDiceRollAsync(die1, die2, rollerClientId, destroyCancellationToken);
        }

        private async Awaitable AnimateDiceRollAsync(int result1, int result2, ulong rollerClientId, CancellationToken token)
        {
            try
            {
                float elapsed = 0f;
                while (elapsed < rollAnimationDuration)
                {
                    await Awaitable.NextFrameAsync(token);
                    elapsed += Time.deltaTime;
                    
                    float rotateSpeed = 360f * Time.deltaTime / rollAnimationDuration;
                    if (die1Object != null) die1Object.transform.Rotate(Vector3.one * rotateSpeed);
                    if (die2Object != null) die2Object.transform.Rotate(Vector3.one * rotateSpeed);
                }

                if (die1Object != null) die1Object.transform.rotation = Quaternion.identity;
                if (die2Object != null) die2Object.transform.rotation = Quaternion.identity;

                Debug.Log($"[DiceController] 클라이언트 애니메이션 완료. OnDiceRolled 이벤트 발화");
                OnDiceRolled?.Invoke(result1, result2, result1 == result2, rollerClientId);
            }
            catch (OperationCanceledException)
            {
                Debug.LogWarning("[DiceController] 주사위 애니메이션 중 취소/파괴됨.");
            }
        }
    }
}