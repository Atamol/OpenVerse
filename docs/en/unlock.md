### ![ja](https://flagcdn.com/20x15/jp.png) [日本語版](../unlock.md)

# Unlimited unlock

Removes the deckbuilding limits in Unlimited. The guild button on the home screen switches it on and off. While it is on:

- Resurgent cards can be used in Unlimited
- A deck can hold up to 40 copies of the same card
- The deck editor lists cards of every class and can filter them by class

A deck is still 40 cards. The Resurgent ban and the copy limit are only lifted in Unlimited, but cards of every class are also listed in the deck editor for the other formats.

## Using it

1. Press the guild button on the home screen. The setting switches, and the `Guilds` tab shows the new state as `アンリミテッド解放 / Unlimited unlock: ON` or `OFF`
2. Go back to the home screen and press `Title` in the dialog
3. Log in again, and the setting is applied

Pressing the guild button again switches it back. The state is saved on the server per player and doesn't affect other players on the same host.

## When it switches

It only switches when the guild screen is opened from the home screen. The client also sends `guild/info` when the `Requests Sent` tab is opened (`GuildApply.OpenCategory`), and that doesn't switch it.

## When it is applied

The client only reads the card master (the base data of every card) and `load/index` (the player's data) at login. After a switch, the list says `(未反映 / pending)` until the player logs in again.

The login bonus dialog is used to get the player to log in again. Its text is the login bonus one, but the button calls `SoftwareReset.exec()`, which goes back to the title screen.

## Buttons on the guild screen

Guilds are not supported. Create, join, invite, leave and chat return result code 2054 (`GUILD_MAINTENANCE`), and the client shows a maintenance dialog. The lists of invitations, requests and so on come back empty.

## How it works

| Limit | How the client checks it | Can the server change it |
| --- | --- | --- |
| no Resurgent cards | the `IsResurgentCard` column in the card master | yes |
| 3 copies of a card | a constant in `UnlimitedFormatBehavior`, overridden per card by `unlimited_restricted_base_card_id_list` in `load/index` | yes, through the override |
| class | a filter `FilterController` builds from the deck's class | no, the launcher changes the copy of the game |
| 40-card deck | the constant `UnlimitedFormatBehavior.DeckCardNumMax` | no |

`unlimited_restricted_base_card_id_list` sets the maximum number of copies per card. While the switch is on, every `base_card_id` is set to 40. The deck editor doesn't allow more copies than the player owns, so the owned count is set to 40 as well.

### Card masters

The client holds two card masters (`Default` and `NextCardMaster` in `CardMaster.CardMasterId`). Deck editing and the other deckbuilding screens use `Default`. The one used in battle comes from `card_master_id` in the matching response (`DoMatchingBase.SettingCardMasterId`).

While the switch is on, master 1 (`Default`) is sent with every `IsResurgentCard` set to 0, and master 2 (`NextCardMaster`) is sent unchanged.

`card_master_id` is 2 whether the switch is on or off. That way a player who switched it off but hasn't logged in again still battles on the unchanged master 2.

### Cards of every class

The filter `FilterController.InitializeFilterForDeckEdit` sets up only lets the deck editor list neutral cards and those of the deck's class. The launcher changes this method in the copy of the game (`ClientPatch`). When `unlimited_restricted_base_card_id_list` has more than 100 entries, the deck editor uses the filter of the card list screen instead, which lists every class and has a button for each.

## Deck codes

With a deck code created from a list of card ids, you can make a deck without picking the cards in the editor. Enter the `deck_code` value from the response in the client's deck code field. Codes older than 30 days are deleted when the server starts.

```bash
curl -s -X POST http://localhost:3001/openverse/deckcode -H 'Content-Type: application/json' -d '{"clan":1,"deck_format":1,"cardID":[100114010,100211010,100311010]}'
```

| Key | Meaning |
| --- | --- |
| `clan` | the deck's class (1=Forestcraft, 2=Swordcraft, 3=Runecraft, 4=Dragoncraft, 5=Shadowcraft, 6=Bloodcraft, 7=Havencraft, 8=Portalcraft). The server doesn't check it, but the client can't handle anything outside 1 to 8 |
| `deck_format` | the deck type (1=Rotation and Unlimited). The numbers differ from `deck_format` in [protocol.md](protocol.md). It isn't used when a code is read, and the format is that of the screen where the code is entered |
| `cardID` | the list of card ids |

When it reads a code, the client checks that each card exists in the card master, but not whether the cards fit the deck's class or how many copies there are (`DeckCreateMenuUI`).

Sending `{"deck_code":"ABC234"}` to the same address returns the deck as `{"deck":{"clan":1,"sub_clan":10,"cardID":[...]}}`, or `{}` for a code that isn't registered.

The deck builder creates and reads deck codes the same way (`DeckCodes`). A code it creates is registered both on the host this PC joined last and on this PC, or only on this PC when the host can't be reached.

### URL

Along with the code, the deck builder shows a URL for the deck, and it can read one too (`DeckUrl`). It has the same form as the content of the game's QR code. The whole deck is in it, so it can be read without asking a host.

```
https://shadowverse-portal.com/deck/1.<class>.<card>.<card>...?lang=en
```

The class is the same number as `clan`, and a card is its id written as five digits in base 64. The digits are `0` to `9`, `A` to `Z`, `a` to `z`, `-` and `_`, in this order.
