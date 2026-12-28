### ![ja](https://flagcdn.com/20x15/jp.png) [日本語版](../roadmap.md)

# OpenVerse roadmap and progress

Currently in Phase 4 (room match). Two clients can play each other, but some desyncs remain.

## Phase 0: Client analysis (done)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] Decompile Assembly-CSharp
- [x] Identify the servers and domains
- [x] Analyze the crypto and wire format
- [x] Analyze auth and the endpoints
- [x] Analyze the Socket.IO framing

The specification is in [protocol.md](protocol.md).

## Phase 1: Wire foundation (done)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] Create the project
- [x] Implement the crypto and wire codec
- [x] Change the client's addresses
- [x] Get past the title screen

## Phase 2: Card master and screens (done)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] Home screen
- [x] Card master delivery (all cards unlocked)
- [x] Voice playback
- [x] Unlock all sleeves and special illustrations

## Phase 3: Deck editing (done)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] Support every format
- [x] Starter decks
- [x] Top tournament decks page
- [x] Deck editing
- [x] Create and read deck codes

## Phase 3.5: Single-player content (done)

![](https://progress-bar.xyz/100?width=500&title=Progress:)

- [x] CP battle

## Phase 4: Room match (PvP)

![](https://progress-bar.xyz/70?width=500&title=Progress:)

- [x] Analyze the message flow for rooms
- [x] Create and join a room
- [x] Connect to the battle server
- [x] Implement the Socket.IO framing
- [x] Analyze the battle messages
- [x] Relay a battle between two clients
- [x] Run the battle engine on the server
- [x] Fill in values from the battle engine (costs, condition answers)
- [ ] Fix the remaining desyncs ([limitations](desync.md#limitations))

## Phase 5: Distribution and ops

![](https://progress-bar.xyz/40?width=500&title=Progress:)

- [x] Launcher and installer
- [x] Deck builder
- [x] Server package for Linux
- [x] Write the connection guide
- [ ] Test everything from installing to a battle
