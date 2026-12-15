# Quit to Main Menu 1.0.4

This update fixes hotkeys that could stay disabled after a canceled transition, duplicate status-bar subscriptions on New Game, stale confirmation clicks and character details that could disagree with the visible selection. Returning during the camera fade no longer leaves a black overlay.

The button no longer checks the disk every frame. Continue reads the newest save once per refresh and disables itself when the corresponding save is missing. Portrait cleanup now groups repeated sprite scans. The plugin also releases generated sprites on return and avoids redrawing equipment before the menu player has a character.

Legacy uncompressed SILC archives now use their original compression flag when the filename hash is absent. Archives with a hash keep the game's existing validation. This resolves the repeated `compressed stored but never retrieved` message for the legacy sample character without changing archive files.

A damaged startup snapshot or failed mod capture cancels the return before the run is replaced. Recovery checks the restored player, run ID, mod data and delayed load callbacks. If recovery fails, the game reports the retained recovery file. Keep its matching companion alongside it.

## Installation

Close Silverpine and extract `QuitToMainMenu-1.0.4.zip` into the game directory. Keep a single copy of the DLL in `BepInEx/plugins/QuitToMainMenu/`. Requires Silverpine 1.7.3, BepInEx 5 and [ModdingTools 1.12.1 or newer](https://github.com/Silverpine-Modding/Silverpine-Saelac-Modding-Tools/releases/latest).

## Verification

653 isolated checks passed with ModdingTools 1.15.0. The core suite passed 255 checks, the installed mod suite passed 260 and the character-switch suite passed 138. These include fresh launches starting with Continue, explicit Load, NPC memory isolation, all eight menu tabs, four resolutions, recovery failures and starting equipment for all six built-in characters and the sample custom character. Tests used a temporary profile and skipped inference setup. The release DLL excludes the test harness.
