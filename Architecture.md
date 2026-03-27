# 3D Monopoly — Architecture Document

## Project Overview

A 3D Android Mobile Exclusive Multiplayer Monopoly board game built with:

- **Unity 6** (LTS)
- **URP** (Universal Render Pipeline) — mobile-optimized rendering
- **NGO** (Netcode for GameObjects) — real-time multiplayer networking
- **Original Monopoly Rules** — Properties, Trading, Auction, Bankruptcy
- **Mobile Touch Input** — all interactions are touch-based

---

## 1. Folder Structure

```
Assets/
├── Scripts/
│   ├── Core/                        # Central game orchestration
│   │   ├── GameManager.cs           # Top-level game loop, turn sequencing
│   │   ├── GameStateMachine.cs      # FSM controlling game phases
│   │   └── TurnManager.cs          # Per-turn logic, timer, action queue
│   │
│   ├── Network/                     # Multiplayer connectivity
│   │   ├── MonopolyNetworkManager.cs # NGO session lifecycle (host/client/relay)
│   │   ├── ConnectionUI.cs          # Lobby UI, join/host buttons
│   │   └── NetworkEvents.cs         # Custom network event definitions
│   │
│   ├── Player/                      # Player representation & input
│   │   ├── PlayerToken.cs           # Networked token on the board
│   │   ├── MobileInputHandler.cs    # Touch raycasting, tap/swipe/hold
│   │   ├── PlayerMovement.cs        # Animated movement along board path
│   │   └── PlayerData.cs            # Synced wallet, owned properties, jail state
│   │
│   ├── Board/                       # Board state & components
│   │   ├── BoardManager.cs          # Tile registry, board layout data
│   │   ├── DiceController.cs        # Networked dice roll + 3D animation
│   │   ├── TileBase.cs              # Abstract tile with landing logic
│   │   ├── PropertyTile.cs          # Buyable property tile
│   │   ├── PropertyData.cs          # ScriptableObject: name, color group, costs
│   │   ├── TradeManager.cs          # Trade offer/accept/reject flow
│   │   └── AuctionManager.cs        # Timed auction when property is declined
│   │
│   └── UI/                          # Mobile-optimized interface
│       ├── HUDController.cs         # Persistent top/bottom HUD bars
│       ├── PropertyPopup.cs         # Buy/auction/mortgage popup
│       ├── TradePopup.cs            # Trade proposal screen
│       └── BankruptcyPopup.cs       # Bankruptcy resolution screen
│
├── ScriptableObjects/               # Data assets (property cards, board config)
├── Prefabs/                         # Networked prefabs (tokens, dice, tiles)
├── Scenes/
│   ├── MainMenu.unity
│   ├── Lobby.unity
│   └── GameBoard.unity
├── Materials/
├── Textures/
├── Models/
├── Animations/
└── Settings/                        # URP asset, quality settings
```

---

## 2. Network Flow Design

### 2.1 Connection Model (NGO on Mobile)

```
┌──────────────────────────────────────────────────────────┐
│                    NETWORK TOPOLOGY                       │
│                                                          │
│   Player A (Host)          Player B–D (Clients)          │
│   ┌──────────────┐        ┌──────────────┐               │
│   │ Unity NGO    │◄──────►│ Unity NGO    │               │
│   │ Host Server  │  Relay │ Client       │               │
│   └──────┬───────┘  Link  └──────┬───────┘               │
│          │                       │                        │
│          ▼                       ▼                        │
│   ┌──────────────┐        ┌──────────────┐               │
│   │ Game Logic   │        │ Game Logic   │               │
│   │ (Authority)  │        │ (Prediction) │               │
│   └──────────────┘        └──────────────┘               │
│                                                          │
│   Transport: Unity Transport (UDP)                       │
│   Relay: Unity Relay Service (NAT punch-through)         │
│   Discovery: Unity Lobby Service (join codes)            │
└──────────────────────────────────────────────────────────┘
```

**Why Host/Client (not dedicated server):**
- Mobile games benefit from low-latency peer hosting.
- One player acts as Host (server + client); others connect as Clients.
- Unity Relay handles NAT traversal so mobile devices behind carrier-grade NAT can connect.

### 2.2 Connection Lifecycle

```
1. HOST FLOW
   MainMenu → "Create Game" → Allocate Relay → Start Host → Show Join Code → Lobby

2. CLIENT FLOW
   MainMenu → "Join Game" → Enter Join Code → Connect via Relay → Lobby

3. GAME START
   Host validates all players ready → LoadScene("GameBoard") network-synced
   → GameManager.OnNetworkSpawn() initializes game state on Host
   → Clients receive initial NetworkVariable sync
```

### 2.3 Network Authority Rules

| System               | Authority    | Sync Mechanism                    |
|----------------------|--------------|-----------------------------------|
| Turn Order           | Host         | NetworkVariable<int>              |
| Dice Roll Result     | Host         | ClientRpc (broadcast result)      |
| Player Position      | Host         | NetworkVariable<int> (tile index) |
| Player Money         | Host         | NetworkVariable<int>              |
| Property Ownership   | Host         | NetworkList<PropertyState>        |
| Trade Offers         | Initiator→Host | ServerRpc → ClientRpc           |
| Auction Bids         | Bidder→Host  | ServerRpc → ClientRpc             |
| Bankruptcy           | Host         | ServerRpc triggers, Host resolves |

### 2.4 Mobile-Specific Network Considerations

- **Session Persistence:** Handle app backgrounding (Android `OnApplicationPause`). Grace period before disconnect.
- **Bandwidth:** Monopoly is low-bandwidth turn-based; sync only on state changes, not per-frame.
- **Reconnection:** Store session tokens to allow mid-game rejoin via Relay allocation ID.
- **Timeout:** Configurable turn timer (default 60s) to prevent AFK stalling on mobile.

---

## 3. Core System Interaction

### 3.1 Game State Machine

```
                    ┌─────────────────┐
                    │  LOBBY_WAITING   │
                    └────────┬────────┘
                             │ All players ready
                             ▼
                    ┌─────────────────┐
            ┌──────│  TURN_START      │◄──────────────────────┐
            │      └────────┬────────┘                        │
            │               │ Current player prompted         │
            │               ▼                                 │
            │      ┌─────────────────┐                        │
            │      │  ROLL_DICE      │                        │
            │      └────────┬────────┘                        │
            │               │ Dice result resolved            │
            │               ▼                                 │
            │      ┌─────────────────┐                        │
            │      │  MOVE_TOKEN     │                        │
            │      └────────┬────────┘                        │
            │               │ Token arrives at tile           │
            │               ▼                                 │
            │      ┌─────────────────┐                        │
            │      │  TILE_ACTION    │──► Buy / Pay Rent /    │
            │      │                 │    Draw Card / Jail /   │
            │      └────────┬────────┘    Tax / Free Parking  │
            │               │                                 │
            │               ▼                                 │
            │      ┌─────────────────┐                        │
            │      │  POST_TURN      │──► Trade / Mortgage /  │
            │      │                 │    Build Houses         │
            │      └────────┬────────┘                        │
            │               │                                 │
            │               ▼                                 │
            │      ┌─────────────────┐     No                 │
            │      │  CHECK_BANKRUPT │──────────────────────►──┘
            │      └────────┬────────┘
            │               │ Yes
            │               ▼
            │      ┌─────────────────┐
            │      │  BANKRUPTCY     │──► Resolve assets
            │      └────────┬────────┘
            │               │
            │               ▼
            │      ┌─────────────────┐
            └─────►│  GAME_OVER      │  (1 player remaining)
                   └─────────────────┘
```

### 3.2 Mobile Touch Input Flow

```
Touch Event (Screen)
    │
    ▼
MobileInputHandler
    ├── Raycast against 3D board
    │     ├── Hit Tile → Select / Inspect property
    │     └── Hit Token → Show player info
    ├── Tap "Roll Dice" button (UI) → DiceController.RequestRoll()
    ├── Swipe → Camera orbit around board
    └── Long Press → Context menu (trade, mortgage, build)
```

**Input Mapping:**

| Gesture       | Action                          | Context              |
|---------------|---------------------------------|----------------------|
| Tap           | Select tile / Confirm action    | Always               |
| Double Tap    | Zoom to tile                    | Board view           |
| Swipe         | Orbit camera                    | Board view           |
| Pinch         | Zoom in/out                     | Board view           |
| Long Press    | Open context menu               | On owned property    |
| Drag          | Scroll lists / Move trade items | UI panels            |

### 3.3 Dice System

```
Player Tap "Roll" ──► [ServerRpc] RequestDiceRoll()
                            │
                      Host validates (correct turn?)
                            │
                      Host generates random result (1-6, 1-6)
                            │
                      [ClientRpc] BroadcastDiceResult(die1, die2)
                            │
                      All clients play 3D dice animation → land on result
                            │
                      Doubles? ──► Yes: roll again (3x = jail)
                                   No: proceed to MOVE_TOKEN
```

### 3.4 Token Movement

```
DiceResult(total) ──► PlayerMovement.MoveSteps(total)
                            │
                      Animate token tile-by-tile along board path
                            │
                      Pass GO? ──► Collect $200 (Host updates wallet)
                            │
                      Arrive at destination tile
                            │
                      TileBase.OnPlayerLanded(playerData)
                            │
                      Tile-specific logic dispatched by type
```

### 3.5 Property Management

```
Player lands on unowned property
    │
    ├── BUY: Player can afford → Host transfers funds, assigns ownership
    │
    └── DECLINE / Can't afford → AUCTION begins
         │
         AuctionManager.StartAuction(propertyData)
              │
              All non-bankrupt players can bid
              │
              Timer-based rounds, highest bidder wins
              │
              Host resolves: transfer funds + assign ownership

Property Actions (during POST_TURN):
    ├── Build House/Hotel (if full color group owned, sequential build rule)
    ├── Mortgage (receive half value, no rent collection)
    ├── Unmortgage (pay half value + 10%)
    └── Trade (offer to another player)
```

### 3.6 Trading System

```
Initiator selects "Trade" → picks target player
    │
    ▼
TradePopup opens on both screens
    │
    Initiator adds: properties, cash, Get Out of Jail cards
    Target sees offer in real-time (synced via NetworkVariable)
    │
    Target: Accept / Reject / Counter-offer
    │
    ├── Accept → [ServerRpc] Host validates & executes swap
    ├── Reject → Trade cancelled
    └── Counter → Roles swap, repeat
```

### 3.7 Bankruptcy Flow

```
Player owes more than liquid assets
    │
    ▼
BANKRUPTCY state entered
    │
    Player may sell houses, mortgage properties, trade
    │
    ├── Can now pay debt → Resume game
    │
    └── Cannot pay → Player eliminated
         │
         ├── Owed to Bank → All assets returned to Bank, properties auctioned
         └── Owed to Player → All assets transferred to creditor
```

---

## 4. Key Architecture Decisions

| Decision | Rationale |
|----------|-----------|
| **Host-authoritative** | Prevents cheating; Host validates all state changes |
| **Unity Relay** | Required for mobile NAT traversal; no public IPs on phones |
| **Turn-based sync** | Only sync on events, not per-frame — saves battery and bandwidth |
| **ScriptableObjects for property data** | Designers can tweak values without touching code |
| **State Machine pattern** | Clean phase transitions; easy to add/modify game phases |
| **URP + mobile quality tiers** | Auto-scale quality for low-end Android devices |

---

## 5. Scene Breakdown

| Scene       | Purpose                                                    |
|-------------|------------------------------------------------------------|
| MainMenu    | Title screen, settings, play button                        |
| Lobby       | Host/Join UI, player list, ready check, token selection    |
| GameBoard   | The actual 3D board, all gameplay                          |

---

## 6. Dependencies

| Package                         | Purpose                           |
|---------------------------------|-----------------------------------|
| com.unity.netcode.gameobjects   | NGO multiplayer framework         |
| com.unity.services.relay        | NAT traversal for mobile          |
| com.unity.services.lobby        | Session discovery via join codes   |
| com.unity.services.authentication | Anonymous auth for UGS          |
| com.unity.inputsystem           | Enhanced touch / gesture support  |
| com.unity.render-pipelines.universal | URP for mobile rendering     |
