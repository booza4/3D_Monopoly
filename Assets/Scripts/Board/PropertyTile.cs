using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

namespace Monopoly.Board
{
    // ── 건축 결과 코드 ───────────────────────────────────────────────────────
    /// <summary>
    /// <see cref="PropertyTile.TryBuildHouse"/> 의 반환 코드.
    /// UI 레이어에서 실패 사유를 사용자에게 안내하는 데 사용.
    /// </summary>
    public enum BuildResult
    {
        Success,            // 건설 성공
        NotServer,          // 서버가 아닌 클라이언트에서 호출됨
        NotAStreet,         // 기차역·유틸리티·비구매 타일엔 건물 불가
        NotOwned,           // 해당 플레이어가 이 부동산을 소유하지 않음
        NoMonopoly,         // 같은 색상 그룹을 독점하지 않음
        MaxBuildings,       // 이미 호텔(5) — 더 이상 건설 불가
        Mortgaged,          // 담보 상태에서는 건설 불가
        InsufficientFunds,  // 잔고 부족
        UnevenBuild         // 같은 그룹 내 타일 간 주택 수 차이가 1 초과
    }

    // ── PropertyTile ─────────────────────────────────────────────────────────
    /// <summary>
    /// 구매 가능한 부동산 타일(거리·기차역·유틸리티)에 붙는 NetworkBehaviour.
    /// <list type="bullet">
    ///   <item><description>소유자 ClientId — <see cref="PropertyOwnerId"/> (ulong.MaxValue = 미소유)</description></item>
    ///   <item><description>건물 수 — <see cref="HouseCount"/> (0 = 없음, 1–4 = 주택, 5 = 호텔)</description></item>
    ///   <item><description>담보 여부 — <see cref="IsMortgaged"/></description></item>
    /// </list>
    /// 모든 NetworkVariable 쓰기는 서버 전용. 읽기는 모든 클라이언트에서 가능.
    /// </summary>
    public class PropertyTile : TileBase
    {
        // ── Inspector ────────────────────────────────────────────────────
        [Header("Property Configuration")]
        [SerializeField] private PropertyData propertyData;

        // ── NetworkVariables ─────────────────────────────────────────────
        // ulong.MaxValue == "no owner"
        private NetworkVariable<ulong> ownerClientId = new NetworkVariable<ulong>(ulong.MaxValue,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<int>   houseCount    = new NetworkVariable<int>(0,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private NetworkVariable<bool>  isMortgaged   = new NetworkVariable<bool>(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // ── Public reads ─────────────────────────────────────────────────
        public PropertyData Data         => propertyData;
        public ulong        PropertyOwnerId => ownerClientId.Value;
        public int          HouseCount    => houseCount.Value;
        public bool         IsMortgaged   => isMortgaged.Value;
        public bool         IsOwned       => ownerClientId.Value != ulong.MaxValue;

        // ────────────────────────────────────────────────────────────────
        // Start: 에디터 플레이 모드 & 비네트워크 환경에서도 색상 적용
        private void Start()
        {
            UpdateVisuals();
        }

        public override void OnNetworkSpawn()
        {
            ownerClientId.OnValueChanged += (_, newOwner) =>
                Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' owner changed → {newOwner}");
            houseCount.OnValueChanged += (_, n) =>
                Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' houses → {n}");

            // 네트워크 스폰 시점에도 동기화 (클라이언트가 늦게 접속해도 올바른 색상 표시)
            UpdateVisuals();
        }

        // ── 시각화 ──────────────────────────────────────────────────────
        /// <summary>
        /// 연결된 PropertyData의 ColorGroup에 맞는 색상을 MeshRenderer에 적용.
        /// propertyData 가 없거나 ColorGroup.None 이면 기본 회색을 유지.
        /// </summary>
        public void UpdateVisuals()
        {
            var renderer = GetComponent<MeshRenderer>();
            if (renderer == null) return;

            Color target = GetColorForGroup(propertyData?.colorGroup ?? ColorGroup.None);

            // 공유 머티리얼을 바꾸면 다른 타일도 영향받으므로 인스턴스 머티리얼 사용
            renderer.material.color = target;
        }

        /// <summary>ColorGroup 열거형 값을 오리지널 모노폴리 보드 색상에 매핑.</summary>
        private static Color GetColorForGroup(ColorGroup group)
        {
            return group switch
            {
                ColorGroup.Brown     => new Color(0.588f, 0.294f, 0.000f),  // 갈색
                ColorGroup.LightBlue => new Color(0.678f, 0.847f, 0.902f),  // 하늘색
                ColorGroup.Pink      => new Color(0.847f, 0.357f, 0.624f),  // 분홍
                ColorGroup.Orange    => new Color(1.000f, 0.647f, 0.000f),  // 주황
                ColorGroup.Red       => new Color(0.862f, 0.082f, 0.082f),  // 빨강
                ColorGroup.Yellow    => new Color(0.988f, 0.945f, 0.196f),  // 노랑
                ColorGroup.Green     => new Color(0.000f, 0.565f, 0.255f),  // 초록
                ColorGroup.DarkBlue  => new Color(0.000f, 0.118f, 0.502f),  // 진청
                ColorGroup.Station   => new Color(0.180f, 0.180f, 0.180f),  // 어두운 회색(철도)
                ColorGroup.Utility   => new Color(0.780f, 0.780f, 0.780f),  // 밝은 회색(유틸)
                _                    => new Color(0.750f, 0.750f, 0.750f),  // None — 기본 회색
            };
        }

        // ── Landing Logic (server-only, called by BoardManager) ───────────
        public override void OnPlayerLanded(Player.PlayerData playerData)
        {
            if (!IsServer) return;
            if (propertyData == null) return;

            ulong landerId = playerData.GetOwnerClientId();

            if (!IsOwned)
            {
                // Unowned — notify all clients to show the buy/pass prompt
                Debug.Log($"[PropertyTile] '{propertyData.propertyName}' is unowned. " +
                          $"Client {landerId} may buy for ${propertyData.purchasePrice}.");
                NotifyUnownedClientRpc(landerId, propertyData.purchasePrice);
            }
            else if (ownerClientId.Value == landerId)
            {
                Debug.Log($"[PropertyTile] Client {landerId} landed on their own property.");
            }
            else if (isMortgaged.Value)
            {
                Debug.Log($"[PropertyTile] '{propertyData.propertyName}' is mortgaged — no rent.");
            }
            else
            {
                // Owned by someone else — charge rent
                int rent = CalculateRent();
                Debug.Log($"[PropertyTile] Charging ${rent} rent to client {landerId} " +
                          $"(owner: {ownerClientId.Value}).");

                bool paid = playerData.TryDeductMoney(rent);
                if (paid)
                {
                    var ownerData = Core.GameManager.GetInstance()?.GetPlayerData(ownerClientId.Value);
                    ownerData?.AddMoney(rent);
                    Debug.Log($"[PropertyTile] Rent transferred: ${rent} to client {ownerClientId.Value}.");
                    NotifyRentChargedClientRpc(landerId, ownerClientId.Value, rent);
                }
                else
                {
                    Debug.Log($"[PropertyTile] Client {landerId} cannot afford rent — declaring bankrupt.");
                    playerData.DeclareBankrupt();
                }
            }
        }

        public override void OnPlayerPassed(Player.PlayerData playerData)
        {
            // Properties have no effect on passing; GO tile handles salary.
        }

        // ── Rent Calculation ─────────────────────────────────────────────
        /// <summary>Returns the current rent owed when landing here (unmortgaged).</summary>
        public int CalculateRent()
        {
            if (propertyData == null || isMortgaged.Value) return 0;

            // Station(기차역): 같은 소유자의 기차역 수에 따라 임대료 체증
            if (propertyData.colorGroup == ColorGroup.Station)
            {
                int stationCount = CountOwnedInGroup(ColorGroup.Station);
                int[] stationRents = { 0, 25, 50, 100, 200 };
                return stationCount <= 4 ? stationRents[stationCount] : stationRents[4];
            }

            // Utility(유틸리티): 주사위 합 × 4(1개 소유) 또는 × 10(2개 독점)
            // 실제 주사위 값은 Phase 4(TileAction)에서 GameManager가 주입 예정
            if (propertyData.colorGroup == ColorGroup.Utility)
            {
                return propertyData.baseRent; // placeholder — dice-multiplied in full pass
            }

            // Standard property — base rent doubled if owner has full color group
            if (houseCount.Value == 0)
            {
                bool monopoly = OwnsFullColorGroup();
                return monopoly ? propertyData.baseRent * 2 : propertyData.baseRent;
            }

            return houseCount.Value switch
            {
                1 => propertyData.rent1House,
                2 => propertyData.rent2Houses,
                3 => propertyData.rent3Houses,
                4 => propertyData.rent4Houses,
                5 => propertyData.rentHotel,
                _ => propertyData.baseRent
            };
        }

        // ── Server-only Mutators ─────────────────────────────────────────

        /// <summary>Assign this property to a new owner (server-only).</summary>
        public void SetOwner(ulong clientId)
        {
            if (!IsServer) return;
            ownerClientId.Value = clientId;
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' ownership set to client {clientId}.");
        }

        /// <summary>
        /// 서버 전용 원시(raw) 건물 추가. 검증 없이 houseCount 를 1 증가시킵니다.
        /// 외부에서는 검증 로직이 포함된 <see cref="TryBuildHouse"/> 를 사용하세요.
        /// </summary>
        public void AddHouse()
        {
            if (!IsServer) return;
            if (houseCount.Value >= 5)
            {
                Debug.LogWarning($"[PropertyTile] '{propertyData?.propertyName}' already has a hotel.");
                return;
            }
            houseCount.Value++;
            string label = houseCount.Value == 5 ? "호텔" : $"주택 {houseCount.Value}채";
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' → {label}.");
        }

        /// <summary>
        /// 모노폴리 규칙을 검증한 뒤 주택(또는 호텔)을 건설합니다 — 서버 전용.
        /// <para>
        /// 건설 조건 (모두 충족해야 함):
        /// <list type="number">
        ///   <item>호출자가 서버일 것</item>
        ///   <item>일반 거리 타일일 것 (기차역·유틸리티 제외)</item>
        ///   <item><paramref name="clientId"/> 가 이 타일의 소유자일 것</item>
        ///   <item>같은 색상 그룹의 모든 타일을 독점하고 있을 것</item>
        ///   <item>호텔(5)이 아닐 것</item>
        ///   <item>담보 상태가 아닐 것</item>
        ///   <item>잔고가 건설 비용 이상일 것</item>
        ///   <item>같은 그룹 내 모든 타일과 주택 수 차이가 1 이내일 것 (균등 건설 원칙)</item>
        /// </list>
        /// </para>
        /// </summary>
        /// <param name="clientId">건설을 요청한 플레이어의 ClientId.</param>
        /// <returns><see cref="BuildResult"/> 로 성공·실패 사유 반환.</returns>
        public BuildResult TryBuildHouse(ulong clientId)
        {
            if (!IsServer)                          return BuildResult.NotServer;
            if (propertyData == null)               return BuildResult.NotAStreet;
            if (!propertyData.IsStreet)              return BuildResult.NotAStreet;
            if (ownerClientId.Value != clientId)     return BuildResult.NotOwned;
            if (!OwnsFullColorGroup())               return BuildResult.NoMonopoly;
            if (houseCount.Value >= 5)              return BuildResult.MaxBuildings;
            if (isMortgaged.Value)                  return BuildResult.Mortgaged;

            // 균등 건설 규칙: 이 타일의 주택 수가 같은 그룹 최솟값보다 이미 높으면 다른 타일부터
            int myCount  = houseCount.Value;
            int groupMin = GetGroupMinHouseCount();
            if (myCount > groupMin)                  return BuildResult.UnevenBuild;

            // 잔고 확인
            var playerData = Core.GameManager.GetInstance()?.GetPlayerData(clientId);
            if (playerData == null)                  return BuildResult.InsufficientFunds;
            if (!playerData.TryDeductMoney(propertyData.houseCost))
                                                     return BuildResult.InsufficientFunds;

            // 건설 실행
            houseCount.Value++;
            string label = houseCount.Value == 5 ? "호텔" : $"주택 {houseCount.Value}채";
            Debug.Log($"[PropertyTile] '{propertyData.propertyName}' 건설 완료 → {label} (비용 ${propertyData.houseCost})");
            NotifyBuildingBuiltClientRpc(clientId, houseCount.Value);
            return BuildResult.Success;
        }

        /// <summary>
        /// 주택 1채를 팔고 건설 비용의 절반을 환불합니다 — 서버 전용.
        /// 균등 매각 원칙(같은 그룹 최댓값보다 낮으면 불가)도 적용됩니다.
        /// </summary>
        /// <param name="clientId">매각을 요청한 플레이어의 ClientId.</param>
        /// <returns>성공 여부.</returns>
        public bool TrySellHouse(ulong clientId)
        {
            if (!IsServer)                        return false;
            if (ownerClientId.Value != clientId)  return false;
            if (houseCount.Value <= 0)            return false;

            // 균등 매각: 이 타일이 그룹 최댓값보다 낮으면 다른 타일부터 팔아야 함
            int myCount  = houseCount.Value;
            int groupMax = GetGroupMaxHouseCount();
            if (myCount < groupMax)               return false;

            int refund = propertyData.houseCost / 2;
            houseCount.Value--;
            var playerData = Core.GameManager.GetInstance()?.GetPlayerData(clientId);
            playerData?.AddMoney(refund);
            Debug.Log($"[PropertyTile] '{propertyData.propertyName}' 주택 매각 완료 → {houseCount.Value}채 남음 (환불 ${refund})");
            return true;
        }

        /// <summary>Mortgage or un-mortgage this property (server-only).</summary>
        public void SetMortgaged(bool mortgaged)
        {
            if (!IsServer) return;
            isMortgaged.Value = mortgaged;
            Debug.Log($"[PropertyTile] '{propertyData?.propertyName}' mortgage → {mortgaged}.");
        }

        /// <summary>Server-only: the landing player buys this property.</summary>
        public void BuyProperty(ulong buyerClientId)
        {
            if (!IsServer || IsOwned) return;
            var data = Core.GameManager.GetInstance()?.GetPlayerData(buyerClientId);
            if (data == null) return;

            bool paid = data.TryDeductMoney(propertyData.purchasePrice);
            if (!paid)
            {
                Debug.LogWarning($"[PropertyTile] Client {buyerClientId} cannot afford ${propertyData.purchasePrice}.");
                return;
            }

            SetOwner(buyerClientId);
            data.AddProperty(BoardIndex);
            Debug.Log($"[PropertyTile] Client {buyerClientId} bought '{propertyData.propertyName}' for ${propertyData.purchasePrice}.");
            NotifyPurchasedClientRpc(buyerClientId, propertyData.propertyName, propertyData.purchasePrice);
        }

        // ── 내부 헬퍼 ────────────────────────────────────────────────────

        /// <summary>
        /// 현재 소유자가 이 타일의 색상 그룹 전체를 독점하고 있는지 확인.
        /// BoardManager 캐시를 우선 사용하고, 없으면 씬 검색으로 폴백.
        /// </summary>
        private bool OwnsFullColorGroup()
        {
            var owner = ownerClientId.Value;
            var group = propertyData.colorGroup;
            return GetGroupTiles(group).All(t => t.ownerClientId.Value == owner);
        }

        /// <summary>해당 그룹에서 소유자가 보유한 타일 수를 반환.</summary>
        private int CountOwnedInGroup(ColorGroup group)
        {
            var owner = ownerClientId.Value;
            return GetGroupTiles(group).Count(t => t.ownerClientId.Value == owner);
        }

        /// <summary>같은 색상 그룹의 현재 최소 주택 수.</summary>
        private int GetGroupMinHouseCount()
            => GetGroupTiles(propertyData.colorGroup).Min(t => t.houseCount.Value);

        /// <summary>같은 색상 그룹의 현재 최대 주택 수.</summary>
        private int GetGroupMaxHouseCount()
            => GetGroupTiles(propertyData.colorGroup).Max(t => t.houseCount.Value);

        /// <summary>
        /// 등록된 색상 그룹의 모든 PropertyTile 을 반환.
        /// BoardManager 에 캐시된 타일 배열이 있으면 우선 활용 (성능 최적화).
        /// </summary>
        private IEnumerable<PropertyTile> GetGroupTiles(ColorGroup group)
        {
            // BoardManager 캐시 우선 — 씬 전체 검색보다 훨씬 빠름
            if (BoardManager.Instance != null)
            {
                var cached = BoardManager.Instance.GetTilesInGroup(group);
                if (cached != null) return cached;
            }
            // 폴백: 씬 전체 검색
            return FindObjectsByType<PropertyTile>(FindObjectsSortMode.None)
                .Where(t => t.propertyData != null && t.propertyData.colorGroup == group);
        }

        // ── ClientRpcs (UI notifications — wired to popups in Phase 4) ───
        [ClientRpc]
        private void NotifyUnownedClientRpc(ulong landerId, int price)
        {
            Debug.Log($"[PropertyTile] CLIENT: Tile unowned — lander {landerId} can buy for ${price}.");
        }

        [ClientRpc]
        private void NotifyRentChargedClientRpc(ulong payerId, ulong receiverId, int amount)
        {
            Debug.Log($"[PropertyTile] CLIENT: Client {payerId} paid ${amount} rent to {receiverId}.");
        }

        [ClientRpc]
        private void NotifyPurchasedClientRpc(ulong buyerId, string propName, int price)
        {
            Debug.Log($"[PropertyTile] CLIENT: Client {buyerId} purchased '{propName}' for ${price}.");
        }

        [ClientRpc]
        private void NotifyBuildingBuiltClientRpc(ulong builderId, int newCount)
        {
            string label = newCount == 5 ? "호텔" : $"주택 {newCount}채";
            Debug.Log($"[PropertyTile] CLIENT: Client {builderId} built {label} on '{propertyData?.propertyName}'.");
        }
    }
}
