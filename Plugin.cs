using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Silverpine.QuitToMainMenu;

[BepInPlugin(Guid, Name, Version)]
[BepInDependency(Silverpine.ModdingTools.Plugin.PluginGuid, "1.12.1")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string Guid = "Saelac.Silverpine.QuitToMainMenu";
    public const string Name = "Quit to Main Menu";
    public const string Version = "1.0.4";
    internal static ManualLogSource Log = null!;

    private void Awake()
    {
        Log = Logger;
#if RUNTIME_TESTS
        RuntimeProbe.Install();
#endif
        new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
        Application.quitting += SessionReturn.Shutdown;
        Log.LogInfo("Quit to Main Menu installed; native save-load lifecycle and ModdingTools 1.12.1 integration enabled.");
    }
    // Silverpine destroys the bootstrap plugin host. Process-wide patches remain installed.
}

[HarmonyPatch(typeof(InventoryUI), "Start")]
internal static class InventoryReadyPatch
{
    private static void Postfix(InventoryUI __instance)
    {
        if (__instance.GetComponent<ReturnController>() == null)
            __instance.gameObject.AddComponent<ReturnController>().Initialize(__instance);
    }
}

// These execute when the enumerator is created, before the first fade, season change,
// loadout patch, or load. Never capture a played world as the startup baseline.
[HarmonyPatch(typeof(MainMenuUI), "FinishCharacterCreationCoroutine")]
internal static class CaptureNewGamePatch
{
    [HarmonyPriority(Priority.First)]
    [HarmonyBefore("Saelac.Silverpine.StartingInventory")]
    private static void Prefix() => SessionReturn.CaptureStartup();
}

[HarmonyPatch(typeof(SaveUI), "Load")]
internal static class CaptureBeforeLoadPatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix() => SessionReturn.CaptureStartup();
}

[HarmonyPatch(typeof(MainMenuUI), "Finish")]
internal static class MenuFinishPatch
{
    [HarmonyPriority(Priority.First)]
    private static bool Prefix() => !SessionReturn.RestoringStartup;
    private static void Postfix()
    {
        if (!SessionReturn.RestoringStartup) MenuPresentation.ReleasePortraits();
    }
}

[HarmonyPatch(typeof(SaveUI), nameof(SaveUI.Deserialize))]
internal static class FreshIdentityPatch
{
    // Runs before native load-completion events and mod identity refreshes.
    private static void Postfix(SaveUI __instance)
    {
        if (SessionReturn.RestoringStartup)
            Native.RunId.SetValue(__instance, SessionReturn.NextRunId);
    }
}

[HarmonyPatch(typeof(CharacterField), nameof(CharacterField.UnloadAllSprites))]
internal static class ReturnedPortraitCleanupPatch
{
    private static bool Prefix()
    {
        if (!SessionReturn.HasReturned) return true;
        MenuPresentation.UnloadRestoredPortraits();
        return false;
    }
}

[HarmonyPatch(typeof(CustomNPCManager), "SpawnInNPCs")]
internal static class DeferMenuNpcSpawningPatch
{
    // Restoring the pristine world fires the normal load-completion event. The
    // original startup menu has no spawned custom NPCs yet; let the next New Game
    // or actual save load use the player's current enabled/disabled definitions.
    // Otherwise New Game registers those same NPCs twice in NeuralNPC.neuralNPCs.
    [HarmonyPriority(Priority.First)]
    private static bool Prefix() => !SessionReturn.RestoringStartup;
}

[HarmonyPatch(typeof(MiniResourcesUI), "Subscribe")]
internal static class StatusSubscriptionPatch
{
    // A real load subscribes during Deserialize. New Game subscribes when
    // character creation finishes, so the intermediate menu needs neither.
    private static bool Prefix() => !SessionReturn.RestoringStartup;
}

[HarmonyPatch(typeof(Player), "UpdateClothedSprite")]
internal static class StartupAppearancePatch
{
    // Some equipment mods request a redraw in a delayed load callback. The
    // startup player has no appearance until native character setup runs.
    private static bool Prefix(Player __instance) =>
        !SessionReturn.RestoringStartup || __instance != Player.Instance;
}

// Silverpine rereads SILC archives to restore portraits. Pre-1.7 archives
// can use a legacy compression flag instead of a filename hash. Adapt
// only that field read, leaving the native decoder and hash validation intact.
[HarmonyPatch(typeof(SILCFile), nameof(SILCFile.Deserialize))]
internal static class LegacyArchivePatch
{
    private static readonly AccessTools.FieldRef<VersionSafeStorage, Dictionary<string, object>> Fields =
        AccessTools.FieldRefAccess<VersionSafeStorage, Dictionary<string, object>>("storage");

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var getInt = AccessTools.Method(typeof(VersionSafeStorage), nameof(VersionSafeStorage.GetInt));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(getInt))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = AccessTools.Method(typeof(LegacyArchivePatch), nameof(ReadArchiveInt));
            }
            yield return instruction;
        }
    }

    private static int ReadArchiveInt(VersionSafeStorage storage, string name, int fallback)
    {
        var fields = Fields(storage);
        if (name == "hash" && !fields.ContainsKey(name) &&
            fields.TryGetValue("compressed", out var flag) && flag is false &&
            fields.TryGetValue("version", out var version) && version is string release &&
            release.StartsWith("Release ", StringComparison.Ordinal) &&
            System.Version.TryParse(release.Substring("Release ".Length), out var parsed) &&
            parsed.Major == 1 && parsed.Minor < 7)
        {
            storage.GetBool("compressed", false);
            return fallback;
        }
        return storage.GetInt(name, fallback);
    }
}

[HarmonyPatch(typeof(MainMenuUI), nameof(MainMenuUI.Close))]
internal static class MenuClosedPatch
{
    [HarmonyPriority(Priority.Last)]
    private static void Prefix(MainMenuUI __instance, bool __runOriginal)
    {
        // Release the override before Close decrements its own input count.
        if (__runOriginal && SessionReturn.ReturnedMenuOpen && __instance.IsOpen()) SessionReturn.MenuClosed();
    }
}

[HarmonyPatch(typeof(MainMenuUI), "SetPlayerProperties")]
internal static class RestoredPlayerPatch
{
    // Finish catches and reports failures internally. A load that returned
    // normally is not enough to prove that the recovery player was restored.
    private static void Postfix(bool __runOriginal)
    {
        if (__runOriginal) SessionReturn.PlayerPropertiesApplied();
    }
}

[HarmonyPatch(typeof(Player), nameof(Player.IsInputBlocked))]
internal static class MenuInputPatch
{
    private static void Postfix(ref bool __result)
    {
        // Player.Deserialize resets its counter ten frames later. A visible returned
        // menu must remain modal even if that delayed callback is still pending.
        if (SessionReturn.BlockPlayerInput) __result = true;
    }
}

[HarmonyPatch(typeof(ActionQueue), nameof(ActionQueue.ProcessTurn))]
internal static class MenuTurnPatch
{
    private static bool Prefix() => !SessionReturn.Busy && !SessionReturn.ReturnedMenuOpen;
}

internal static class Native
{
    internal static readonly System.Reflection.FieldInfo RunId = AccessTools.Field(typeof(SaveUI), "runID");
    internal static T Field<T>(object instance, string name) => (T)AccessTools.Field(instance.GetType(), name).GetValue(instance);
    internal static void Set(object instance, string name, object? value) => AccessTools.Field(instance.GetType(), name).SetValue(instance, value);
    internal static object? Call(object instance, string name, params object[] args) => AccessTools.Method(instance.GetType(), name).Invoke(instance, args);
}
