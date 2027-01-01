# Expanded Task Text (SPT 5.0)

Server mod for SPT (Single Player Tarkov) that enriches quest descriptions with Collector/Kappa and Lightkeeper requirements, required keys, quest progression (`Leads to`), and Gunsmith part lists with trader loyalty levels.

Updated for **SPT 5.0.x (EFT 1.3.5)** with refreshed quest data, Gunsmith updates, and **multi-language support**.

![Showcase](.github/images/showcase.png)
![Gunsmith Showcase](.github/images/showcase_2.png)

## Requirements

- SPT 5.0.x (EFT `1.3.5.1`)

## Installation

1. Download the latest release (`v3.0.0`) or build from source
2. Extract the archive into your SPT root folder so the mod sits at:
   `SPT_Runtime/user/mods/ExpandedTaskText/`
   - `ExpandedTaskText.dll`
   - `Resources/EttConfig.json`
   - `Resources/QuestInfo.json`
   - `Resources/GunsmithInfo.json`
   - `Resources/Locales/en.json`
   - `Resources/Locales/po.json`
3. Start the SPT server

## Features

- **Collector (Kappa) & Lightkeeper status**: shows whether each quest is required for Collector or Lightkeeper, updated for EFT `1.3.5`
- **Required Keys**: lists all keys required by quest objectives, including alternatives (`key A or key B`)
- **Quest Progression (`Leads to`)**: dynamically reads the SPT database to show which quests are unlocked next, including those unlocked by failing the quest
- **Group Progression (`Counts toward unlocking`)**: shows the quests that open after completing enough quests of a group, and how many they need
- **Gunsmith Parts & Trader LL**: covers all 26 Gunsmith tasks in EFT `1.3.5` (including *Gunsmith Master - Part 12*), showing required parts, trader loyalty levels, barter and quest-locked offers, and dynamic minimum weapon durability
- **Multi-language support**: ships with **English (`en`)** and **Portuguese (`po`)** translations. Item, key, quest, and trader names always use the matching game language; other languages show the labels in English until a translation is added
- **Custom quests**: quests from other mods show their progression too. Collector, Lightkeeper and key details are only available for the base game quests. Mods that load after this one are not covered
- **SPT 5.0 native localization**: writes directly to `quest.Localization` (with a `localeTable.Global` fallback for custom quests) and precomputes lookups in memory with no stale cache files

## Configuration

Edit `Resources/EttConfig.json`:

```json
{
  "DisplayAfterLore": false,
  "ForceLanguage": null
}
```

- `DisplayAfterLore` (`bool`, default `false`): `false` places the expanded info above the original quest lore; `true` places it below.
- `ForceLanguage` (`string | null`, default `null`): leave `null` so each game language automatically uses its matching translation and game strings, or set an EFT locale code (e.g. `"po"`, `"en"`) to force a specific language across all locales. Unknown codes are ignored with a warning in the server log.

### Adding a New Language

Create a JSON file in `Resources/Locales/<eft_lang_code>.json` using the EFT language code (e.g. `es`, `es-mx`, `fr`, `ge`, `it`, `ru`, `pl`, `ch`, `jp`, `kr`, `tu`, `cz`, `hu`, `ro`, `sk`, `in`, `th`, `vi`) — no rebuild required:

```json
{
  "RequiredForCollector": "This quest is required for Collector",
  "NotRequiredForCollector": "This quest is not required for Collector",
  "RequiredForLightkeeper": "This quest is required for Lightkeeper",
  "NotRequiredForLightkeeper": "This quest is not required for Lightkeeper",
  "RequiresKeys": "Requires Key(s):",
  "NoKeysRequired": "No keys required.",
  "KeyAlternativeSeparator": " or ",
  "LeadsTo": "Leads to:",
  "LeadsToNothing": "Leads to: Nothing",
  "UnlockedOnFailure": "{0} (if this quest is failed)",
  "CountsToward": "Counts toward unlocking:",
  "GroupRequirement": "{0} (requires {1} from group)",
  "RequiredMinDurability": "Required minimum gun durability: {0}",
  "SoldByTrader": "Sold by {0} LL {1}",
  "BarterOffer": "(barter)",
  "OfferUnlockedBy": "(unlocked by {0})"
}
```

Missing keys fall back to the built-in English text. A file with invalid JSON is skipped with a warning in the server log.

## Build

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

```powershell
dotnet build ExpandedTaskText/ExpandedTaskText.csproj -c Release
```

Output: `ExpandedTaskText/bin/Release/ExpandedTaskText/`.

If your local SPT installation is in a custom folder, pass `-p:TarkovDir=D:\YourSPT\` to auto-copy the build into `SPT_Runtime/user/mods/ExpandedTaskText/`.

## Credits

- **CJ** — Original creator of [Expanded Task Text](https://github.com/CJ-SPT/ExpandedTaskText-CSharp)
- **FriedEngineer (robpneu)** — SPT 4.1 C# port and current maintainer
- **jero (silviohmartins)** — SPT 5.0 (EFT 1.3.5) migration, quest/Gunsmith data update, and multi-language support

## License

MIT
