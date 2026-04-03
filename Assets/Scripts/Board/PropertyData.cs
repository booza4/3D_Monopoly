using UnityEngine;

namespace Monopoly.Board
{
    /// <summary>
    /// 오리지널 모노폴리 기준 컬러 그룹.
    /// None  — 비구매 타일(Go, Jail, Tax, Community Chest, Chance, Free Parking, Go To Jail).
    /// Station — 기차역 4개 (원본: Railroad).
    /// Utility — 전기/수도 회사 2개.
    /// </summary>
    public enum ColorGroup
    {
        None,        // 비구매 타일용 기본값
        Brown,       // 갈색  (지중해·발틱)           — 2칸
        LightBlue,   // 하늘색 (오리엔탈·버몬트·커네티컷) — 3칸
        Pink,        // 분홍색 (세인트찰스·스테이츠·버지니아) — 3칸
        Orange,      // 주황색 (세인트제임스·테네시·뉴욕)   — 3칸
        Red,         // 빨강  (켄터키·인디애나·일리노이)    — 3칸
        Yellow,      // 노랑  (애틀랜틱·벤트너·마빈가든)    — 3칸
        Green,       // 초록  (퍼시픽·노스캐롤라이나·펜실베이니아) — 3칸
        DarkBlue,    // 진청색 (파크플레이스·보드워크)       — 2칸
        Station,     // 기차역 4개 (원본 Railroad)
        Utility      // 유틸리티 2개
    }

    /// <summary>
    /// ScriptableObject — 부동산 카드의 정적(불변) 데이터를 보관.
    /// 보드 타일 40개 중 구매 가능한 칸마다 하나씩 에셋으로 생성.
    /// 런타임 상태(소유자·주택 수·담보 여부)는 <see cref="PropertyTile"/> 의
    /// NetworkVariable 이 관리하므로 이 ScriptableObject 는 읽기 전용으로 취급.
    /// </summary>
    [CreateAssetMenu(fileName = "NewProperty", menuName = "Monopoly/Property Data")]
    public class PropertyData : ScriptableObject
    {
        // ── 식별 정보 ────────────────────────────────────────────────────
        [Header("Identity")]
        public string     propertyName;   // 표시용 이름 (예: "지중해 거리")
        public ColorGroup colorGroup;     // 속한 색상 그룹
        public int        boardIndex;     // 보드 인덱스 (0–39)

        // ── 비용 정보 ────────────────────────────────────────────────────
        [Header("Costs")]
        public int purchasePrice;  // 구매 금액
        public int mortgageValue;  // 담보 가치 (구매가의 절반)
        public int houseCost;      // 주택 1채 건설 비용 (호텔도 동일)

        // ── 임대료 테이블 ─────────────────────────────────────────────────
        // houseCount == 0 : baseRent (독점 시 ×2)
        // houseCount == 1–4 : rent1House ~ rent4Houses
        // houseCount == 5 (호텔) : rentHotel
        [Header("Rent Table")]
        public int baseRent;      // 기본 임대료 (주택 없음)
        public int rent1House;    // 주택 1채
        public int rent2Houses;   // 주택 2채
        public int rent3Houses;   // 주택 3채
        public int rent4Houses;   // 주택 4채
        public int rentHotel;     // 호텔 (5 로 취급)

        // ── 시각 정보 ────────────────────────────────────────────────────
        [Header("Visual")]
        public Color  bannerColor;  // Inspector에서 색상 배너 미리보기용
        public Sprite cardImage;    // 부동산 카드 스프라이트

        // ── 편의 속성 ────────────────────────────────────────────────────
        /// <summary>이 타일이 건물을 지을 수 있는 일반 컬러 그룹인지 여부.</summary>
        public bool IsStreet =>
            colorGroup != ColorGroup.None &&
            colorGroup != ColorGroup.Station &&
            colorGroup != ColorGroup.Utility;
    }
}
