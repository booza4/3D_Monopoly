# CLAUDE.md

> **최종 수정일**: 2026-04-03
> **프로젝트명**: 3D Monopoly
> **엔진**: Unity 6 (URP)
> **플랫폼**: 모바일 전용 (Android / iOS)

---

## 1. 기본 원칙

### 1.1 최신 기술 우선 원칙
- 새로운 기능 구현 또는 기존 기능 수정 시, **사용 가능한 가장 최신 버전의 API/기술/패턴을 적용**한다
- deprecated 또는 레거시로 분류된 API는 사용하지 않는다. 기존 코드에서 발견 시 최신 버전으로 마이그레이션한다
- Unity 패키지(NGO, Relay, Lobby 등)는 안정 릴리스 기준 최신 버전을 유지한다
- CLAUDE.md에 명시되지 않은 새로운 기술/패턴 적용 시에도 **가장 최신 업계 표준**을 따른다

| 레거시 (사용 금지) | 최신 (사용) |
|-------------------|-----------|
| `StartCoroutine` / `IEnumerator` | `Awaitable` / `async-await` |
| `UnityWebRequest` 콜백 패턴 | `UnityWebRequest` + `Awaitable` |
| `OnGUI()` / IMGUI | UI Toolkit 또는 uGUI (Canvas) |
| `Resources.Load()` 남용 | Addressables 또는 ScriptableObject |
| `FindObjectOfType()` | Singleton 패턴 또는 DI |
| Input Manager (구버전) | Input System (신버전) |
| Built-in Render Pipeline | URP |

### 1.2 작업 스타일
- **확실한 것은 바로 진행**, 애매한 것만 질문한다
- 기획서(이 문서)에 명시된 내용 → 물어보지 않고 바로 구현
- 코딩 컨벤션에 명시된 내용 → 물어보지 않고 바로 적용
- 기획서에도 컨벤션에도 없는 설계 결정 → 질문 후 진행
- 기존 코드 구조를 크게 바꿔야 할 때 → 질문 후 진행

---

## 2. 코딩 컨벤션

### 2.1 네이밍 컨벤션

| 대상 | 규칙 | 예시 |
|------|------|------|
| private 필드 | `_camelCase` | `_money`, `_isBankrupt` |
| [SerializeField] private | `_camelCase` | `[SerializeField] private int _houseCount` |
| public 프로퍼티 | `PascalCase` | `public int Money { get; }` |
| 메서드 | `PascalCase` | `RollDice()`, `MoveToTile()` |
| 로컬 변수/파라미터 | `camelCase` | `int diceSum = 0` |
| 상수 | `PascalCase` | `const int MaxPlayers = 6` |
| static readonly | `PascalCase` | `static readonly Color DefaultColor` |
| bool | `is/has/can` 접두사 | `_isMoving`, `_hasJailCard` |
| 인터페이스 | `I` 접두사 | `IMovable`, `ITradeable` |
| enum | `PascalCase` | `TileType.Property` |

### 2.2 코드 언어
- **주석**: 한국어
- **Debug.Log 메시지**: 영어
- **변수/메서드명**: 영어

### 2.3 접근 제한자

| 상황 | 스타일 |
|------|--------|
| 인스펙터 노출 필요 | `[field: SerializeField] public int HouseCount { get; private set; }` |
| 인스펙터 노출 불필요 | `private int _houseCount;` |
| NetworkVariable | NGO 구조 그대로 |

- `public` 필드 사용 금지. 인스펙터 노출이 필요하면 `[field: SerializeField]` + 프로퍼티 사용

### 2.4 에러 처리 패턴

| 상황 | 패턴 |
|------|------|
| 컴포넌트 가져올 때 | `TryGetComponent` (`GetComponent` 금지 — null 위험) |
| 참조가 없을 수도 있을 때 | `?.` null 조건부 연산자 |
| 있어야만 하는 참조 | 초기화 시 `Debug.Assert`로 검증 |
| 네트워크 에러 | `try-catch` + 유저에게 UI로 알림 |
| ServerRpc 검증 실패 | early return + 경고 로그 |

### 2.5 비동기 처리: Awaitable + CancellationToken

모든 비동기 로직은 Unity 6의 `Awaitable`을 사용한다. `Awaitable`과 `CancellationToken`은 **반드시 세트로 사용**한다.

| 항목 | Coroutine | Task (C#) | **Awaitable (채택)** |
|------|-----------|-----------|---------------------|
| GC 할당 | 매 호출마다 발생 | 매 호출마다 발생 | **제로 할당 (GC-free)** |
| 취소 지원 | 없음 (수동) | CancellationToken | **DestroyToken 자동 연동** |
| 반환값 | 불가 | 가능 | **가능** |
| Unity 생명주기 | MonoBehaviour 종속 | 별도 관리 필요 | **자연스러운 통합** |
| 모바일 성능 | GC 스파이크 위험 | GC 스파이크 위험 | **프레임 안정성 보장** |

**사용 가이드라인**:
1. 새로운 비동기 로직 추가 시 반드시 `Awaitable`/`AwaitableCompletionSource` 사용
2. `StartCoroutine()` 금지 — 기존 코루틴 발견 시 Awaitable로 마이그레이션
3. `System.Threading.Tasks.Task` 금지 — Unity 메인 스레드 안전성 문제
4. 오래 걸리는 작업은 `Awaitable.NextFrameAsync()` 또는 `Awaitable.WaitForSecondsAsync()`로 프레임 분산
5. 안전 타임아웃 패턴: 장시간 대기 로직에는 반드시 타임아웃 fallback 추가

### 2.6 성능 규칙 (모바일 최적화)

| 규칙 | 이유 |
|------|------|
| `Update()`에서 GC 할당 금지 (string 연결, LINQ, `new List` 등) | 매 프레임 GC 누적 → 프레임 드롭 |
| `Find`, `FindObjectOfType` 런타임 사용 금지 | 매번 전체 씬 탐색 → 느림 |
| 문자열 비교 시 `StringComparison.Ordinal` 사용 | GC 할당 줄임 |
| `Camera.main` 캐싱 | 매 호출마다 FindGameObjectWithTag 발생 |
| 자주 생성/파괴하는 오브젝트는 풀링 | Instantiate/Destroy GC 방지 |

### 2.7 주석 규칙
- 주석은 **최소화**한다. 메서드/변수 이름을 명확하게 지어서 코드가 스스로 설명하게 한다
- **"왜"** 이렇게 했는지만 주석으로 남긴다 ("무엇을" 하는지는 코드가 말한다)
- 기획서에 있는 규칙(모노폴리 룰 등)의 기술적 이유만 주석
- XML 주석(`/// <summary>`)은 사용하지 않는다
- `// TODO:` 는 허용

### 2.8 파일/폴더 구조

```
Assets/Scripts/
├── Core/        ← 핵심 게임 로직 (GameManager, FSM, TurnManager)
├── Board/       ← 보드, 타일, 주사위, 거래, 경매
├── Player/      ← 플레이어 데이터, 토큰, 입력
├── Network/     ← 네트워크 매니저, 연결 UI
├── UI/          ← 팝업, HUD
├── Editor/      ← 에디터 도구
└── Resources/   ← ScriptableObject 에셋
```

- 새 스크립트는 기존 폴더 구조에 맞춰 배치 (함부로 새 폴더 만들지 않음)
- 한 스크립트 = 한 클래스 (파일명 = 클래스명)
- ScriptableObject 데이터는 `Resources/` 하위에 배치

---

## 3. Scene/Prefab 규칙

| 상황 | 방법 |
|------|------|
| 씬에 오브젝트 추가/수정 | MCP `execute_editor_command`로 에디터에서 실행 |
| 프리팹 수정 | MCP로 에디터에서 실행 |
| `.unity` / `.prefab` 파일 직접 텍스트 편집 | **금지** |
| 씬 변경이 필요한 작업 후 | 반드시 에디터에서 씬 저장 |

---

## 4. Git 워크플로우

### 4.1 Trunk-Based Development

```
main              ← 항상 배포 가능 상태
  ├── feature/card-system      ← 짧은 수명 (1~2일)
  ├── fix/rent-bug             ← 바로 머지
  └── (develop 브랜치 없음)
```

- `develop` 브랜치 없음. `main`에 바로 머지
- feature 브랜치는 짧게 유지 (1~2일)
- 문제 있으면 브랜치째로 버림

### 4.2 커밋 메시지 (Conventional Commits)

```
feat: 찬스 카드 시스템 구현
fix: 임대료 독점 보너스 미적용 수정
refactor: TurnManager 상태 머신 분리
chore: NGO 패키지 1.12로 업데이트
docs: CLAUDE.md 코딩 컨벤션 추가
```

| 접두사 | 용도 |
|--------|------|
| `feat` | 새 기능 |
| `fix` | 버그 수정 |
| `refactor` | 코드 구조 개선 (동작 변경 없음) |
| `chore` | 패키지 업데이트, 설정 변경 등 |
| `docs` | 문서 수정 |

- 접두사는 영어, 본문은 한국어 허용

---

## 5. 테스트 정책

| 단계 | 담당 | 방법 |
|------|------|------|
| 컴파일 에러 | AI 자동 | MCP `get_logs`로 확인 |
| 순수 로직 (계산, 판정) | AI 자동 | Edit Mode 테스트 코드 작성 + 실행 |
| 오브젝트 상태 (좌표, 컴포넌트) | AI 자동 | MCP `get_game_objects_info`로 확인 |
| 시각적 결과 (애니메이션, UI) | 직접 확인 | 에디터에서 Play |
| 네트워크 동기화 | 직접 확인 | 로컬 멀티 2개 클라이언트 |

---

## 6. 게임 컨셉

3D Monopoly는 클래식 모노폴리 보드게임을 3D 모바일 환경에서 실시간 멀티플레이로 즐길 수 있는 게임이다. 보드게임 팬을 타겟으로, 원작의 전략적 깊이를 유지하면서 모바일에 최적화된 터치 조작과 직관적인 UI를 제공한다.

### 6.1 핵심 특징
- **3D 보드**: 40칸 정사각형 보드를 3D로 구현 (11x11 중공 정사각형 배치)
- **실시간 멀티플레이**: Unity Netcode for GameObjects(NGO) + Relay + Lobby 기반 온라인/로컬 대전
- **모바일 퍼스트**: 터치 제스처 (탭, 스와이프, 핀치, 롱프레스) 기반 조작
- **서버 권위 구조**: 호스트가 모든 게임 로직을 처리하여 치팅 방지

### 6.2 타겟 유저

| 항목 | 내용 |
|------|------|
| 주 타겟 | 보드게임 팬 (모노폴리를 알거나 좋아하는 유저) |
| 연령대 | 12세 이상 |
| 플랫폼 | Android / iOS 모바일 |
| 플레이 환경 | 온라인 매칭 또는 로컬 같은 네트워크 |

### 6.3 수익 모델

| 유형 | 설명 |
|------|------|
| 기본 | 무료 다운로드 (F2P) |
| IAP | 토큰 스킨, 보드 테마, 주사위 이펙트 등 코스메틱 아이템 판매 |
| 참고 | 게임플레이에 영향을 주는 P2W 요소 없음 |

---

## 7. 게임 규칙

### 7.1 기본 규칙 (클래식 모노폴리 기반)

#### 플레이어

| 항목 | 값 |
|------|-----|
| 인원 | 2~6명 |
| 시작 자금 | $1,500 |
| 시작 위치 | GO 타일 (0번) |
| 토큰 색상 | 빨강, 파랑, 초록, 노랑, 보라, 주황 (6색) |

#### 보드 구성 (40칸)

| 칸 번호 | 타일 유형 | 설명 |
|---------|----------|------|
| 0 | GO | 시작/통과 시 $200 지급 |
| 1, 3 | Brown 부동산 | Mediterranean Ave, Baltic Ave |
| 2 | 소득세 | $200 납부 |
| 4 | Reading Railroad | 역 |
| 5, 6, 8, 9 | Light Blue 부동산 | Oriental Ave 등 |
| 7 | Chance | 찬스 카드 |
| 10 | Jail / Just Visiting | 감옥 |
| 11, 13, 14 | Pink 부동산 | St. Charles Place 등 |
| 12 | Electric Company | 유틸리티 |
| 15 | Pennsylvania Railroad | 역 |
| 16, 18, 19 | Orange 부동산 | St. James Place 등 |
| 17 | Community Chest | 커뮤니티 체스트 카드 |
| 20 | Free Parking | 세금 풀 보너스 (하우스룰) |
| 21, 23, 24 | Red 부동산 | Kentucky Ave 등 |
| 22 | Chance | 찬스 카드 |
| 25 | B&O Railroad | 역 |
| 26, 27, 29 | Yellow 부동산 | Atlantic Ave 등 |
| 28 | Water Works | 유틸리티 |
| 30 | Go To Jail | 감옥 이동 |
| 31, 32, 34 | Green 부동산 | Pacific Ave 등 |
| 33 | Community Chest | 커뮤니티 체스트 카드 |
| 35 | Short Line Railroad | 역 |
| 36 | Chance | 찬스 카드 |
| 37, 39 | Dark Blue 부동산 | Park Place, Boardwalk |
| 38 | 사치세 | $100 납부 |

#### 색상 그룹 및 부동산 데이터

| 색상 그룹 | 칸 수 | 구매가 범위 | 집 건설비 |
|-----------|-------|------------|----------|
| Brown | 2 | $60~$60 | $50 |
| Light Blue | 3 | $100~$120 | $50 |
| Pink | 3 | $140~$160 | $100 |
| Orange | 3 | $180~$200 | $100 |
| Red | 3 | $220~$240 | $150 |
| Yellow | 3 | $260~$280 | $150 |
| Green | 3 | $300~$320 | $200 |
| Dark Blue | 2 | $350~$400 | $200 |
| Station (역) | 4 | $200 | - |
| Utility (유틸리티) | 2 | $150 | - |

**총 구매 가능 타일: 28개** (부동산 22 + 역 4 + 유틸리티 2)

### 7.2 턴 진행 흐름

```
TurnStart → RollDice → MoveToken → TileAction → CheckBankrupt → PostTurn → (반복)
```

**상태 머신 (GameStateMachine)**: 9가지 상태
- `LobbyWaiting` → `TurnStart` → `RollDice` → `MoveToken` → `TileAction` → `CheckBankrupt` → `PostTurn` → (반복)
- `Bankruptcy` (파산 처리)
- `GameOver` (게임 종료)

### 7.3 주사위 규칙

| 규칙 | 설명 |
|------|------|
| 기본 | 2d6 (1~6 두 개) 합산만큼 이동 |
| 더블 | 같은 숫자 나오면 한 번 더 굴림 |
| 3연속 더블 | 3번 연속 더블 시 즉시 감옥행 |
| 주사위 애니메이션 | 1초간 회전 후 결과 표시 |

### 7.4 부동산 시스템

#### 구매
- 빈 부동산에 도착 → 구매 팝업 표시
- 구매 거절 시 → 경매 시작 (전 플레이어 대상)

#### 임대료 (Rent)

| 상태 | 계산 방식 |
|------|----------|
| 빈 땅 | 기본 임대료 |
| 독점 (같은 색 전부 소유) | 기본 임대료 × 2 |
| 집 1~4채 | PropertyData에 정의된 고정 금액 |
| 호텔 | PropertyData에 정의된 호텔 금액 |
| 저당 잡힌 부동산 | 임대료 없음 |
| 역 | $25 × (소유한 역 수) |
| 유틸리티 | 주사위 합 × 배수 (1개: ×4, 2개: ×10) |

#### 건설 규칙
- **독점 필수**: 같은 색상 그룹 전부 소유해야 건설 가능
- **균등 건설**: 그룹 내 건물 수 차이 ±1 이내 (Even Building Rule)
- **단계**: 집 0→1→2→3→4→호텔(5)
- **저당 불가**: 저당 잡힌 부동산엔 건설 불가
- **매각**: 건설의 역순, 균등 매각 규칙 적용

#### 저당 (Mortgage)
- 부동산을 은행에 저당: 구매가의 50% 수령
- 저당 해제: 저당가 + 10% 이자 납부
- 저당 중: 임대료 수취 불가, 건설 불가

### 7.5 감옥 시스템

| 진입 조건 | 설명 |
|----------|------|
| Go To Jail 도착 | 30번 타일 도착 시 즉시 감옥(10번)으로 이동 |
| 3연속 더블 | 한 턴에 3번 연속 더블 시 감옥행 |
| 찬스/커뮤니티 카드 | "감옥으로 가시오" 카드 |

| 탈출 조건 | 설명 |
|----------|------|
| 더블 굴리기 | 감옥에서 더블 나오면 즉시 탈출 + 이동 |
| 3턴 경과 | 3턴 동안 더블 못 내면 $50 벌금 후 이동 |
| 보석금 | $50 지불하고 즉시 탈출 |
| Get Out of Jail Free 카드 | 카드 사용하여 탈출 |

### 7.6 특수 타일

#### GO (0번 타일)
- 통과 또는 도착 시 $200 수령

#### Free Parking (20번 타일) — 하우스룰
- **세금 풀 시스템**: 소득세($200), 사치세($100), 찬스/커뮤니티 벌금이 Free Parking 풀에 축적
- 도착한 플레이어가 풀에 쌓인 금액 전부 획득
- 풀이 비어있으면 아무 일도 일어나지 않음

#### 소득세 (2번 타일)
- $200 납부 → Free Parking 풀에 적립

#### 사치세 (38번 타일)
- $100 납부 → Free Parking 풀에 적립

#### Go To Jail (30번 타일)
- 즉시 감옥(10번)으로 이동, GO 통과 보너스 없음

### 7.7 시간 제한 시스템

| 타이머 유형 | 기본값 | 설명 |
|------------|--------|------|
| 턴 타이머 | 60초 | 한 턴 내 행동 제한 시간. 초과 시 자동으로 턴 종료 |
| 총 게임 시간 | 60분 | 게임 전체 제한 시간. 초과 시 자산 최다 보유자 승리 |

### 7.8 승리/패배 조건

| 조건 | 설명 |
|------|------|
| 기본 승리 | 다른 모든 플레이어가 파산하면 마지막 생존자 승리 |
| 시간 초과 승리 | 총 게임 시간 초과 시 총 자산(현금 + 부동산 가치 + 건물 가치)이 가장 많은 플레이어 승리 |
| 파산 | 돈이 부족하고 자산을 처분해도 부채를 갚을 수 없을 때 |

---

## 8. 카드 시스템

### 8.1 찬스 카드 (Chance)
찬스 타일(7, 22, 36번)에 도착 시 카드 1장을 뽑는다.

| # | 카드 내용 | 효과 |
|---|----------|------|
| 1 | Advance to GO | GO로 이동, $200 수령 |
| 2 | Advance to Boardwalk | Boardwalk(39번)로 이동 |
| 3 | Advance to Illinois Ave | Illinois Ave(24번)로 이동, GO 통과 시 $200 |
| 4 | Advance to St. Charles Place | St. Charles Place(11번)로 이동, GO 통과 시 $200 |
| 5 | Advance to nearest Railroad | 가장 가까운 역으로 이동, 임대료 2배 |
| 6 | Advance to nearest Railroad | (동일) |
| 7 | Advance to nearest Utility | 가장 가까운 유틸리티로 이동, 주사위 ×10 |
| 8 | Bank pays dividend | 은행이 $50 지급 |
| 9 | Get Out of Jail Free | 보관 가능, 감옥 탈출 시 사용 |
| 10 | Go Back 3 Spaces | 3칸 뒤로 이동 |
| 11 | Go to Jail | 감옥행, GO 보너스 없음 |
| 12 | Building Repairs | 집당 $25, 호텔당 $100 수리비 납부 |
| 13 | Speeding Fine | $15 벌금 |
| 14 | Reading Railroad Trip | Reading Railroad(5번)로 이동, GO 통과 시 $200 |
| 15 | Chairman of the Board | 다른 모든 플레이어에게 각 $50 지급 |
| 16 | Building Loan Matures | 은행이 $150 지급 |

### 8.2 커뮤니티 체스트 카드 (Community Chest)
커뮤니티 타일(2, 17, 33번)에 도착 시 카드 1장을 뽑는다.

| # | 카드 내용 | 효과 |
|---|----------|------|
| 1 | Advance to GO | GO로 이동, $200 수령 |
| 2 | Bank Error | 은행이 $200 지급 |
| 3 | Doctor's Fee | $50 납부 |
| 4 | Stock Sale | 은행이 $50 지급 |
| 5 | Get Out of Jail Free | 보관 가능, 감옥 탈출 시 사용 |
| 6 | Go to Jail | 감옥행, GO 보너스 없음 |
| 7 | Holiday Fund Matures | 은행이 $100 지급 |
| 8 | Income Tax Refund | 은행이 $20 지급 |
| 9 | Birthday | 다른 모든 플레이어에게서 각 $10 수령 |
| 10 | Life Insurance Matures | 은행이 $100 지급 |
| 11 | Hospital Fee | $100 납부 |
| 12 | School Fee | $50 납부 |
| 13 | Consultancy Fee | 은행이 $25 지급 |
| 14 | Street Repairs | 집당 $40, 호텔당 $115 수리비 납부 |
| 15 | Beauty Contest Prize | 은행이 $10 지급 |
| 16 | Inheritance | 은행이 $100 지급 |

### 8.3 카드 시스템 구현 방식
- 게임 시작 시 각 덱(찬스/커뮤니티) 무작위 셔플
- 뽑은 카드는 덱 맨 아래로 재배치 (순환)
- "Get Out of Jail Free" 카드만 별도 보관 → 사용 또는 거래 가능
- **카드 데이터**: ScriptableObject로 관리 (CardData.asset)
- **카드 이펙트**: Strategy 패턴으로 각 카드 효과 개별 구현
- 향후 독자적인 카드(이벤트 카드, 시즌 한정 카드 등)를 추가할 수 있는 구조로 설계

---

## 9. 거래 시스템 (Trade)

### 9.1 거래 규칙
- 자신의 턴에 다른 플레이어에게 거래 제안 가능
- **거래 가능 항목**: 부동산, 현금, Get Out of Jail Free 카드
- **거래 불가 항목**: 건물이 지어진 부동산 (건물을 먼저 매각해야 거래 가능)
- 양측 합의 시 즉시 교환 수행

### 9.2 거래 UI 흐름
1. 거래 요청자: 제안할 아이템 + 현금 설정
2. 상대방: 요청할 아이템 + 현금 설정
3. 쌍방 확인 후 "제안" 버튼
4. 상대 수락/거절
5. 수락 시 서버에서 검증 후 교환 실행

---

## 10. 경매 시스템 (Auction)

- 부동산 도착 후 구매 거절 시 자동 경매 시작
- **참여자**: 파산하지 않은 모든 플레이어 (거절한 플레이어 포함)
- **시작가**: $1
- **제한 시간**: 15초
- **입찰**: 현재 최고가보다 높은 금액으로 입찰
- **낙찰**: 타이머 종료 시 최고 입찰자에게 판매
- **유찰**: 입찰자 없으면 은행 보유 (누구도 구매 안 함)

---

## 11. 파산 처리 (Bankruptcy)

### 11.1 파산 조건
- 임대료, 세금, 카드 벌금 등을 지불할 현금이 부족할 때
- 자산 처분(건물 매각, 부동산 저당)으로도 충당 불가능할 때

### 11.2 파산 시 자산 처리

| 채권자 | 처리 방식 |
|--------|----------|
| 다른 플레이어 | 파산 플레이어의 모든 부동산/카드가 채권자에게 이전 |
| 은행 (세금/카드) | 모든 부동산이 즉시 경매에 부쳐짐 |

### 11.3 파산 UI
- 부채 금액 및 채권자 표시
- 자산 목록 (매각/저당 옵션)
- "파산 선언" 최종 버튼

---

## 12. 멀티플레이 & 네트워크

### 12.1 네트워크 아키텍처

```
[클라이언트 A (Host)]  ←→  [Unity Relay Server]  ←→  [클라이언트 B]
         ↑                                                    ↑
         └── Lobby Service (매칭, JoinCode 공유) ─────────────┘
```

| 항목 | 기술 |
|------|------|
| 멀티플레이 프레임워크 | Unity Netcode for GameObjects (NGO) |
| 중계 서버 | Unity Relay |
| 매칭/로비 | Unity Lobby Service |
| 인증 | Unity Anonymous Authentication |
| 전송 방식 | Relay 기반 P2P (Host가 게임 서버 역할) |

### 12.2 연결 방식

#### 온라인 플레이
1. 호스트: Relay 할당 → Lobby 생성 (JoinCode 메타데이터) → 대기
2. 클라이언트: JoinCode 입력 → Lobby 검색 → Relay 접속 → 게임 참가

#### 로컬 플레이
1. 호스트: 127.0.0.1:7777 직접 호스팅 (Relay 없음)
2. 클라이언트: 같은 네트워크에서 직접 연결

### 12.3 동기화 정책

| 데이터 | 동기화 방식 | 권한 |
|--------|------------|------|
| 게임 상태 (FSM) | NetworkVariable | 서버 쓰기, 전체 읽기 |
| 활성 플레이어 | NetworkVariable | 서버 쓰기, 전체 읽기 |
| 플레이어 데이터 (돈, 감옥, 파산) | NetworkVariable | 서버 쓰기, 전체 읽기 |
| 부동산 소유/건물/저당 | NetworkVariable | 서버 쓰기, 전체 읽기 |
| 토큰 위치 | NetworkVariable + ClientRpc | 서버 쓰기, 클라이언트 애니메이션 |
| 주사위 결과 | ClientRpc 브로드캐스트 | 서버 결정, 전체 수신 |
| 플레이어 행동 요청 | ServerRpc | 클라이언트 요청, 서버 검증 |

### 12.4 접속 관리

| 항목 | 설명 |
|------|------|
| 최대 인원 | 6명 |
| 접속 승인 | ConnectionApproval 콜백으로 인원 제한 |
| 로비 하트비트 | 30초 간격으로 Lobby 갱신 (만료 방지) |
| 연결 끊김 | 재접속 대기 → 타임아웃 시 제거 |

### 12.5 재접속/복구 시스템

#### 재접속 흐름
```
[연결 끊김 감지]
      │
      ▼
[서버] 해당 플레이어를 "일시 이탈" 상태로 전환
      │  ← 턴이 돌아오면 자동 스킵
      │  ← 타이머 시작 (재접속 대기)
      ▼
[클라이언트] 재접속 시도 화면 표시
      │
      ├─ 재접속 성공 → 게임 상태 전체 동기화 후 복귀
      │
      └─ 대기 시간 초과 → 해당 플레이어 강제 파산 처리
                          자산은 은행 귀속 후 경매
```

#### 주요 규칙

| 항목 | 값 |
|------|-----|
| 재접속 대기 시간 | 120초 (2분) |
| 이탈 중 턴 처리 | 자동 스킵 (행동 없음) |
| 복귀 시 동기화 | NetworkVariable 기반 자동 상태 복원 |
| 대기 초과 시 | 강제 파산 → 자산 은행 귀속 → 경매 |
| 호스트 이탈 시 | 호스트 마이그레이션 (추후 구현) 또는 게임 종료 |

### 12.6 채팅 & 이모티콘 시스템

#### 빠른 이모티콘 (Quick Emote)
- 미리 정의된 이모티콘을 탭 한 번으로 전송
- 화면에 말풍선/이펙트로 표시 (2~3초 후 자동 소멸)
- 스팸 방지: 3초 쿨다운

| 이모티콘 | 의미 |
|---------|------|
| 👍 | 좋아요 / 동의 |
| 😂 | 웃음 |
| 😱 | 놀람 / 충격 |
| 😡 | 분노 |
| 🎉 | 축하 |
| 💸 | 돈 관련 (임대료 등) |
| ⏰ | 빨리 해줘 |
| 🤝 | 거래하자 |

#### 텍스트 채팅

| 항목 | 설명 |
|------|------|
| 입력 방식 | 하단 채팅 입력창 (접을 수 있음) |
| 표시 | 화면 좌측에 채팅 로그 (반투명, 자동 페이드) |
| 글자 수 제한 | 최대 100자 |
| 필터링 | 비속어 필터 적용 |
| 동기화 | ServerRpc → ClientRpc 브로드캐스트 |

---

## 13. UI/UX

### 13.1 화면 구성

#### 로비 화면 (ConnectionUI)
```
┌──────────────────────────┐
│      3D MONOPOLY         │
│                          │
│   [ 호스트 게임 ]          │
│   [ 참가 (코드 입력) ]      │
│   [ 로컬 플레이 ]          │
│                          │
│   ── 또는 ──              │
│   [ 로컬 호스트 ]          │
│   [ 로컬 참가 ]            │
└──────────────────────────┘
```

#### 로비 대기 화면
```
┌──────────────────────────┐
│  Join Code: ABCD1234     │
│                          │
│  접속 플레이어:             │
│   ● Player 1 (호스트)     │
│   ● Player 2             │
│   ● Player 3             │
│                          │
│   [ 게임 시작 ]  [ 나가기 ] │
└──────────────────────────┘
```

#### 인게임 HUD (GameplayUIManager)
```
┌──────────────────────────┐
│ $1,500          ⏱ 00:45  │  ← 잔액 / 턴 타이머
│                          │
│      [3D 보드 뷰]         │  ← 스와이프로 회전, 핀치로 줌
│                          │
│ 🎲 결과: 3 + 4 = 7       │  ← 주사위 결과
│ 내 턴!                    │  ← 턴 표시
│                          │
│ [ 주사위 ] [ 거래 ] [ 건설 ]│  ← 액션 버튼
└──────────────────────────┘
```

#### 부동산 구매 팝업 (PropertyPopup)
```
┌──────────────────────────┐
│  ■ Mediterranean Avenue  │
│  Brown                   │
│                          │
│  구매가: $60              │
│  임대료: $2               │
│  집 1채: $10              │
│  ...                     │
│  호텔: $250               │
│                          │
│  [ 구매 $60 ]  [ 경매 ]    │
└──────────────────────────┘
```

### 13.2 터치 제스처 (MobileInputHandler)

| 제스처 | 동작 |
|--------|------|
| 탭 | 주사위 굴리기 (자기 턴일 때) / 타일 선택 |
| 더블 탭 | 타일 상세 정보 보기 |
| 스와이프 | 카메라 회전 (보드 둘러보기) |
| 핀치 | 카메라 줌 인/아웃 |
| 롱 프레스 (0.5초) | 컨텍스트 메뉴 (건설/저당/거래) |

### 13.3 UI 텍스트 언어
- 기본 언어: 한국어
- 부동산 이름: 영어 원본 유지 (Mediterranean Ave 등)
- 폰트: 한국어 지원 폰트 사용 (NanumSquare 등)

---

## 14. 비주얼 & 오디오

### 14.1 아트 스타일

| 항목 | 설명 |
|------|------|
| 렌더 파이프라인 | URP (Universal Render Pipeline) |
| 보드 | 3D 정사각형, 타일별 색상 구분 |
| 토큰 | 단색 3D 오브젝트 (6색) |
| 토큰 이동 | 칸별 홉 애니메이션 (사인 커브 점프, 높이 0.4) |
| 주사위 | 3D 큐브, 회전 애니메이션 (1초) |

### 14.2 사운드

#### SFX (효과음)

| 이벤트 | 효과음 |
|--------|--------|
| 주사위 굴리기 | 주사위 구르는 소리 |
| 토큰 이동 | 칸마다 가벼운 착지음 |
| 부동산 구매 | 결제/구매 효과음 |
| 임대료 징수 | 코인/현금 효과음 |
| 집/호텔 건설 | 건설/망치 효과음 |
| 감옥행 | 철창 닫히는 소리 |
| 파산 | 파산/실패 효과음 |
| 찬스/커뮤니티 카드 | 카드 뒤집는 소리 |
| 게임 승리 | 축하 팡파르 |

#### BGM

| 상황 | BGM |
|------|-----|
| 로비/대기 | 밝고 경쾌한 대기 음악 |
| 인게임 | 긴장감 있는 보드게임 음악 (루프) |
| 게임 종료 | 승리/패배에 따른 엔딩 음악 |

### 14.3 튜토리얼
- 첫 실행 시 자동 시작 (스킵 가능)
- 단계별 하이라이트:
  1. 주사위 굴리기 안내
  2. 토큰 이동 설명
  3. 부동산 구매 방법
  4. 집/호텔 건설 방법
  5. 임대료 지불 설명
  6. 찬스/커뮤니티 카드 설명
  7. 감옥 탈출 방법
  8. 거래 방법
- 메뉴에서 언제든 다시 볼 수 있음

---

## 15. 기술 아키텍처

### 15.1 스크립트 구조

```
Assets/Scripts/
├── Core/                    # 핵심 게임 로직
│   ├── GameManager.cs       # 게임 전체 오케스트레이터 (싱글톤)
│   ├── GameStateMachine.cs  # 9상태 FSM (NetworkVariable 동기화)
│   ├── TurnManager.cs       # 턴 순서/타이머 관리
│   └── GameplayUIManager.cs # 인게임 HUD 컨트롤러
│
├── Board/                   # 보드 & 타일 시스템
│   ├── BoardManager.cs      # 40칸 보드 레지스트리, GO통과 감지
│   ├── TileBase.cs          # 타일 추상 클래스 (11종 TileType)
│   ├── PropertyTile.cs      # 구매 가능 타일 (소유/건물/임대료)
│   ├── PropertyData.cs      # ScriptableObject 부동산 카드 데이터
│   ├── DiceController.cs    # 주사위 굴림/애니메이션 (ServerRpc)
│   ├── TradeManager.cs      # 거래 시스템
│   └── AuctionManager.cs    # 경매 시스템
│
├── Player/                  # 플레이어 시스템
│   ├── PlayerData.cs        # 플레이어 동기화 데이터 (돈/감옥/부동산)
│   ├── PlayerToken.cs       # 3D 토큰 오브젝트 + 네트워크 동기화
│   ├── PlayerMovement.cs    # 이동 애니메이션 (Awaitable, GC-free)
│   └── MobileInputHandler.cs# 터치 제스처 입력 처리
│
├── Network/                 # 네트워크 시스템
│   ├── MonopolyNetworkManager.cs # UGS 인증/Relay/Lobby/세션 관리
│   ├── ConnectionUI.cs      # 로비 화면 UI
│   └── NetworkEvents.cs     # 네트워크 직렬화 구조체
│
├── UI/                      # UI 시스템
│   ├── PropertyPopup.cs     # 부동산 구매/경매/저당 팝업
│   ├── BankruptcyPopup.cs   # 파산 처리 화면
│   ├── TradePopup.cs        # 거래 제안 화면
│   └── HUDController.cs     # 통합 HUD (액션 버튼, 플레이어 정보)
│
├── Editor/                  # 에디터 자동 생성 도구
│   ├── MonopolyBoardGenerator.cs  # 40칸 3D 보드 자동 생성
│   ├── MonopolyDataGenerator.cs   # PropertyData 에셋 + 타일 자동 연결
│   ├── KoreanFontSetup.cs        # 한국어 폰트 설정
│   └── BatchFontSetup.cs         # 폰트 일괄 적용
│
└── Resources/
    └── PropertyData/        # 28개 부동산 ScriptableObject 에셋
```

### 15.2 주요 디자인 패턴

| 패턴 | 적용 위치 | 설명 |
|------|----------|------|
| Singleton | GameManager, TurnManager, BoardManager, DiceController | 전역 접근 가능한 매니저 |
| State Machine (FSM) | GameStateMachine | 게임 흐름 제어 (9상태) |
| Observer (이벤트) | 모든 Manager의 C# event | 컴포넌트 간 느슨한 결합 |
| Server Authority | 모든 NetworkBehaviour | 서버만 상태 변경, 클라이언트는 읽기 전용 |
| ScriptableObject | PropertyData | 부동산 정적 데이터 에셋화 |
| Strategy | 카드 이펙트 | 각 카드 효과 개별 구현 |
| Awaitable (GC-free) | PlayerMovement, DiceController 등 | 코루틴 대신 할당 없는 비동기 처리 |

### 15.3 핵심 NetworkVariable 목록

| 변수 | 스크립트 | 용도 |
|------|---------|------|
| `currentState` | GameStateMachine | 현재 게임 상태 (9종) |
| `activePlayerId` | TurnManager | 현재 활성 플레이어 ClientId |
| `money` | PlayerData | 플레이어 잔액 |
| `isBankrupt` | PlayerData | 파산 여부 |
| `jailTurnsRemaining` | PlayerData | 감옥 남은 턴 (0=자유) |
| `getOutOfJailCards` | PlayerData | 감옥 탈출 카드 수 |
| `ownedPropertyIndices` | PlayerData | 소유 부동산 인덱스 리스트 |
| `ownerClientId` | PropertyTile | 부동산 소유자 |
| `houseCount` | PropertyTile | 건물 수 (0~5) |
| `isMortgaged` | PropertyTile | 저당 여부 |
| `currentTileIndex` | PlayerToken | 토큰 현재 위치 (0~39) |
| `lastDie1`, `lastDie2` | DiceController | 마지막 주사위 값 |

### 15.4 Awaitable 적용 현황

| 스크립트 | 비동기 작업 | 설명 |
|---------|-----------|------|
| PlayerMovement.cs | `MoveToTile()`, `HopToWaypointAsync()` | 칸별 홉 이동 애니메이션 (프레임 단위 Lerp) |
| DiceController.cs | 주사위 애니메이션 + 결과 대기 | 1초 회전 연출 후 GameManager에 결과 전달 |
| MobileInputHandler.cs | `LongPressDetectorAsync()` | 0.5초 롱프레스 감지 |
| GameplayUIManager.cs | 초기화 대기 | NetworkManager/PlayerData 스폰 대기 |

---

## 16. MCP 연동 및 자동화

본 프로젝트는 **Unity MCP(Model Context Protocol)**를 통해 Claude Code와 Unity Editor를 직접 연결하여, 코드 작성부터 에디터 조작까지 AI 기반 자동화를 수행한다.

### 16.1 Unity MCP 도구

| 카테고리 | MCP 도구 | 자동화 내용 |
|---------|---------|------------|
| 씬 조작 | `execute_editor_command` | C# 코드를 Unity Editor에서 직접 실행 |
| 씬 분석 | `get_current_scene_info` | 현재 씬의 계층 구조 조회 |
| 오브젝트 검사 | `get_game_objects_info` | 특정 GameObject의 컴포넌트/속성 조회 |
| 에디터 상태 | `get_editor_state` | Unity 버전, 플레이 모드 여부 확인 |
| 로그 모니터링 | `get_logs` | Unity Console 로그 조회, 에러/경고 필터링 |
| 파일 읽기/쓰기 | `read_file`, `write_file`, `edit_file` | 스크립트 직접 읽기/수정/생성 |
| 파일 탐색 | `directory_tree`, `list_directory`, `search_files` | 프로젝트 구조 탐색 |
| 에셋 검색 | `find_assets_by_type` | 타입별 에셋 일괄 검색 |
| 다중 파일 | `read_multiple_files` | 여러 파일 동시 읽기 |
| 연결 확인 | `verify_connection` | MCP ↔ Unity Editor 연결 확인 |

### 16.2 자동화 워크플로우

#### 새 기능 구현
```
1) get_current_scene_info → 현재 씬 구조 파악
2) find_assets_by_type → 관련 에셋 확인
3) read_multiple_files → 관련 스크립트 일괄 분석
4) write_file / edit_file → 스크립트 작성/수정
5) execute_editor_command → 씬에 컴포넌트 부착, 프리팹 생성, 참조 연결
```

#### 디버깅
```
1) get_logs (Error, Exception) → 에러 로그 수집
2) get_game_objects_info → 문제 오브젝트 상태 확인
3) read_file → 관련 스크립트 분석
4) edit_file → 버그 수정
5) get_logs → 수정 후 에러 해소 확인
```

#### 에디터 도구 실행
```
execute_editor_command →
  ├─ MonopolyBoardGenerator.GenerateBoard()
  ├─ MonopolyDataGenerator.GeneratePropertyData()
  ├─ MonopolyDataGenerator.AttachPropertyTiles()
  └─ MonopolyDataGenerator.GenerateUI()
```

---

## 17. 개발 현황 및 로드맵

### 17.1 현재 구현 상태

| 시스템 | 상태 | 비고 |
|--------|------|------|
| 보드 생성 (40칸 3D) | ✅ 완료 | 에디터 자동 생성 도구 포함 |
| 부동산 데이터 (28개) | ✅ 완료 | ScriptableObject 에셋 |
| 게임 상태 머신 (FSM) | ✅ 완료 | 9상태 네트워크 동기화 |
| 턴 관리 | ✅ 완료 | 턴 순서, 턴 타이머 |
| 주사위 굴림 | ✅ 완료 | 서버 검증, 더블/3연속 더블 |
| 토큰 이동 애니메이션 | ✅ 완료 | 칸별 홉, Awaitable |
| GO 통과 보너스 | ✅ 완료 | $200 자동 지급 |
| 부동산 구매 | ✅ 완료 | 구매 팝업, 서버 검증 |
| 임대료 징수 | ✅ 완료 | 독점 보너스, 건물별 임대료 |
| 집/호텔 건설 | ✅ 완료 | 균등 건설 규칙 |
| 저당 시스템 | ✅ 완료 | 저당/해제 로직 |
| 감옥 시스템 | ✅ 완료 | 진입/탈출 조건 전부 |
| 파산 판정 | ✅ 완료 | 잔액 ≤ 0 시 제거 |
| 승리 판정 | ✅ 완료 | 마지막 생존자 |
| 멀티플레이 (NGO+Relay+Lobby) | ✅ 완료 | 온라인/로컬 |
| 로비 UI | ✅ 완료 | 호스트/참가/코드 입력 |
| 인게임 HUD (기본) | ✅ 완료 | 잔액, 턴 표시, 주사위 버튼 |
| 모바일 입력 (터치 제스처) | ✅ 완료 | 탭/스와이프/핀치/롱프레스 |
| 거래 시스템 | ⚠️ 스텁 | 핵심 로직/UI 미구현 |
| 경매 시스템 | ⚠️ 스텁 | 핵심 로직/UI 미구현 |
| 찬스/커뮤니티 카드 | ❌ 미구현 | 시스템 자체 없음 |
| Free Parking 세금 풀 | ❌ 미구현 | 하우스룰 적용 필요 |
| 소득세/사치세 | ❌ 미구현 | 타일 효과 없음 |
| 파산 자산 처분 UI | ⚠️ 스텁 | 팝업 껍데기만 존재 |
| 통합 HUD (액션 버튼) | ⚠️ 스텁 | 거래/건설/저당 버튼 미연결 |
| 총 게임 시간 제한 | ❌ 미구현 | |
| 자산 기반 승리 판정 | ❌ 미구현 | 시간 초과 시 |
| 6인 플레이 확장 | ❌ 미구현 | 현재 4인 기준 |
| SFX / BGM | ❌ 미구현 | |
| 튜토리얼 | ❌ 미구현 | |
| IAP (코스메틱) | ❌ 미구현 | |
| AI 플레이어 | ❌ 미구현 | |
| 재접속/복구 시스템 | ❌ 미구현 | |
| 채팅/이모티콘 | ❌ 미구현 | |

### 17.2 로드맵

#### Phase 1: 핵심 완성 (v1.0 출시 목표)
- [ ] 찬스/커뮤니티 체스트 카드 시스템 구현
- [ ] 거래 시스템 완성 (UI + 서버 로직)
- [ ] 경매 시스템 완성 (UI + 서버 로직)
- [ ] 소득세/사치세 타일 효과 구현
- [ ] Free Parking 세금 풀 구현
- [ ] 파산 자산 처분 UI 완성
- [ ] 통합 HUD 액션 버튼 연결
- [ ] 총 게임 시간 제한 + 자산 기반 승리
- [ ] 6인 플레이 확장 (토큰 색상 + 로비)
- [ ] 재접속/복구 시스템 (120초 대기 + 자동 상태 복원)
- [ ] 빠른 이모티콘 시스템 (8종 + 쿨다운)
- [ ] 텍스트 채팅 (비속어 필터 포함)
- [ ] SFX 기본 효과음 추가
- [ ] BGM 추가
- [ ] 기본 튜토리얼 구현

#### Phase 2: 출시 후 업데이트
- [ ] IAP 코스메틱 (토큰 스킨, 보드 테마, 주사위 이펙트)
- [ ] 프리미엄 이모티콘 팩 (애니메이션 이모티콘, IAP)
- [ ] AI 플레이어 (기본 난이도)
- [ ] 커스텀 카드 확장팩
- [ ] 게임 통계/전적 시스템
- [ ] 친구 초대 / 소셜 기능
- [ ] AI 난이도 다단계 (쉬움/보통/어려움)

#### Phase 3: 장기 업데이트
- [ ] 시즌 이벤트 / 한정 테마
- [ ] 토너먼트/랭킹 시스템
- [ ] 커스텀 룰 설정 (하우스룰 ON/OFF)
- [ ] 호스트 마이그레이션 (호스트 이탈 시 자동 전환)
- [ ] 관전 모드

---

## 18. 용어 정리

| 용어 | 설명 |
|------|------|
| NGO | Netcode for GameObjects - Unity 멀티플레이 프레임워크 |
| Relay | Unity Relay - NAT 관통 중계 서버 |
| Lobby | Unity Lobby - 매칭/방 시스템 |
| FSM | Finite State Machine - 유한 상태 머신 |
| NetworkVariable | NGO 동기화 변수 (서버→클라이언트) |
| ServerRpc | 클라이언트→서버 원격 호출 |
| ClientRpc | 서버→클라이언트 원격 호출 |
| Awaitable | Unity 6 GC-free 비동기 처리 |
| CancellationToken | Awaitable과 세트로 사용하는 취소 토큰 |
| ScriptableObject | Unity 데이터 에셋 (인스턴스 불필요) |
| IAP | In-App Purchase (인앱 결제) |
| MCP | Model Context Protocol - AI ↔ Unity Editor 연동 |
