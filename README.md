# brawlstars-server

Backend for the recovered Brawl Stars WebGL client (`happydreamforever/brawlstars-client`), built on **.NET Core SDK 3.1.200** with no external NuGet dependencies (ASP.NET Core shared framework only).

## What it serves

| Surface | Path | Purpose |
|---|---|---|
| WebGL client hosting | `GET /` (static) | Serves the Unity WebGL build from `wwwroot/` (`index.html`, `Build/`, `StreamingAssets/`) |
| Chat socket | `WS /?chat=1&playerId=<id>` | The shipped client's WebSocket endpoint (same origin as the page) |
| Promo redemption | `POST /promo/redeem-promo` | `{promoCode, playerId, gameKey}` → `{success, reward, message, errorCode}` |
| Health | `GET /health` | Liveness probe |
| Admin stats | `GET /admin/stats` | Online count, message totals, promo stats (header `X-Admin-Key`) |
| Admin codes | `GET/POST /admin/codes` | List / add promo codes (header `X-Admin-Key`) |

## Chat protocol

Client → server (text frames, JSON):

```json
{"type":"join","playerName":"Shelly","cups":1234,"avatarId":0,"avatarBrawler":1,"lang":"en"}
{"type":"message","text":"gg"}
```

Server → client:

- Chat lines — the shipped flat shape the client parses with `JsonUtility` (`Game.Chat.ServerChatMessage`):

```json
{"id":"…","playerId":"…","playerName":"…","lang":"en","avatarId":0,"avatarBrawler":1,"cups":1234,"text":"gg","ts":1764000000000}
```

- `{"type":"online","count":N}` — presence, sent on every connect/disconnect
- `{"type":"history","messages":[ …last 50 chat lines… ]}` — sent right after `join`

Server-side features: global room, persisted history (last 100, `data/chat_history.json`, flushed every 10 s), join/leave system messages, rate limiting (default 5 msgs / 10 s per connection), message length clamp (500), server-side banned-word filter (`data/banned_words.txt`).

## Promo engine

Codes live in `data/promo_codes.json` (seeded on first run with one example per error path). Validation order:

1. `playerId` missing → `ERROR_PLAYER_ID_REQUIRED`
2. `promoCode` missing → `ERROR_PROMO_CODE_REQUIRED`
3. `gameKey` mismatch → `ERROR_UNKNOWN`
4. Unknown code → `ERROR_INVALID_PROMO_CODE`
5. `active:false` → `ERROR_PROMO_NOT_ACTIVE`
6. Before `startUtc` → `ERROR_PROMO_NOT_STARTED`
7. After `endUtc` → `ERROR_PROMO_EXPIRED`
8. `maxRedemptions` reached → `ERROR_PROMO_LIMIT_REACHED`
9. `perPlayerOnce` and already used → `ERROR_ALREADY_USED`
10. Otherwise `{"success":true,"reward":{"coins":…,"crystals":…,"unlockedAvatars":[…]}}`

Redemptions persist to `data/promo_redemptions.json`.

## Run

```sh
dotnet run --project src/BrawlServer --urls http://0.0.0.0:8187
```

Configuration (`appsettings.json` / `BRAWL__*` env): `Wwwroot`, `DataDir`, `AdminKey`, `GameKey`, `Chat:*`.

Deploy the client build into `wwwroot/` (contents of the Unity WebGL build output).

### .NET Core 3.1 on modern Linux

The 3.1 runtime needs OpenSSL 1.1 (not in Ubuntu ≥ 22.04) and an ICU version it recognizes. Run it with:

```sh
export LD_LIBRARY_PATH=/path/to/libssl1.1/usr/lib/x86_64-linux-gnu:$LD_LIBRARY_PATH
export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
```

(The launcher script `dotnet31` used during development sets both.)
