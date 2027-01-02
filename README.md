# Card Creator

A mod for Slay the Spire 2 to build your own cards and relics in the main menu. Write the effect as plain text, the mod turns it into a working card.

![Card overview](workshop/previews/1-card-overview.jpg)

![Card editor](workshop/previews/2-card-editor.jpg)

| Relic editor | Pictures from the game |
| --- | --- |
| ![Relic editor](workshop/previews/4-relic-editor.jpg) | ![Pictures from the game](workshop/previews/6-game-pictures.jpg) |

## Features

- Cards: title, cost, type, rarity, picture, effect, and which characters can find them
- Relics: effects in and out of combat, as random finds, starting relics or rewards from Ancients
- Effects are written as plain text. Click the building blocks next to the text field or type them yourself, the editor tells you right away what it understood
- Upgrades in brackets: `Deal 6 (9) damage`
- Use your own pictures (PNG, JPG, WEBP, BMP) and crop them in the game, or pick the picture of any card or relic from the game
- Write your own description text with colors and effects: click the text on the card or relic
- Put cards into your starting deck
- Find your creations with the filters of the game's card library: search, character, type, rarity, cost
- Mark cards and relics as multiplayer only
- Let relics offer a choice of other relics: exactly, up to, at least or any number out of up to 12
- Up to 100 cards and 100 relics
- Share cards and relics as text codes: copy, paste into a chat, import
- Multiplayer: everyone brings their own cards and relics
- English and German interface, effects can be written in the game's language

## Examples

Cards:

```
Deal 6 (9) damage.
If this kills the target: Gain 10 gold.
```
```
For X Energy: Gain 2 (4) Gold.
Add 2 "Strike" into your hand.
```
```
Whenever you play an attack: Gain 1 (2) Strength.
Exhaust
```
```
Summon 5 (7).
```

Relics:

```
Upon pickup: Remove up to 3 cards.
At the start of each combat: Draw 1 card.
```
```
Upon pickup: Choose up to 2 rare relics from 5.
```

## How to use

1. Open **Card Creator** in the main menu.
2. Choose **New card** or **New relic**, or click one in the overview. In the editor, click any part of it to change it.
3. Write the function on the right until it says "Everything understood".
4. Start a run.

## Sharing

- **Export** copies a text code that starts with `CC1:`. In the overview it covers what is shown or everything you have, in the editor the open card or relic. Other custom cards and relics it mentions are included.
- **Import** reads codes from the clipboard, shows what is inside and adds it. Card, relic and power names are translated to the game's language.
- Your own pictures are optional. They make the code much longer, often too long for a chat message.

## Good to know

- In multiplayer, all players need the same version of this mod. Your cards, relics and their pictures are sent to the other players in the lobby.
- To block your creations in some runs, use [Card Blacklist](https://github.com/Anbif/SlayTheSpire2-Blacklister).

## Installation

**Manual**

1. Download `CardCreator-<version>.zip` from the [releases](https://github.com/Anbif/SlayTheSpire2-Editor/releases).
2. Extract it into the `mods` folder inside the game folder (create `mods` if it doesn't exist). You should end up with `mods/CardCreator/CardCreator.dll` and `mods/CardCreator/CardCreator.json`.
   To find the game folder: right-click the game in Steam → Manage → Browse local files.
3. Start the game and allow mods when asked.

Made for game version v0.111.1 or later. The game keeps separate saves for modded play.

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download) 10. The game itself is not required, the signatures of its assemblies come from the NuGet package [Book.StS2.RefLib](https://www.nuget.org/packages/Book.StS2.RefLib).

```sh
dotnet build -c Release                   # result in dist/CardCreator
dotnet build -c Release -p:Install=true   # also copies it into the game's mods folder
```

If the game is not in the default Steam folder, add `-p:GameDir="/path/to/Slay the Spire 2"`.

GitHub Actions builds every push to `main` and offers the mod as a zip under *Artifacts*. Pushing a tag such as `v1.2.3` (matching `version` in `CardCreator.json`) also publishes the zip as a release.

## Steam Workshop

`workshop/` is the workspace for the official [mod uploader](https://github.com/megacrit/sts2-mod-uploader). Build first, which fills `workshop/content`, then:

```sh
ModUploader upload -w /path/to/this/repo/workshop
ModUploader status -w /path/to/this/repo/workshop
```

---

The code is released under the [MIT License](LICENSE). Fan-made mod, not affiliated with Mega Crit. Slay the Spire 2 and its artwork, including what is visible in the screenshots, belong to Mega Crit and are not covered by this license.
