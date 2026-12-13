# Quit to Main Menu 1.0.3

Fixes the `EntityMover.SetShadowToDirection` null-reference error when starting another character after returning to the main menu.

The earlier failure occurs during built-in portrait cleanup: accessing an unloaded sprite aborts character initialization, leaving the player's sprite fields unset when starting items are equipped. After returning to the menu, cleanup now gathers live portrait sprites and textures before unloading, deduplicates them, and skips stale references. The native character setup and equipment callbacks then run normally.

The runtime checks now verify that player properties were successfully applied, rather than accepting a closed menu as proof of successful character creation. A focused regression switches through all six built-in characters and the sample custom character, checks automatic equipment and every walking direction, and returns to the menu between characters.

**Requirements:** Silverpine 1.7.3, BepInEx 5, and [ModdingTools 1.12.1 or newer](https://github.com/Silverpine-Modding/Silverpine-Saelac-Modding-Tools/releases/latest).

**Installation:** Close the game, extract `QuitToMainMenu-1.0.3.zip` into the game directory, and restart. The ZIP contains `BepInEx/plugins/QuitToMainMenu/`. Keep only one copy of the plugin. Existing saves are unchanged.

**Validation:** 197 isolated runtime checks passed with the installed mod set: 78 character-switch checks plus 119 menu, Continue, save-data, custom-NPC and recovery checks. Release build: zero warnings/errors; test code excluded.
