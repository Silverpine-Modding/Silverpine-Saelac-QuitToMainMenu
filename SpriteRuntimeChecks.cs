#if RUNTIME_TESTS
using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Silverpine.QuitToMainMenu;

internal static partial class RuntimeProbe
{
    private static Exception? spriteFailure;

    private static void TracePortraitUnload(Exception? __exception)
    {
        if (__exception != null)
        {
            spriteFailure = __exception;
            report.Add("PORTRAIT UNLOAD: " + __exception);
            Plugin.Log.LogError("PORTRAIT UNLOAD: " + __exception);
        }
    }

    private static void TraceProperties(MainMenuUI __instance)
    {
        string line = $"PROPERTIES: character={Native.Field<string>(__instance, "defaultCharacterName")}, " +
            $"custom={Native.Field<bool>(__instance, "customCharacter")}, restoring={SessionReturn.RestoringStartup}";
        report.Add(line);
        Plugin.Log.LogInfo(line);
    }
    private static void TraceFinish()
    {
        string line = $"FINISH: restoring={SessionReturn.RestoringStartup}, busy={SessionReturn.Busy}";
        report.Add(line);
        Plugin.Log.LogInfo(line);
    }

    private static void RecordShadowFailure(EntityMover __instance, int direction, Exception? __exception)
    {
        if (__exception == null) return;
        spriteFailure = __exception;
        var player = Player.Instance;
        report.Add($"SHADOW FAILURE: direction={direction}, currentPlayer={__instance == player.entityMover}, " +
            $"small={player.smallSprite}, nude={player.nudeSmallSprite}, up={__instance.upSprite}, " +
            $"down={__instance.downSprite}, fallback={__instance.nonDirectionalSprite}");
        report.Add(__exception.ToString());
    }

    private static IEnumerator CheckSpriteSwitching()
    {
        deadline = Time.realtimeSinceStartup + 600;
        var diagnostics = new Harmony(Plugin.Guid + ".sprite-tests");
        diagnostics.Patch(AccessTools.Method(typeof(EntityMover), nameof(EntityMover.SetShadowToDirection)),
            finalizer: new HarmonyMethod(typeof(RuntimeProbe), nameof(RecordShadowFailure)));
        diagnostics.Patch(AccessTools.Method(typeof(MainMenuUI), "Finish"),
            prefix: new HarmonyMethod(typeof(RuntimeProbe), nameof(TraceFinish)));
        diagnostics.Patch(AccessTools.Method(typeof(MainMenuUI), "SetPlayerProperties"),
            prefix: new HarmonyMethod(typeof(RuntimeProbe), nameof(TraceProperties)));
        diagnostics.Patch(AccessTools.Method(typeof(CharacterField), nameof(CharacterField.UnloadAllSprites)),
            finalizer: new HarmonyMethod(typeof(RuntimeProbe), nameof(TracePortraitUnload)));
        diagnostics.Patch(AccessTools.Method(typeof(CustomContentDefinition_PlayerCharacter), nameof(CustomContentDefinition_PlayerCharacter.PurgeAllLargeAssets)),
            finalizer: new HarmonyMethod(typeof(RuntimeProbe), nameof(TracePortraitUnload)));
        foreach (var npc in CustomContentDefinition_NPC.loaded.Values) npc.enabled = false;
        var menu = MainMenuUI.Instance;
        var rows = menu.characterSelectionUI.GetComponentsInChildren<CharacterField>(true);
        report.Add("Characters: " + string.Join(", ", rows.Select(f => f.defaultCharacterName)));
        foreach (var row in rows)
        {
            spriteFailure = null;
            int previousProperties = appliedPlayerProperties;
            Native.Field<Button>(menu, "newGameButton").onClick.Invoke();
            menu.characterSelectionUI.SetIndex(row.transform.GetSiblingIndex());
            Native.Field<TMP_InputField>(menu, "nameInputField").text = "SpriteTest";
            Native.Field<Button>(menu, "finishButton").onClick.Invoke();
            while (menu.IsOpen()) yield return null;
            while (BlackScreen.Instance.IsActive()) yield return null;
            yield return Frames(20);
            Check(appliedPlayerProperties == previousProperties + 1,
                "Character initialization completes: " + row.defaultCharacterName);
            Check(spriteFailure == null, "Starting items equip without a shadow exception: " + row.defaultCharacterName);
            CheckHud();
            var player = Player.Instance;
            var mover = player.entityMover;
            report.Add($"SPRITES {row.defaultCharacterName}: small={player.smallSprite}, nude={player.nudeSmallSprite}, " +
                $"up={mover.upSprite}, down={mover.downSprite}");
            foreach (Direction direction in new[] { Direction.Up, Direction.Down, Direction.Left, Direction.Right })
            {
                mover.HandleDirectionalSprite(direction);
                Check(player.gameObject.GetSpriteRendererExtended().sprite != null,
                    $"Visible player sprite for {row.defaultCharacterName} facing {direction}");
            }
            Check(spriteFailure == null, "All walking directions render: " + row.defaultCharacterName);
            var callbacks = Native.Field<Action>(menu, "OnCharacterCreationFinished").GetInvocationList()
                .Where(d => d.Target is Player).ToArray();
            Check(callbacks.Length == 1 && ReferenceEquals(callbacks[0].Target, player),
                "Only the live player receives starting equipment: " + row.defaultCharacterName);
            if (DialogBox.Instance.isOpen) DialogBox.Instance.CloseBox();
            yield return ReturnToMenu();
            Check(!Native.Field<Button>(menu, "continueButton").interactable, "No saves keeps Continue disabled");
        }
    }
}
#endif
