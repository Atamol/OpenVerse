# OpenVerse

[![Discord](https://img.shields.io/badge/Discord-Join-5865F2?logo=discord&logoColor=white)](https://discord.gg/VMjWKegucJ)　![ja](https://flagcdn.com/20x15/jp.png) [日本語](README.md)

An unofficial server emulator for Shadowverse (Steam version), which shut down on July 1, 2026.  
Run a server on your own PC to build decks with every card and play CPU battles and Private Matches.

![](https://progress-bar.xyz/82?width=500&title=Progress:)

Some card effects can cause a desync in Private Matches. Puzzles, ranked matches, gacha and purchases aren't supported.

## Getting started

You need a Windows PC with the Steam version of Shadowverse and its game data still installed. Don't change the game's language in Steam, since that deletes the data.

1. Download `OpenVerse-Setup.exe` from [Releases](https://github.com/Atamol/OpenVerse/releases) and run it
2. Sign in to Steam, start OpenVerse and click "Host a game" (for solo play too)

The game runs from a copy, so the original isn't modified.

## Private Match

Both players need the latest version.

1. The host clicks "Host a game" and shares the [address](#hosting) once the game has started
2. The other player enters it under "Host's address" and clicks "Join a host"
3. In the game's Private Match, one player creates a room and the other enters the room ID

## Hosting

### Windows

While you're hosting, the OpenVerse window shows "Addresses". If Windows Firewall prompts you, allow access.

| Connection | Address to share |
| --- | --- |
| LAN | the Wi-Fi or Ethernet address under "Addresses" |
| VPN (Radmin VPN, Tailscale, etc.) | the VPN address under "Addresses" |
| Port forwarding | your public IP address (forward TCP port 3001 to your PC) |

### Linux (Ubuntu 22.04 or later, Debian 12 or later)

1. On Windows, start the game with "Host a game" to generate the required data
2. Install the package on Linux

    ```sh
    wget https://github.com/Atamol/OpenVerse/releases/latest/download/openverse_amd64.deb
    sudo apt install ./openverse_amd64.deb
    mkdir data
    ```

3. In PowerShell on Windows, copy the generated data to Linux

    ```powershell
    cd $env:LOCALAPPDATA\OpenVerse
    scp -r card_master_full.csv.gz engine USER@SERVER_ADDRESS:data
    ```

4. On Linux, import the data and start the server (if a firewall is enabled, allow TCP port 3001)

    ```sh
    sudo openverse import ./data
    sudo openverse start
    ```

5. Players enter the server's address in OpenVerse on Windows and click "Join a host"

To update, run `sudo openverse update`. Run `openverse help` for the other commands.

### macOS

Unsupported and untested.

## Building and sharing decks

The deck builder (OpenVerse Deck Builder) has no class or copy limits, and you can copy top tournament decks. Decks saved while the game is running appear after you reopen the in-game deck list.

To share a deck, click "Deck code" in the editor and send the URL it shows. To load a deck, paste its URL into "Create from a deck code".

The class and copy limits can also be [removed in the game's own deck editor](docs/en/unlock.md).

## Docs

- [Roadmap](docs/en/roadmap.md)
- [Server design and building](docs/en/server-design.md)
- [Protocol](docs/en/protocol.md)
- [Private Match desyncs](docs/en/desync.md)
- [Removing deck building limits (Unlimited unlock)](docs/en/unlock.md)

## Legal

- This project is unofficial and unaffiliated with Cygames
- You need a genuine copy of the client to play
- OpenVerse doesn't ship decompiled code or game assets such as images and audio

## License

- TBD
- [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
