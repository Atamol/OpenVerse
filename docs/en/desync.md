### ![ja](https://flagcdn.com/20x15/jp.png) [日本語版](../desync.md)

# Battle sync

How OpenVerse keeps the two clients' boards in step in PvP. The wire format is in [protocol.md](protocol.md) and the server layout in [server-design.md](server-design.md).

## Overview

In PvP each client computes the match on its own, and the server hands one client's messages to the other. When the side that acted and the side that received get different results, the boards no longer match from that point on. This is called a desync.

The client shows no error on screen when this happens. A desync looks like this:

- a played card never appears on the opponent's screen
- a follower destroyed on one screen is still there on the other
- life or PP differs between the two

CP battles (practice against the AI) are computed by one client, so they are not covered here.

### Terms

| Term | Meaning |
| --- | --- |
| relay | the battle server, which passes messages to the other client |
| actor | the client that sent the message |
| receiver | the client that gets the message |
| mirror | the client's battle engine running on the server without a screen |
| card master | the base data of every card (`card_master`) |
| index | the number that tells cards apart in a match. Cards created mid-match get numbers above the deck size |

## Cause

A client doesn't hold the opponent's deck and treats the opponent's cards as dummy cards (`GetOpponentDeck`). The official server computed the match and wrote the id, cost, stats and so on of those cards into the messages.

The actor's message alone doesn't tell the receiver the following:

- cost changes made by the ability of a card in hand (`NetworkSkill_cost_change.IsSend` leaves them out. Abilities that run on a return to hand, on fusion or when a card is revealed are sent)
- how an ability resolved (it is in the message's `orderList`, but the receiver doesn't read it)
- whether an ability met its condition (the actor only sends the question)

The receiver only adjusts cards it was given values for. With no cost given it uses the one in the card master, and it refuses a play that costs more than the PP left.

## Mirrors

The relay runs the client's battle engine on the server, replays the same match, and reads the values the receiver is missing off that board.

### Layout

Each match has two mirrors, and each one stands for one client (`MirrorPair`). Its board has the same shape as that client's: the client's deck on its own side and dummy cards on the other.

There are two mirrors for these reasons:

- each client has a random stream that only its own abilities advance (`_stableRandomOnlySelf`)
- the check on a received message looks at the opponent's side of the board (`OperateReceiveChecker`)
- `spin`, which lines up the [random stream position](#random-stream-position), is the difference between how many times each side drew

The dummy card is the same Goblin the client uses (`100011010`).

### Input

- the client's own actions are replayed as the same actions, from what it sent
- the opponent's actions are received as the same messages the client was given

Mirrors run in network battle mode (`GameMgr.IsNetworkBattle`), because CP battle mode also draws random numbers that a client in a network battle doesn't.

### Loading the client

A mirror loads `Assembly-CSharp` from the client on the host (the PC that runs the server). Each mirror has its own assembly load context (`EngineContext`).

Code that throws an exception when screen objects are missing is patched in memory on load (`ClientImage`). The file itself is not changed.

| Target | Patched behavior |
| --- | --- |
| tokens summoned to a full board | built without the card template, skipping the summon and vanish animations |
| cards banished from the deck, revealed cards | skips the movement that shows the card |
| recording fusion ingredients | skips clearing the battle log cache |
| transforming by fusion | hides the outer frame only if there is one |
| clearing the destroyed-card list | doesn't show the battle log's "no entries" text |
| setting up ability icons | uses a call that works without the card's visuals |
| playing and stopping voices, setting the cue name | does nothing without an audio source |
| returning to hand a card that evolved with a Choose ability | doesn't rewrite the name label |

If the patch can't be applied, for example because the client is another version, the original file is loaded as it is and the startup log says `client=stock (patch failed: ...)`.

### Room limit

Mirrors are assigned when a match starts and reused for the next one when it ends (`MirrorPool`).

How many rooms can be open at once depends on the mirrors already built and the free memory. The battle server allows 250 MB per room and keeps 1 GB free for everything else. At the limit, the API server refuses to create a room with result code `1754`, and the client says that the room limit has been reached.

- a room nobody is connected to stops counting after 60 seconds
- with `OPENVERSE_ENGINE_PAIRS` set, the limit is the smaller of that number and the one worked out from memory
- memory isn't given back until the server exits
- if there isn't enough memory when a match starts, it is relayed without a mirror

## Owner and visitor

A client reconnects for every match, so the order of connection alone doesn't tell the owner from the visitor. It is decided in this order:

1. when the source IP addresses the API server recorded for the two differ, by the IP address of the connection
2. when that doesn't settle it, for example behind the same NAT, by the `viewer_id` recorded when the room was created (`RoomCreate`) and entered (`RoomEntry`)
3. otherwise by the order of connection

Both clients can have the same `viewer_id`, for example when a client was copied along with its saved data. In that case both are told the visitor's `viewer_id` plus 1.

## Values the relay fills in

The relay adds values to `knownList` in the message it passes on. `knownList` is where the receiver gets information about the opponent's cards. Keys that look different when sent and when received are converted to the received form (`targetList` becomes `oppoTargetList`, and `selectCard` in `keyAction` becomes an array).

Values are read off the actor's mirror. Where the mirror has none, or once its board no longer matches the client's, the relay uses the value it worked out from the card moves (`move`) and changes (`alter`) in the messages (`RelaySource`, `HiddenCards`).

### Which cards are sent

The card id and state are sent for:

- the played card
- cards put onto the board, sent to the cemetery or banished
- cards used as fusion ingredients (`ingredients` in `fusion`)
- cards in hand picked as the target of an ability
- cards the actor turned face up (`openMyCards`, `is_open` in `move`)

The numbers in `is_open` are not indices. They are positions in the `idx` of the same `move`, counted from 0. Drawn cards are not sent unless they were turned face up.

Entries for cards moved by an ability and cards turned face up also say where the card was before it moved (`from`). Without it the receiver takes the location of its own card with the same index.

### Cost

The played card is sent with its cost after every addition, set and halving. The cost of any other card is only sent when the mirror and the value worked out from the messages agree.

The fixed-use cost, such as the one paid for an Accelerate, is not sent, because the receiver only accepts an Accelerate when that cost is lower than the card's own.

Without a mirror the relay applies the cost changes in the messages per index. A change that targets a group (`g1` and so on) instead of indices doesn't say which cards it applied to, so the cost isn't sent for any card it may have affected.

### Changes picked up in hand or deck

The receiver rebuilds a played card from the card master, so changes it picked up in hand or deck are sent too.

| Key | Meaning |
| --- | --- |
| `spellboost` | Spellboost count |
| `skyboundArt`, `unionburst` | how much to lower the Skybound Art and Union Burst counts: 1 for each follower that evolved on its owner's turn while the card was in hand. `unionburst` also adds the value of `unionburst` in `alter` |
| `attachTarget` | abilities given to the card: the numbers abilities get in the order they run in a match (`PublishedActiveSkillCount`), or `card id\|ability number\|evolved ability (0 or 1)`, separated by commas |
| `tribe`, `clan` | trait and class after the change |
| `addAtk`, `addLife`, `setAtk`, `setLife` | stats added or set |

A card drawn from the deck keeps its changes. A card that came back to hand from the board or the cemetery doesn't, and neither does one that transformed in hand.

`uList` is where the actor lists cards moved by an ability. The receiver rebuilds cards from `uList` entries as well, so for cards put onto the board, sent to the cemetery or banished, the card id and state go into `uList` too.

### Condition answers

The actor sends an ability's condition as a question (`skillConditionCheck`). The receiver doesn't judge it on its own, and an ability with no answer doesn't trigger. The relay answers as follows:

| Question | Answer |
| --- | --- |
| whether to trigger (`count_check`, `count_compare`, `add_deck_count_check`, `check_highlander`, `moved_to_hand_count`) | yes. The actor only sends the question for an ability that met its condition |
| a number (`count`, `callCount`, `param`) | the value when the same ability ran on the mirror |

The number of cards an ability moved also comes from `skillTarget` on `move`, so that one works without a mirror.

### Accelerate and Crystallize

The receiver checks an Accelerate or Crystallize play by the id of the card it turns into. So the played card's id is replaced with the first `card_id=` value in that card's abilities, plus 1 for a premium card.

`uList` goes after `knownList`, because the receiver takes the first entry of the list it reads first as the transformed card.

### Created cards and copies

The id of a card created mid-match is only in the message that created it. The relay keeps a table of indices and card ids and uses it for later messages.

A copy added to the deck or hand arrives with the original card's index (`baseIdx`) instead of a card id. When an ability copies two cards at once, both carry the first one's index, so the id on the actor's mirror takes priority.

### Random stream position

Both sides use the same random stream, but the receiver computes with dummy cards in place of the opponent's, so it may draw fewer times than the actor. `spin` gives that difference, and the receiver moves its stream forward by that many draws.

The relay computes `spin` but doesn't send it by default, because a wrong count would shift every later draw. `OPENVERSE_SPIN=1` sends it.

## Checks

Results go to the server logs. When started from the launcher, the logs are in `openverse_log/`.

### Comparing the boards

The actor's `TurnEnd`, and the `Judge` the receiver answers it with, each carry values the sender computed from its own board for both players (`battleCode`). The relay compares them in three parts (`ConsistencyWatch`):

- the totals (life, cards in the cemetery and deck, EP, maximum PP)
- the hand
- the cards in play

With `OPENVERSE_DESYNC=stop`, a match that differs twice in a row is ended as no contest (both get an `End` with `endType` 2).

### Checking received messages

A client checks a received `PlayActions` against its own board (`OperateReceiveChecker`): whether the acting card is there, whether the attack is legal, whether the played card is in hand and so on. It drops a message that doesn't fit and records a `ConductError`. The client uploads this record to the API server, so the reason is in the API server's log.

The relay also runs the messages it passed on through the receiver's mirror and logs the ones that would be refused. The send is not taken back, because the actor's board is already settled by then.

### Tests

- `tools/OpenVerse.SelfPlay`: connects two headless clients to the relay, has them play a match, and compares the boards at every turn end
- `OfficialReplayTests`: rebuilds messages from the match records clients saved before the shutdown (`NewReplay`) and compares what the relay sends with the record. The records are not in the repository, so it only runs when `OPENVERSE_REPLAYS` points at a folder

## Settings

These are the battle server's environment variables that change how a match runs.

| Variable | Default | Meaning |
| --- | --- | --- |
| `OPENVERSE_ENGINE_ROLE` | `Observe` | how the mirrors are used. When started from the launcher, the value in `engine.txt` (`AnswerBlanks`) is used ([server-design.md](server-design.md#battle-engine)) |
| `OPENVERSE_ENGINE_PAIRS` | none | maximum number of rooms |
| `OPENVERSE_ENGINE_PATCH` | `1` | `0` loads `Assembly-CSharp` without patching it, and puts the values worked out from the messages ahead of the mirror's |
| `OPENVERSE_ENGINE_TWIN` | `1` | `0` handles the client's own actions as received messages too |
| `OPENVERSE_ENGINE_INTENT` | `0` | `1` replays actions through the code the client's AI uses to play a card (only with `OPENVERSE_ENGINE_TWIN=0`) |
| `OPENVERSE_RELAY_SOURCE` | none | `hand` puts the values worked out from the messages ahead of the mirror's |
| `OPENVERSE_SPIN` | `0` | `1` sends `spin` (only with `AnswerBlanks`) |
| `OPENVERSE_DESYNC` | `warn` | `warn` only logs a difference, `stop` ends a match that differs twice in a row |
| `OPENVERSE_PEER_TIMEOUT` | `0` | `1` treats an opponent that has been silent for 45 seconds as disconnected and ends the match |

Boards under `OPENVERSE_ENGINE_TWIN=0` can drift from the match, so it isn't meant for normal play.

## Limitations

- In a match without a mirror, changes a card made to itself in hand, cost changes on a group, and the ids of two cards copied at once are not sent correctly. Some number questions also go unanswered, and those abilities don't trigger on the receiving side
- The receiver's client gets some things the official server hid: cards picked face down for a Choose ability, discarded cards, cards banished or sent to the cemetery from hand, cards in hand picked as targets, cards destroyed because the hand was full, and the seed used to reshuffle the deck
- Mirrors run on a stand-in for Unity (`OpenVerse.UnityShim`), so anything that depends on visuals may turn out differently from the client
- Each host uses its own client files, and version differences are not checked
