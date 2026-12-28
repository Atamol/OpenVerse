![](https://progress-bar.xyz/82?width=100&title=Progress:)

### [![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)

### ![ja](https://flagcdn.com/20x15/jp.png) [日本語](README.md)

# OpenVerse

An emulation server project for Shadowverse (Steam version), whose service ended 2026-07-01 11:00.
With it, you can still edit decks and play CP battles and room matches.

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
The launcher copies the Steam game, points only the copy at your own server, and starts it. The original game and the Windows settings are not changed.

## Architecture

The server runs on Windows and Linux. The launcher and the deck builder run on Windows.

- `src/OpenVerse.Common`: shared crypto, wire codec, types
- `src/OpenVerse.Api`: HTTP API server
- `src/OpenVerse.Battle`: Socket.IO battle server
- `src/OpenVerse.Engine`, `src/OpenVerse.EngineHost`, `src/OpenVerse.UnityShim`: run the client's battle engine on the server
- `tools/OpenVerse.Launcher`: launcher
- `tools/OpenVerse.Decker`: deck builder
- `tools/OpenVerse.Command`: the `openverse` command that runs a Linux server
- `installer`: the Windows installer and the Linux package

## Running

You need a Windows PC where the Steam game was played before the service ended and its data is still there. Switching the game's language in Steam deletes that data.

1. Download `OpenVerse-Setup.exe` from [Releases](https://github.com/Atamol/OpenVerse/releases) and run it to install
2. Start OpenVerse and press one of the two buttons, and the game starts
   - "Host a game": to edit decks, play CP battles or host a room match
   - "Join a host": to join a room match, with the address you got from the host

Neither installing nor playing needs admin rights. The installer isn't signed, so if Windows shows a warning, choose "More info" and then "Run anyway".

When a new version is out, OpenVerse shows a notice. Press "Update" there or run the new `OpenVerse-Setup.exe`.

### Playing with others

The host and everyone who joins need 0.5.0 or later. Use a VPN, or have the router forward TCP port 3001 to the host's PC.

With a VPN, give the others an address from the list in the OpenVerse window, which shows up once the game is started. With port forwarding, give them the router's global IP address.

On the host's PC, choose to allow OpenVerse when the Windows firewall asks at the first start of the game (this takes admin rights). If you canceled it, you can allow it later in the Windows firewall settings.

### Where decks are saved

Decks are saved on your own PC in `%LOCALAPPDATA%\OpenVerse`, also the ones you edit while playing on somebody else's host. Uninstalling the game makes them unusable.

To move decks from an older version (0.4.0 or earlier), tick "Move decks from an older version (0.4.0 or earlier)" in the installer. If OpenVerse is already installed, run `OpenVerse-Setup.exe` again. The folder with the decks is filled in for you. If some decks are missing afterwards, choose the one with `openverse-launcher.exe`. Decks you made as a host in 0.3.0 to 0.4.0 carry over without this.

### Deck builder

Open it from "OpenVerse Deck Builder" in the start menu or in the OpenVerse window. It edits decks without limits on class or copies of a card, and sets their leader skin. Hold Ctrl and turn the mouse wheel to change the size of the cards. Decks you save while the game is open are in it once you open its deck list or the room again.

"Tournament Decks" above the deck list shows the top decks of past tournaments by season and class. Copy one to edit it as your own deck.

It also copies decks, and creates and reads deck codes. A deck code only works while playing on the host it was created with. The URL shown next to it can be read in the deck builder by anyone, whichever host they play on.

### Hosting on Linux

On Debian and Ubuntu, `openverse_amd64.deb` from [Releases](https://github.com/Atamol/OpenVerse/releases) runs just the server. It doesn't need the game there, only data made from it. First press "Host a game" once on Windows so that the game starts, then copy `card_master_full.csv.gz` and the `engine` folder from `%LOCALAPPDATA%\OpenVerse` into one folder on the server.

```sh
sudo apt install ./openverse_amd64.deb
sudo openverse import THAT_FOLDER
sudo openverse start
```

Give the others the server's address. If there is a firewall, open TCP port 3001.

Use the `openverse` command to control the server.

| Command | What it does |
| --- | --- |
| `openverse status` | shows whether it runs, how many rooms are in use and how much memory it takes |
| `sudo openverse start`, `stop`, `restart` | after `start` it also comes back when the machine reboots |
| `sudo openverse update` | installs the newest version, or a file you have: `sudo openverse update ./openverse_amd64.deb` |
| `openverse config` | lists the settings |
| `sudo openverse config port 3005` | changes a setting right away. The value `default` resets it |
| `sudo openverse log -f` | follows the log |

When rooms are in use, the command asks for confirmation before anything that would disconnect the players. The settings are listed in [server-design.md](docs/en/server-design.md#settings).

To build it yourself, prepare the files listed in [server-design.md](docs/en/server-design.md#distribution) and run `build-release.ps1`.

## Legal

- This project is unofficial and unaffiliated with Cygames.
- Obtain your own legally acquired copy of the client.
- OpenVerse ships the programs and source code written for this project, the protocol notes, and the lists it needs to run (tournament decks, asset names and so on). It contains no decompiled client code and no game assets such as card art or audio.

## License

TBD

The licenses of the bundled libraries are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
