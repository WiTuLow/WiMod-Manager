# WiMod Manager

<a href="https://github.com/WiTuLow/WiMod-Manager/releases/latest"><img src="images/download.png" alt="Download here" width="260"></a>

A replacement for the Mod Manager menu in [Sea Power](https://store.steampowered.com/app/1286220/), with a way to share mod lists with friends.

- See the mods in use as an ordered list, and drag to reorder them
- Search and filter all installed mods, with warnings for missing requirements and other game versions
- See which mods a mod needs, by name, and turn them on or download them from the same place
- Share the mods you use, or a saved profile, as a code or with Steam friends who are in the game
- See what a friend's list would change, then save it as a profile or switch to it
- Restart the game automatically when a code mod is turned on or off

## Screenshots

The mods you use, in order, with your saved profiles next to them:

![The mods in use, saved profiles and details of the selected mod](images/mods-in-use.jpg)

All your installed mods, with search and filters:

![All installed mods with checkboxes, search and filters](images/all-mods.jpg)

A friend's code shows what would change before you use it:

![A shared profile compared with the mods in use](images/friends-mods.jpg)

## Install

1. Subscribe to [Keel](https://steamcommunity.com/sharedfiles/filedetails/?id=3835527459) on the Steam Workshop. Its setup installs BepInEx, which Sea Power needs to load code mods.
2. Close Sea Power and run `KeelSetup.exe` once. It is in your Steam library, in `steamapps\workshop\content\1286220\3835527459`.
3. Download the latest zip from [Releases](https://github.com/WiTuLow/WiMod-Manager/releases) and put `WiModManager.dll` in `BepInEx\plugins` in the game folder.
4. Start the game and open Mod Manager.

Already have BepInEx 5? Skip steps 1 and 2.

To get the game's own menu back, untick WiMod Manager in the mod list and press Accept.

## What it does on your PC

- Downloads mods only through the Steam Workshop: a friend's list after you confirm it, or one needed mod when you press Get it. This subscribes you to them, and you stay subscribed until you unsubscribe in Steam.
- Accepts only Workshop items made for Sea Power. Those mods can run code, so use lists from people you trust.
- Turning on a mod also turns on the installed mods it needs. Untick "Auto turn on mod dependencies" to stop that.
- Names the mods that run code before you accept a change.
- Shares your mod list through your Steam status only while sharing is on. Steam friends can see it then, and people in the same Steam lobby may be able to as well. It stays on when you leave the menu, until you stop it, apply changes or close the game.
- Changes the mod list and profiles in the game's `usersettings.ini`.
- Adds a small folder, `Sea Power_Data\StreamingAssets\WiModManager`, so it appears in the mod list.
- Starts a hidden command window to reopen the game after a restart.

## For developers: build it yourself

You don't need this to use the mod. It turns the source code here into `WiModManager.dll`.

Needs Windows, an installed copy of Sea Power with BepInEx, and the Visual Studio 2022 Build Tools.

```powershell
.\build.ps1 -Game "C:\Program Files (x86)\Steam\steamapps\common\Sea Power"
```

The result is `bin\WiModManager.dll`, and the folder for the Steam Workshop in `bin\workshop`. The same source, compiler and game version always give exactly the same file.

## Made with AI

This mod was made with Claude, an AI assistant by Anthropic, which wrote the code. WiTuLow came up with the mod, decides how it works and tests it in the game.

This is a fan project and is not affiliated with Triassic Games or MicroProse.
