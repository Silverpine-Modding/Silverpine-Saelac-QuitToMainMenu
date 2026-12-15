using System;
using System.Collections;
using System.IO;
using HarmonyLib;
using Silverpine.ModdingTools;
using UnityEngine;

namespace Silverpine.QuitToMainMenu;

/// <summary>Session notifications for mods with state outside native or ModdingTools saves.</summary>
public static class MenuReturnEvents
{
    public static bool IsReturning => SessionReturn.Busy;
    public static event Action? Returning;
    public static event Action? Returned;
    internal static void Notify(bool finished)
    {
        Delegate[] callbacks = (finished ? Returned : Returning)?.GetInvocationList() ?? Array.Empty<Delegate>();
        foreach (Action callback in callbacks)
        {
            // A pre-transition failure aborts before tearing down the old world.
            // A notification after restoration must not invalidate a good world.
            if (!finished) callback();
            else try { callback(); } catch (Exception e) { Plugin.Log.LogError(e); }
        }
    }
}

internal static class SessionReturn
{
    internal static bool Busy { get; private set; }
    internal static bool RestoringStartup { get; private set; }
    internal static bool HasReturned { get; private set; }
    internal static bool ReturnedMenuOpen { get; private set; }
    internal static bool BlockPlayerInput { get; private set; }
    internal static string NextRunId { get; private set; } = "";
    internal static string? StartupPath { get; private set; }
    private static bool captureAttempted;
    private static string? startupHash;
    private static bool playerRestored;
    private const int SettleFrames = 15; // Player.Deserialize resets its input counter after ten frames.

    internal static void MenuClosed()
    {
        ReturnedMenuOpen = false;
        BlockPlayerInput = false;
    }
    internal static void PlayerPropertiesApplied() => playerRestored = true;

    internal static void CaptureStartup()
    {
        if (captureAttempted || Busy || MainMenuUI.Instance == null || !MainMenuUI.Instance.IsOpen()) return;
        captureAttempted = true;
        string? path = null;
        try
        {
            path = Snapshots.CreatePath("startup");
            Snapshots.CaptureStartup(path);
            startupHash = Snapshots.Fingerprint(path);
            StartupPath = path;
            Plugin.Log.LogInfo("Captured clean startup world before the first run.");
        }
        catch (Exception e)
        {
            Snapshots.Delete(path);
            Plugin.Log.LogError("Quit to Main Menu disabled for this session: startup capture failed. " + e);
        }
    }

    internal static bool CanReturn => MainMenuUI.Instance != null && !MainMenuUI.Instance.IsOpen() && ReadyForReturn;

    // This is evaluated every frame while a tab is open. Check files only on confirmation.
    internal static bool ReadyForReturn => !Busy && StartupPath != null && !SerializationManager.loadingSave &&
        Player.Instance != null && SaveUI.Instance != null && PauseMenuManager.Instance != null &&
        BlackScreen.Instance != null && !BlackScreen.Instance.IsActive() &&
        ActionQueue.Instance != null && !ActionQueue.Instance.turnBeingProcessed &&
        !ActionQueue.Instance.processTurnRequested && !NeuralNPC.npcFunctionsBeingInvoked &&
        DialogBox.Instance != null && !DialogBox.Instance.isOpen &&
        !SaveUI.Instance.IsSavingBlocked() && InventoryModTools.ActiveToolId == null &&
        !PauseMenuManager.Instance.exclusiveMode;

    internal static IEnumerator Return()
    {
        if (!CanReturn) yield break;
        string originalId = (string)Native.RunId.GetValue(SaveUI.Instance);
        Busy = true;
        string? recovery = null;
        bool retainRecovery = false;
        try
        {
            Exception? failure = null;
            IEnumerator? fade = null;
            try
            {
                if (Snapshots.Fingerprint(StartupPath!) != startupHash)
                    throw new InvalidDataException("The startup snapshot changed. Restart Silverpine before returning to the menu.");
                recovery = Snapshots.CreatePath("recovery");
                Snapshots.SaveRecovery(recovery);
                MenuReturnEvents.Notify(false);
                PauseMenuManager.Instance.Close();
                if (DialogBox.Instance.isOpen || PauseMenuManager.Instance.open)
                    throw new InvalidOperationException("The pause menu could not be closed safely.");
                // Let native SetInputBlock(false) notify the hotkeys before
                // forcing input off for the transition. The turn guard is already on.
                BlockPlayerInput = true;
                fade = BlackScreen.Instance.FadeInCoroutine();
            }
            catch (Exception e) { failure = e; }

            // Keep exceptions from the nested fade inside the same transaction.
            while (fade != null)
            {
                try { if (!fade.MoveNext()) break; }
                catch (Exception e) { failure = e; break; }
                yield return fade.Current;
            }
            if (failure == null)
            {
                retainRecovery = true;
                RestoringStartup = true;
                try
                {
                    PrepareReplacement();
                    var menu = MainMenuUI.Instance;
                    menu.GetComponent<CanvasGroup>().interactable = false;
                    menu.transform.parent.gameObject.SetActive(true);
                    menu.otherUI.gameObject.SetActive(false);
                    NextRunId = Guid.NewGuid().ToString();
                    Snapshots.Load(StartupPath!);
                    VerifyIdentity(NextRunId);
                }
                catch (Exception e) { failure = e; }
            }
            if (failure == null)
            {
                using var delayed = new SerializationErrors();
                for (int frame = 0; frame < SettleFrames; frame++) yield return null;
                try
                {
                    delayed.ThrowIfAny();
                    VerifyIdentity(NextRunId);
                    ModSaveData.ResetForNewGame(); // Detach the temporary snapshot path as well.
                    delayed.ThrowIfAny();
                    MenuPresentation.Open();
                    Compatibility.PrepareAnotherNewGame();
                    ReturnedMenuOpen = HasReturned = true;
                    RestoringStartup = false;
                    retainRecovery = false;
                    MenuReturnEvents.Notify(true);
                    Plugin.Log.LogInfo("Returned to main menu with a fresh startup identity: " + NextRunId);
                }
                catch (Exception e) { failure = e; }
            }
            if (failure == null) yield break; // CameraPanCoroutine handles the fade out.

            RestoringStartup = false;
            Plugin.Log.LogError("Return to menu failed: " + failure);
            if (retainRecovery)
            {
                Exception? recoveryFailure = null;
                try
                {
                    SerializationManager.loadingSave = false;
                    PrepareReplacement();
                    MenuPresentation.Abort();
                    playerRestored = false;
                    Snapshots.Load(recovery!);
                    if (!playerRestored) throw new InvalidDataException("Recovery player initialization failed.");
                    VerifyIdentity(originalId);
                }
                catch (Exception e) { recoveryFailure = e; }
                finally { SerializationManager.loadingSave = false; }
                if (recoveryFailure == null)
                {
                    using var delayed = new SerializationErrors();
                    for (int frame = 0; frame < SettleFrames; frame++) yield return null;
                    try
                    {
                        delayed.ThrowIfAny();
                        VerifyIdentity(originalId);
                    }
                    catch (Exception e) { recoveryFailure = e; }
                }
                if (recoveryFailure == null)
                {
                    retainRecovery = false;
                    Plugin.Log.LogWarning("Restored the pre-return recovery snapshot.");
                }
                else
                {
                    Plugin.Log.LogError("Recovery snapshot retained at " + recovery + ": " + recoveryFailure);
                    failure = recoveryFailure;
                }
            }
            else PauseMenuManager.Instance.Close();

            if (fade != null) yield return BlackScreen.Instance.FadeOutCoroutine();
            string message = retainRecovery ? "Could not restore the run. Recovery snapshot: " + recovery
                : "Could not return to the main menu. Your current run was kept.";
            DialogBox.Instance.DisplayExceptionDialog(message, null, failure);
        }
        finally
        {
            RestoringStartup = false;
            NextRunId = "";
            BlockPlayerInput = ReturnedMenuOpen;
            Busy = false;
            if (!retainRecovery) Snapshots.Delete(recovery);
        }
    }

    private static void PrepareReplacement()
    {
        ActionQueue.Instance.StopAllCoroutines();
        ActionQueue.Instance.processTurnRequested = false;
        ActionQueue.Instance.ensureNoZeroFrameTurnRequested = false;
        SaveUI.Instance.StopAllCoroutines();
        MainMenuUI.Instance.StopAllCoroutines();
        Compatibility.RemoveRetiredPlayerCallbacks();
    }

    private static void VerifyIdentity(string expected)
    {
        if (Player.Instance == null || (string)Native.RunId.GetValue(SaveUI.Instance) != expected)
            throw new InvalidOperationException("Snapshot did not restore the expected player and run ID.");
    }

    internal static void Shutdown() => Snapshots.Delete(StartupPath);
}

internal static class Compatibility
{
    private static readonly System.Reflection.FieldInfo CreationHandlers =
        AccessTools.Field(typeof(MainMenuUI), "OnCharacterCreationFinished");
    private static readonly Lazy<Type?> Loadout = new(() => FindOptionalType("SilverpineMods.StartingInventory.NewCharacterLoadoutPatch"));
    private static readonly Lazy<Type?> Selector = new(() => FindOptionalType("SilverpineMods.QOLCharSelector.CharacterSelectionListController"));
    internal static void RemoveRetiredPlayerCallbacks()
    {
        // Player.Start attaches an anonymous handler but OnDestroy never detaches
        // it. Replaying character creation after a load otherwise calls old players.
        var handlers = CreationHandlers.GetValue(MainMenuUI.Instance) as Action;
        if (handlers == null) return;
        foreach (Action handler in handlers.GetInvocationList())
            if (handler.Target is Player) handlers -= handler;
        CreationHandlers.SetValue(MainMenuUI.Instance, handlers);
    }

    internal static void PrepareAnotherNewGame()
    {
        // Starting Inventory 1.0.1 keys its one-shot guard to the retained menu.
        // Remove only this menu's entry, preserving that mod's configuration.
        try
        {
            Type? type = Loadout.Value;
            object? table = type == null ? null : AccessTools.Field(type, "handled")?.GetValue(null);
            table?.GetType().GetMethod("Remove")?.Invoke(table, new object[] { MainMenuUI.Instance });
        }
        catch (Exception e) { Plugin.Log.LogWarning("Starting Inventory could not be reset: " + e); }
    }

    internal static void RefreshCharacterList()
    {
        // The character-list mod caches native portraits which Finish unloaded.
        try
        {
            Type? selectorType = Selector.Value;
            if (selectorType == null) return;
            foreach (var component in MainMenuUI.Instance.GetComponentsInChildren(selectorType, true))
            {
                object? cache = AccessTools.Field(selectorType, "builtInSprites")?.GetValue(component);
                cache?.GetType().GetMethod("Clear")?.Invoke(cache, null);
                AccessTools.Method(selectorType, "RebuildRows")?.Invoke(component, null);
            }
        }
        catch (Exception e) { Plugin.Log.LogWarning("QOL Char Selector could not be refreshed: " + e); }
    }

    private static Type? FindOptionalType(string name)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type? type = assembly.GetType(name, false);
            if (type != null) return type;
        }
        return null;
    }
}
