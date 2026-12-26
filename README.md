# WiMod Manager

A replacement for the Mod Manager menu in [Sea Power](https://store.steampowered.com/app/1286220/), with a way to share mod lists with friends.

- See the mods in use as an ordered list, and drag to reorder them
- Search and filter all installed mods, with warnings for missing requirements and other game versions
- Share the mods you use, or a saved profile, as a code or with Steam friends who are in the game
- See what a friend's list would change, then save it as a profile or switch to it
- Restart the game automatically when a code mod is turned on or off

## Install

WiMod Manager needs BepInEx 5. [Keel](https://steamcommunity.com/sharedfiles/filedetails/?id=3835527459) can set it up for you.

1. Close Sea Power.
2. Put `WiModManager.dll` in `BepInEx\plugins` in the game folder.
3. Start the game and open Mod Manager.

To get the game's own menu back, untick WiMod Manager in the mod list and press Accept.

## What it does on your PC

- Downloads mods only through the Steam Workshop, and only after you confirm the list. This subscribes you to them.
- Accepts only Workshop items made for Sea Power. Those mods can run code, so use lists from people you trust.
- Shares your mod list through your Steam status only while sharing is on.
- Changes the mod list and profiles in the game's `usersettings.ini`.
- Adds a small folder, `Sea Power_Data\StreamingAssets\WiModManager`, so it appears in the mod list.
- Starts a hidden command window to reopen the game after a restart.

## Build

Needs Windows and an installed copy of Sea Power with BepInEx. It uses the C# compiler that comes with Windows.

```powershell
.\build.ps1 -Game "C:\Program Files (x86)\Steam\steamapps\common\Sea Power"
```

The result is `bin\WiModManager.dll`.

This is a fan project and is not affiliated with Triassic Games or MicroProse.
