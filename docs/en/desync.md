# Private Match desyncs

![ja](https://flagcdn.com/20x15/jp.png) [日本語](../desync.md)

In a Private Match, the boards on the two clients can stop matching (a desync). The client shows no error.

## Why desyncs happen

Each client simulates the match on its own, and the battle server relays messages between them. A client doesn't have the opponent's deck and treats the opponent's cards as dummy cards, so when a message lacks information, its result differs from the opponent's.

The official server added card ids, costs, stats and other values to the messages. In OpenVerse the battle server does this, but the messages clients send don't contain the following:

- cost changes made by the ability of a card in hand (excluded by `NetworkSkill_cost_change.IsSend`)
- whether an ability met its condition (only the query is sent)

`orderList` contains the results of abilities, but the receiver doesn't read it. If no cost is given, the receiver uses the one in the card master, and it rejects a play that costs more than the remaining PP.

## Replaying the match on the server (mirrors)

The server runs the client's battle engine headless and replays the match (a mirror). Values missing from the messages are taken from the mirror's board.

There is one mirror per client (`MirrorPair`), with that client's deck on its own side and dummy cards on the other. The client's own actions are replayed from the messages it sent, and the opponent's from the messages sent to it. One mirror can't cover both clients, because each has a random stream that only its own abilities advance (`_stableRandomOnlySelf`).

The battle engine is the `Assembly-CSharp` of the client on the host. A version mismatch with the players' clients isn't detected. Code that throws an exception when headless or without sound files is patched in memory on load (`ClientImage`). If that fails, the log shows `client=stock (patch failed: ...)`.

If there isn't enough memory when a match starts, it is relayed without mirrors ([room limit](server-design.md#room-limit)).

## Values added to messages

Values from the sender's mirror are added to `knownList` in the messages sent to the opponent. Without a mirror, they are derived from `move` (card moves) and `alter` (card changes) in the messages. Derived values also take priority for the rest of the match once a mirror's board differs from its client's (`RelaySource`, `HiddenCards`).

Keys whose name or format differs between sending and receiving are converted (`targetList` becomes `oppoTargetList`, and `selectCard` in `keyAction` becomes an array).

### Card ids

Card ids are added for played cards, cards that moved to the field or cemetery or were banished, fused cards, cards in hand chosen as targets, and revealed cards (`openMyCards`, `is_open` in `move`). They aren't added for drawn cards unless the cards were revealed.

- `is_open` isn't a card index but a 0-based position within `idx` of the same `move`
- Cards moved by an ability and revealed cards also carry their origin (`from`). Without it, the receiver determines the origin from its own card with the same index
- Cards that moved to the field or cemetery or were banished are also added to `uList`, since the receiver rebuilds cards from it too
- The id of a created card is only in the message that created it, so the server stores it
- A copy added to the deck or hand is sent with the index of the original (`baseIdx`). When two cards are copied at once, both carry the index of the first, so the mirror's card id takes priority

Unlike on the official server, the opponent's client also gets Choose selections that aren't revealed to the opponent, cards that went from the hand to the cemetery (such as discarded ones), cards banished from the hand, cards in hand chosen as targets, cards that went to the cemetery because the hand was full, and so on.

### Costs

Played cards get their cost after additions, overrides and halving (the Enhance cost isn't used). Other cards only get a cost if the mirror's value matches the one derived from the messages.

### Changes to cards in the hand or deck

The receiver rebuilds a played card from the card master, so changes made to it in the hand or deck are added too.

| Key | Contents |
| --- | --- |
| `spellboost` | number of spellboosts |
| `skyboundArt`, `unionburst` | reduction of the Skybound Art and Union Burst values, 1 for each follower evolved on the player's own turns while the card is in hand. `unionburst` also includes the `unionburst` value in `alter` |
| `attachTarget` | attached abilities, comma-separated: the sequence number an ability gets when it becomes active (`PublishedActiveSkillCount`), or `card id\|ability number\|whether it is an evolved ability (0 or 1)` |
| `tribe`, `clan` | trait and class after the change |
| `addAtk`, `addLife`, `setAtk`, `setLife` | added and overridden stats |

Cards drawn from the deck keep their changes, but cards returned to the hand from the field or cemetery and cards transformed in the hand don't.

### Ability conditions

The sender asks the server about ability conditions in `skillConditionCheck`. The receiver doesn't activate an ability without the server's response.

| Query | Response |
| --- | --- |
| whether it activates (`count_check`, `count_compare`, `add_deck_count_check`, `check_highlander`, `moved_to_hand_count`) | yes (the sender only queries abilities that met their condition) |
| a number (`count`, `callCount`, `param`) | the value when the same ability activated on the mirror |

On a card with Fusion, an ability that refers to other cards in hand only activates on the receiver if `skillIndex` in `oppoTargetList` has the number of the fusion ability. The sender only sends that number on fusion, so the server adds it when the card is played.

### Accelerate and Crystallize

The card id is replaced with that of the spell or amulet the card is played as (the first `card_id=` in the original card's ability, plus 1 for an animated card). The cost is the original card's, not the Accelerate or Crystallize cost. The receiver rejects the play if the card id differs, or if the Accelerate or Crystallize cost isn't lower than the card's cost.

The receiver treats the first entry of the first list it reads as the spell or amulet, so `uList` goes after `knownList`.

### Random numbers consumed

The receiver treats the opponent's cards as dummy cards, so it can consume fewer random numbers than the sender. `spin` advances the receiver's random stream by the difference. A wrong count shifts every later random number, so by default it is only logged and not sent ([`OPENVERSE_SPIN`](server-design.md#settings) changes this).

## Detecting desyncs

At the end of every turn, the server compares both boards using the `battleCode` in `TurnEnd` and in the opponent's `Judge`, and logs `DIVERGED on` if they differ. A mismatch affects later turns too, so start with the first `DIVERGED on`.

On Windows, the log is in `%LOCALAPPDATA%\OpenVerse\log`. On Linux, search it with `sudo openverse log -g "STRING"`.

| String | Meaning |
| --- | --- |
| `DIVERGED on` | the two boards didn't match. `Totals` is a mismatch in a value calculated from life, cemetery and deck size, EP and so on, `Hand` in the hand and `InPlay` in the cards in play |
| `since last agreement` | the messages relayed after the boards last matched, up to the first mismatch |
| `ConductError` | a client dropped a message that conflicts with its board (`OperateReceiveChecker`) |
| `will REFUSE` | the receiver's mirror rejected a message in the same check the client runs |
| `MIRROR DRIFTED` | a mirror's board didn't match its client's |

## Remaining desyncs

- Without mirrors, these can't be filled in correctly: changes a card in hand got from its own ability, cost changes that target a group (such as `g1`), the ids of two cards copied at once, and some of the numbers abilities refer to
- Unity is replaced by a shim (`OpenVerse.UnityShim`), so a mirror's result can differ from the client's where it depends on animations
- Differences in the [random numbers consumed](#random-numbers-consumed) aren't corrected by default

## Sync tests

- `tools/OpenVerse.SelfPlay`: runs matches between two headless clients and compares the boards at the end of every turn
- `OfficialReplayTests`: compares matches recorded on the official server (`NewReplay` in the client) with the values the server fills in. `OPENVERSE_REPLAYS` is the folder with the recordings
