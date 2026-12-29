# Server design and building

![ja](https://flagcdn.com/20x15/jp.png) [日本語](../server-design.md)

`OpenVerse.Api` handles the API, battles (Socket.IO) and asset delivery (`/dl/`) in one process and on one port.

| Folder | Contents |
| --- | --- |
| `src/OpenVerse.Common` | shared code (crypto, decks, card master, game patches, etc.) |
| `src/OpenVerse.Api` | API server |
| `src/OpenVerse.Battle` | battle server |
| `src/OpenVerse.Engine` | loads and manages the battle engine |
| `src/OpenVerse.EngineHost` | code that calls the client's battle engine (.NET Framework 4.8) |
| `src/OpenVerse.UnityShim` | replacement for `UnityEngine.CoreModule.dll` |
| `tools/OpenVerse.Launcher` | launcher (Windows) |
| `tools/OpenVerse.Decker` | deck builder (Windows) |
| `tools/OpenVerse.Command` | the `openverse` command (Linux) |

## Patched game URLs

The launcher copies the Steam game, patches the URLs in the copy's `Assembly-CSharp.dll` and starts it.

| Original | Patched |
| --- | --- |
| `https://utoongaize.shadowverse.jp/shadowverse/` (API) | `http://<host>/shadowverse/` |
| `https://shadowverse-portal.com/api/v1/game_api/` (deck codes) | `http://<host>/api/v1/game_api/` |
| `https://shadowverse.akamaized.net/` (CDN) | `http://<asset source>/` |
| `wss://` (battles) | `ws://` |

## Asset delivery

The client deletes its saved assets if it receives an asset list for another language. To avoid this, the launcher also runs an asset-only server on a joining player's PC and gets only missing files from the host (a PC without an asset list gets everything from the host).

## Deck sync

A joining player's decks are stored on their own PC, and the launcher syncs them with the host (`DeckSync`). Players are identified by the `UDID` header.

- before the game starts: merges the changes on the host into the local decks, then replaces the decks on the host with the result (so changes that couldn't be merged last time because of a dropped connection aren't lost)
- while the game is running: both sides merge each other's changes every 10 seconds and right after a save in the deck builder
- after the game closes: merges the changes on the host into the local decks

`deck_no` differs between PCs, so decks are identified by creation time. The latest change wins, separately for the contents and the order (`DeckStore.Merge`).

## Deck codes and share URLs

Deck codes older than 30 days are deleted when the server starts. The deck builder registers its codes on the last joined host and locally.

A share URL uses the same format as the game's QR codes. It contains the deck itself, so it works on any host.

```
https://shadowverse-portal.com/deck/1.<class>.<card>.<card>...?lang=en
```

Classes are 1 to 8 (Forestcraft, Swordcraft, Runecraft, Dragoncraft, Shadowcraft, Bloodcraft, Havencraft, Portalcraft in that order). Each card is its card id as a five-digit base 64 number (`0` to `9`, `A` to `Z`, `a` to `z`, `-`, `_` in that order).

## OpenVerse-specific endpoints

| Endpoint | Description |
| --- | --- |
| `GET /openverse/version` | returns the version |
| `GET /openverse/status` | returns the number of rooms, memory usage and so on. Only responds to requests to `127.0.0.1` |
| `POST /openverse/name` | sets the player's name |
| `GET /openverse/decks` | returns the player's decks, including deleted ones |
| `POST /openverse/decks` | replaces the player's decks with those in the request |
| `POST /openverse/decks/changes` | merges only newer changes from the request |
| `POST /openverse/deckcode` | returns a deck code for `clan`, `deck_format` and `cardID`, or the deck for a `deck_code` |

The deck endpoints require the `UDID` header.

For `POST /openverse/deckcode`, `clan` uses the same numbers as the classes in a [share URL](#deck-codes-and-share-urls). Set `deck_format` to `1` (the numbers differ from `deck_format` in the [deck API](protocol.md#deck-api), and it isn't used when a deck is loaded).

## Data location

`%LOCALAPPDATA%\OpenVerse` on Windows and `/var/lib/openverse` with the Linux package. Uninstalling keeps decks and settings, but `apt purge` on Linux deletes everything.

| Name | Contents |
| --- | --- |
| `openverse.db` | decks, the Unlimited unlock state |
| `deckcodes.db` | deck codes |
| `card_master_full.csv.gz` | card master (built from the game's data) |
| `engine` | battle engine DLLs (copied from the game) |
| `client` | copy of the game |
| `decker` | card names and other data for the deck builder |

## Settings

Settings are environment variables. With the Linux package, those with a setting name can be changed with `sudo openverse config NAME VALUE` (`default` resets it). Set the others in `/etc/default/openverse` and run `sudo openverse restart`.

| Variable | Setting name | Default | Description |
| --- | --- | --- | --- |
| `OPENVERSE_PORT` | `port` | `3001` | port number |
| `OPENVERSE_ENGINE_PAIRS` | `rooms` | `auto` | [room limit](#room-limit). With `auto`, it depends only on the free memory |
| `OPENVERSE_NODE_URL` | `battle-address` | `none` | `host:port` of the battle server if it differs from the API's (behind a tunnel, for example) |
| `OPENVERSE_LOG_FRAMES` | `log-frames` | `off` | `on` logs every battle message |
| `OPENVERSE_DATA` | | the folder above | data folder (can't be changed with the Linux package) |
| `OPENVERSE_BUNDLE_DIR` | | the game's data folder | folder with the assets to serve |
| `OPENVERSE_ASSET_FALLBACK` | | | source for assets missing locally (`http://host:port`) |
| `OPENVERSE_ENGINE_ROLE` | | `AnswerBlanks` | values the [mirrors](desync.md#replaying-the-match-on-the-server-mirrors) fill in. `Observe`: only card ids, `AdviseCost`: also costs, stats and so on, `AnswerBlanks`: also ability conditions |
| `OPENVERSE_SPIN` | | `0` | `1` sends [`spin`](desync.md#random-numbers-consumed) |
| `OPENVERSE_DESYNC` | | `warn` | `stop` ends a match as no contest when the boards differ twice in a row |
| `OPENVERSE_PEER_TIMEOUT` | | `0` | `1` treats a client that hasn't responded for 45 seconds as disconnected and ends the match |

### Room limit

The limit depends on the free memory, at 250 MB per room for the [mirrors](desync.md#replaying-the-match-on-the-server-mirrors) (1 GB is reserved for other uses). At the limit, creating a room returns result code `1754`.

Allocated memory is reused for the next match and isn't freed until the server exits.

## Building

Run `build-release.ps1` on Windows to build `OpenVerse-Setup.exe` and `openverse_amd64.deb`.

Requirements:

- .NET 10 SDK
- PowerShell 7 or later
- the battle engine DLLs: start the game with "Host a game", then copy the DLLs in `%LOCALAPPDATA%\OpenVerse\engine` to `src/OpenVerse.Engine/lib/`

To run `OpenVerse.Api` directly, set `OPENVERSE_PORT`. Without it, the server doesn't generate the card master or start the battle engine.
