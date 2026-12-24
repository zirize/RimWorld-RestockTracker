# Restock Tracker

![Preview](About/Preview.png)

Keeps track of the settlements you have traded with and when each one restocks, and of when your allies can be called again over the comms console.

## Features

- **Trade settlements (Factions tab):** every settlement whose trade window you have opened, with its faction, the days until it restocks (or "Restocked"), and its distance. Click a row to jump to it on the world map.
- **Console calls (Factions tab):** the days until each faction can be asked again for a trade caravan or an orbital trader, or what is blocking the call.
- **Notices:** a letter when a settlement restocks or an ally can be called again. Right-click to dismiss it. In the mod settings you can choose a persistent alert instead, or no notice.

## Compatibility

- RimWorld 1.7. Requires [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077).
- **Safe to add or remove at any time.** It reads what the game already saves and adds nothing to your save, so settlements you visited before installing it are listed too.
- Do not use together with Restock Notification: this mod replaces it.
- The console call waits are the game's own (4 days for a caravan, 15 days for an orbital trader). If another mod changes them, the days shown here will not match.

Languages: English, Korean.

## Get it

Steam Workshop: https://steamcommunity.com/sharedfiles/filedetails/?id=3861318480

To install by hand, copy `About/`, `Assemblies/` and `Languages/` into `RimWorld/Mods/RestockTracker/`. The built DLL is included.

## Build

You need the .NET SDK (8 or later). RimWorld and Harmony references come from NuGet.

```bash
dotnet build Source/RestockTracker.csproj -c Release -p:RimWorldDir=/path/to/RimWorld   # writes Assemblies/RestockTracker.dll
tools/deploy.sh /path/to/RimWorld                                            # builds and copies the mod into Mods/RestockTracker
```

`tools/deploy.sh` expects the SDK in `~/.dotnet` or on the `PATH`, and replaces the whole `Mods/RestockTracker` folder.

## License

MIT, see [LICENSE](LICENSE).
