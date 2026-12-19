![](https://progress-bar.xyz/82?width=100&title=Progress:)

### [![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)

### ![ja](https://flagcdn.com/20x15/jp.png) [日本語](README.md)

# OpenVerse

An emulation server project for Shadowverse (Steam version), whose service ended 2026-07-01 11:00.
It keeps deck editing, CP battles, and room matches playable after shutdown.

## What it does

Run your own server and get:
- Deck editing
- All cards free
- CP battles
- Room match

Everything else is out of scope for now, for example:
- Puzzle
- Ranked
- Gacha
- Payments

## Progress

Room match is mostly done and playable, but some effects still desync, and that sync is what I'm fixing now. Phase-by-phase breakdown in the [roadmap](docs/en/roadmap.md).

![](https://progress-bar.xyz/82?width=500&title=Progress:)

- [x] Project design
- [x] Client analysis (crypto, wire format, endpoints)
- [x] Home and other UI
- [x] All cards, voices, sleeves unlocked
- [x] Deck editing
- [x] vs CP
- [x] Room match

## How it works

OpenVerse stands in for the servers the Steam client talked to over HTTP and Socket.IO:
- API server (HTTP): login, card master, deck info, room match
- Battle server (Socket.IO): online battle
- CDN (`/dl/` on the API server): game assets

API requests and responses are JSON wrapped with MessagePack and encrypted with AES. The wire format is in [protocol.md](docs/en/protocol.md), the server layout in [server-design.md](docs/en/server-design.md), battle sync in [desync.md](docs/en/desync.md) and the Unlimited unlock in [unlock.md](docs/en/unlock.md).
To point the client at your own server, rewrite the host in `hosts` and use a self-signed local certificate (the launcher does both).

## Architecture

Runs on Windows and Linux.

- `src/OpenVerse.Common`: shared crypto, wire codec, types
- `src/OpenVerse.Api`: HTTP API server
- `src/OpenVerse.Battle`: Socket.IO battle server
- `src/OpenVerse.Engine`, `src/OpenVerse.EngineHost`, `src/OpenVerse.UnityShim`: run the client's battle engine on the server

## Running

For owners of the Steam client, on Windows. You need card_master from your own client (played before the end of service).

1. Download `OpenVerse.zip` from [Releases](https://github.com/Atamol/OpenVerse/releases) and extract it
2. Run `openverse-setup.exe` and set up before connecting to OpenVerse (the first time, and again after each update if you host)
3. Run `openverse-launcher.exe`, grant admin, and it starts the server (every time)
4. Shadowverse starts by itself (closing the game restores hosts)

Game data is not bundled, so step 2 produces it from your own client. To build it yourself, prepare the files listed in [server-design.md](docs/en/server-design.md#distribution) and run `build-release.ps1`, which puts everything in `release/`.

## Legal

- This project is unofficial and unaffiliated with Cygames.
- Obtain your own legally acquired copy of the client.
- OpenVerse ships only original server source and protocol notes derived from observed traffic. It contains no decompiled client code and no game assets.

## License

TBD
