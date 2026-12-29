# Removing deck building limits (Unlimited unlock)

![ja](https://flagcdn.com/20x15/jp.png) [日本語](../unlock.md)

This removes the class limit of the game's deck editor in every format. In Unlimited, you can also use Resurgent Cards and up to 40 copies of a card.

## Enabling and disabling

1. Click the guild button on the home screen (each click toggles it, and the "Guilds" tab shows the current state)
2. Go back to the home screen and click "Title" in the Daily Bonus dialog
3. Log in again

The setting is saved per host and per player.

## How the limits are removed

| Limit | Method |
| --- | --- |
| Resurgent Cards | `IsResurgentCard` is set to 0 for every card in card master 1 (`Default`, used by the deck editor) |
| copies of a card | `unlimited_restricted_base_card_id_list` in `load/index` sets the limit of every card to 40. The deck editor doesn't allow more copies than you own, so every card also has an owned count of 40 |
| class | the launcher patches `FilterController.InitializeFilterForDeckEdit` in its copy of the game (`ClientPatch`). With the unlock on (more than 100 entries in `unlimited_restricted_base_card_id_list`), the deck editor shows the cards of every class and has the class filter of the card list screen |

- Private Matches use card master 2 (`NextCardMaster`), which isn't changed
- The client reads the card master and `load/index` only at login. Until a change takes effect, the server includes `can_give_daily_login_bonus` in the `mypage/index` response, which shows the dialog that returns to the title screen
- Only the first `guild/info` after `mypage/index` toggles the unlock, because opening the "Requests Sent" tab sends `guild/info` too
- Guild features aren't supported, so actions such as creating or joining a guild return result code 2054
