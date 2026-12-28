### ![ja](https://flagcdn.com/20x15/jp.png) [日本語版](../server-design.md)

# OpenVerse server design

## Layout

| Server | Implementation | Role |
| --- | --- | --- |
| API | C# (ASP.NET Core / Kestrel) | login, card master, decks, room management |
| Battle | C# (custom Socket.IO) | PvP traffic |
| CDN | `/dl/` on the API server | asset delivery |
| DB | SQLite | decks, deck codes, the Unlimited unlock state |

- All three run in one process (`OpenVerse.Api`) and share one port
- The battle server is only used for PvP. In CP battles, the client handles the battle and the AI

## API server

`Program.cs` routes each request to a handler.

| Handler | Role |
| --- | --- |
| `DeckHandler` | deck editing, the top tournament decks page, starter decks |
| `PracticeHandler` | CP battle opponents and decks, replies to start and finish (results are not saved) |
| `RoomHandler` | room management |
| `DeckCodeHandler` | creating and reading deck codes |
| `GuildHandler` | guild screen responses and the [Unlimited unlock](unlock.md) switch |

Responses like `load/index` (the player's data read at login) are prepared JSON with the owned cards, sleeves and background ids filled in. Every card counts as owned, including the special ones that normally can't go into a deck (card set 90000). Otherwise those would be dropped from shared decks.

The card master (`card_master`, the base data of every card) only has text ids for card names and abilities. The text itself is in the client's text data.

### Checking the room count

Before it creates a room, `RoomHandler` checks that the battle server has space and refuses when there is none. How the limit is decided is in [desync.md](desync.md#room-limit).

### Players and decks

Decks are saved under the value the client sends in the `UDID` header. A joining player's decks are saved on their own PC, and the launcher passes them to the host and back through these endpoints:

| Endpoint | Meaning |
| --- | --- |
| `GET /openverse/version` | the host's version |
| `POST /openverse/name` | sends the player's name to the host |
| `POST /openverse/decks` | sends the player's decks to the host, replacing the ones it has for that player |
| `POST /openverse/decks/changes` | sends the player's decks to the host, which only saves missing and newer ones |
| `GET /openverse/decks` | reads the decks the host has, deleted ones included |

The deck endpoints need the `UDID` header. Before starting the game, the launcher merges the host's decks into the ones on this PC, then sends the merged decks to the host. It merges the host's decks again every ten seconds while the game runs and once more after it closes. Decks saved in the deck builder during that time go to the host through `/openverse/decks/changes`.

Each PC numbers its decks itself, so the same deck can have a different number (`deck_no`) on another one. Decks are matched by the time they were created, and when two versions differ, the one changed last stays.

### Language

The client sends its display language in the HTTP header `LANGUAGE`, but the server doesn't read it and returns the same response for every language. The guild screen's state and the starter deck names are in both Japanese and English. The names and introductions of the top tournament decks are in English.

## Network

The launcher copies the game installed from Steam, changes the addresses in the copy's `Assembly-CSharp.dll` as below, and starts the copy. The original game and the Windows settings are not changed, so no admin rights are needed.

| Original address | Changed to |
| --- | --- |
| `https://utoongaize.shadowverse.jp/shadowverse/` (API) | `http://<host>/shadowverse/` |
| `https://shadowverse-portal.com/api/v1/game_api/` (deck codes) | `http://<host>/api/v1/game_api/` |
| `https://shadowverse.akamaized.net/` (CDN) | `http://<asset server>/` |
| `wss://` (matches) | `ws://` |

Besides the addresses, two things work differently in the copy (`ClientPatch`):

- card lists, such as the one in the deck editor, leave out special cards even though they are owned
- with Unlimited unlock on, the deck editor lists cards of every class ([unlock.md](unlock.md#cards-of-every-class))

The battle server's address is the one the client used to reach the API. API bodies are still encrypted with AES, but the HTTP and WebSocket connections themselves are not.

To join, enter the host's address in the launcher. There are two ways to reach the host:

- VPN: no port forwarding needed
- direct connection: the host forwards TCP port 3001

### Where assets come from

Assets (images, audio and so on) are served from the files the game saved on each PC. A client that gets another language's asset list deletes its own files. To avoid that, a joining player's PC that has asset lists runs its own asset-only server and gets only missing files from the host.

## Battle engine

The battle server passes the messages it gets to the other client. The values the official server added (costs, condition answers and so on) are not in those messages, so the client's battle engine runs on the server and replays the match to work them out. The details are in [desync.md](desync.md).

The environment variable `OPENVERSE_ENGINE_ROLE` sets how the engine is used.

| Value | Behavior |
| --- | --- |
| `Observe` | replays the match and logs it. The only values passed on from it are ids of cards that can't be worked out from the messages |
| `AdviseCost` | `Observe`, plus fills in costs, stats, Spellboost counts, abilities given to a card and so on |
| `AnswerBlanks` (default) | `AdviseCost`, plus fills in condition answers |

On anything but `AnswerBlanks`, some conditions that ask for a number go unanswered and those abilities don't trigger on the other client.

## Where data is kept

Data is kept in `%LOCALAPPDATA%\OpenVerse`. The Linux package uses `/var/lib/openverse`, and removing it with `apt purge` deletes that folder too.

| Name | Contents |
| --- | --- |
| `openverse.db` | decks, the state of the Unlimited unlock |
| `deckcodes.db` | deck codes |
| `card_master_full.csv.gz` | card master |
| `engine` | engine DLLs, the lists of cards that effects pick from |
| `client` | the copy of the game |
| `decker` | card names and other tables for the deck builder |
| `log` | logs |
| `settings.json`, `decker.json` | the settings of the launcher and the deck builder |

The card master and the contents of `engine` and `decker` are not in the release. They are taken from the game on each PC at start. Only the list of the assets to serve (`openverse-bundles.csv`) is kept in the game's data folder.

When there is no `openverse.db` on Windows, the one in the folder that 0.3.0 to 0.4.0 used (`%USERPROFILE%\AppData\LocalLow\Cygames\Shadowverse`) is copied.

With "Move decks from an older version (0.4.0 or earlier)" ticked in the installer, the launcher (`OpenVerse.exe --move-decks`) adds them to `openverse.db`. The default folder is that of an older version Windows remembers starting, if it has decks in it, and otherwise the game's data folder.

| File | When a deck with the same creation time is already there |
| --- | --- |
| `openverse.db` and `server\openverse.db` in the chosen folder | not added |
| `decks.json` in the chosen folder (decks made while joining a host) | both stay if they differ |
| `openverse.db` in the game's data folder (decks changed there after the last import) | both stay if they differ |

Decks changed or deleted in this version stay as they are. The files get `.old` added to their names, except the one in the game's data folder.

## Settings

These are the main environment variables of the server that don't affect matches. The ones that do are in [desync.md](desync.md#settings).

| Variable | Default | Meaning |
| --- | --- | --- |
| `OPENVERSE_PORT` | none | port number. The launcher sets the first free one from 3001 up, and `openverse_amd64.deb` sets 3001 |
| `OPENVERSE_DATA` | `%LOCALAPPDATA%\OpenVerse` | where the data above is kept |
| `OPENVERSE_DECK_DB` | `openverse.db` above | where decks are kept |
| `OPENVERSE_BUNDLE_DIR` | the game's data folder | where assets are served from |
| `OPENVERSE_ASSETS_ONLY` | none | `1` serves assets to this PC only and runs nothing else |
| `OPENVERSE_ASSET_FALLBACK` | none | where to get assets this PC lacks (`http://host:port`) |
| `OPENVERSE_NAME` | the Steam name | the host player's name |
| `OPENVERSE_NODE_URL` | none | the battle server's address (`host:port`), for a tunnel where it differs from the API's |

With the Linux package, the `openverse` command changes these settings. It keeps them in `/etc/default/openverse` and restarts a running server so that they apply.

| Setting | Variable | Default | Value |
| --- | --- | --- | --- |
| `port` | `OPENVERSE_PORT` | `3001` | 1024 to 65535 |
| `rooms` | `OPENVERSE_ENGINE_PAIRS` | `auto` | the most rooms in use at once (1 to 1000). If the free memory allows fewer, that is the limit. With `auto`, only the free memory sets the limit |
| `battle-address` | `OPENVERSE_NODE_URL` | `none` | `host:port` |
| `log-frames` | `OPENVERSE_LOG_FRAMES` | `off` | `on` keeps every message of a battle in the log |

For any other variable, add a line `VARIABLE=value` to `/etc/default/openverse` and run `sudo openverse restart`. The service can only write to `/var/lib/openverse`, so `OPENVERSE_DATA` and `OPENVERSE_DECK_DB` have to stay as they are.

`openverse status` reads the start time, the rooms in use and their limit, the memory taken and whether the engine runs from `GET /openverse/status`. That endpoint only accepts requests sent to `127.0.0.1` from the same machine.

## Distribution

| File | Contents |
| --- | --- |
| `OpenVerse-Setup.exe` | the Windows installer. Installs the launcher (`OpenVerse.exe`), the server (`OpenVerse.Api.exe`) and the deck builder (`openverse-decker.exe`) in the user's folder |
| `openverse_amd64.deb` | a package for Debian and Ubuntu. Installs the server and the `openverse` command in `/usr/lib/openverse` and runs the server as a systemd service (`openverse.service`) |

To update, run the newer `OpenVerse-Setup.exe` on Windows, or use `sudo openverse update` on Linux. It downloads the newest `openverse_amd64.deb` published on GitHub, checks its hash and installs it. `sudo openverse update ./openverse_amd64.deb` takes a file you have instead. On Windows, decks and settings stay after uninstalling.

Both files hold the licenses of the bundled libraries in a `licenses` folder.

A Linux server uses data from a PC that has the game. Press "Host a game" once on Windows so that the game starts, then copy `card_master_full.csv.gz` and the `engine` folder from `%LOCALAPPDATA%\OpenVerse` to the server. Import them into `/var/lib/openverse` with `sudo openverse import THAT_FOLDER`.

`build-release.ps1` builds both files on Windows. It needs the .NET 10 SDK, PowerShell 7 or later and the client's engine DLLs. Copy the DLLs to `src/OpenVerse.Engine/lib/` from `%LOCALAPPDATA%\OpenVerse\engine` on a PC where the game has started once (the `framework` and `tables` folders aren't needed).
