using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Silverpine.QuitToMainMenu;

internal static class MenuPresentation
{
    private static GameObject? portraitOwner;
    private static readonly List<CustomContentDefinition_PlayerCharacter> claimed = new();
    private static readonly System.Reflection.FieldInfo PendingPortraits = AccessTools.Field(typeof(CharacterField), "toUnload");
    private static readonly AccessTools.FieldRef<CharacterField, Sprite?> LoadedSprite =
        AccessTools.FieldRefAccess<CharacterField, Sprite?>("loadedSprite");

    internal static void Abort()
    {
        var menu = MainMenuUI.Instance;
        // The native Close releases an input block that may not yet exist.
        menu.transform.parent.gameObject.SetActive(false);
        menu.otherUI.gameObject.SetActive(true);
        ReleasePortraits();
        UnloadRestoredPortraits();
    }

    internal static void Open()
    {
        MainMenuUI menu = MainMenuUI.Instance;
        menu.StopAllCoroutines();
        menu.transform.parent.gameObject.SetActive(true);
        menu.otherUI.gameObject.SetActive(false);
        // Leaving during the camera pan's loop fade stops its coroutine with
        // the separate menu curtain still enabled. Begin each visit clear.
        if (BlackScreen.MainMenuInstance != null)
            BlackScreen.MainMenuInstance.GetComponent<Image>().enabled = false;
        SetGroup(menu.transform.Find("StartMenu").GetComponent<CanvasGroup>(), true);
        SetGroup(menu.transform.Find("CharacterCreation").GetComponent<CanvasGroup>(), false);
        RestorePortraits(menu);
        menu.characterSelectionUI.SetIndex(0);
        // Deserialize overwrites the backing fields. The retained controls
        // don't raise change events when the selection or text stays the same.
        var selected = Native.Field<MultiButtonSelectionUI>(menu, "sexSelectionUI").GetSelected();
        if (selected != null) Native.Call(menu, "SetSex", selected.GetComponent<SexTag>().sex);
        Native.Set(menu, "playerName", Native.Field<TMP_InputField>(menu, "nameInputField").text);
        Native.Field<Toggle>(menu, "disableNeedsToggle").isOn = false;
        menu.disableNeeds = false;
        RefreshContinue(menu);
        SaveUI.Instance.StartLoadOnlyMode();
        // Close() will release exactly this block when starting/loading a run.
        Native.Set(Player.Instance, "inputBlockCount", 1);
        ActionQueue.Instance.processTurnRequested = false;
        menu.StartCoroutine((IEnumerator)Native.Call(menu, "CameraPanCoroutine", Camera.main)!);
        Compatibility.RefreshCharacterList();
        SetGroup(menu.GetComponent<CanvasGroup>(), true);
    }

    private static void SetGroup(CanvasGroup group, bool visible)
    {
        group.alpha = visible ? 1 : 0;
        group.blocksRaycasts = visible;
        // Native New Game/Back only toggle alpha and raycasts, not interactable.
        group.interactable = true;
    }

    private static void RestorePortraits(MainMenuUI menu)
    {
        ReleasePortraits();
        if (portraitOwner == null)
        {
            portraitOwner = new GameObject("QuitToMainMenu Portrait Owner");
            portraitOwner.transform.SetParent(menu.transform, false);
        }
        var unload = (List<CharacterField>)PendingPortraits.GetValue(null);
        var images = new List<Image>();
        using var batch = new PortraitCleanupBatch();
        foreach (CharacterField field in menu.characterSelectionUI.GetComponentsInChildren<CharacterField>(true))
        {
            Sprite? portrait;
            if (field.customCharacter)
            {
                if (!CustomContentDefinition_PlayerCharacter.loaded.TryGetValue(field.defaultCharacterName, out var definition)) continue;
                try
                {
                    // Parallel Definition Loader replaces this pair with a preview-only load.
                    definition.ClaimLargeAssets(portraitOwner);
                    claimed.Add(definition);
                }
                catch
                {
                    // The native loader adds its owner before reading the archive.
                    if (Native.Field<List<GameObject>>(definition, "largeAssetUsers").Contains(portraitOwner))
                        definition.ReleaseLargeAssets(portraitOwner);
                    throw;
                }
                portrait = definition.assets.dialogSprite;
                // Same image chosen by the game's CustomContentDefinition_PlayerCharacter.Load.
                field.GetComponentsInChildren(true, images);
                if (images.Count > 1) images[1].sprite = portrait;
                else Plugin.Log.LogWarning("Missing portrait image for " + field.defaultCharacterName);
            }
            else
            {
                portrait = Resources.Load<Sprite>("Sprites/Player/sprite_player_" + field.defaultCharacterName.ToLowerInvariant() + "_big");
                field.transform.Find("CharacterSprite").GetComponent<Image>().sprite = portrait;
                LoadedSprite(field) = portrait;
                if (!unload.Contains(field)) unload.Add(field);
            }
        }
    }

    internal static void ReleasePortraits()
    {
        if (claimed.Count == 0) return;
        using var batch = new PortraitCleanupBatch();
        foreach (var definition in claimed)
        {
            try { definition.ReleaseLargeAssets(portraitOwner); }
            catch (System.Exception e) { Plugin.Log.LogWarning("Could not release portrait " + definition.customContentName + ": " + e); }
        }
        claimed.Clear();
    }

    internal static void UnloadRestoredPortraits()
    {
        var pending = (List<CharacterField>)PendingPortraits.GetValue(null);
        if (pending.Count == 0) return;
        var sprites = new HashSet<Sprite>();
        var textures = new HashSet<Texture2D>();
        // Unloading a texture can invalidate other sprites backed by it. Gather
        // live resources before unloading anything, and tolerate stale menu rows.
        foreach (CharacterField field in pending)
        {
            if (field == null) continue;
            Sprite? sprite = LoadedSprite(field);
            if (sprite != null)
            {
                sprites.Add(sprite);
                if (sprite.texture != null) textures.Add(sprite.texture);
            }
            LoadedSprite(field) = null;
        }
        pending.Clear();
        foreach (Sprite sprite in sprites)
            if (sprite != null) Resources.UnloadAsset(sprite);
        foreach (Texture2D texture in textures)
            if (texture != null) Resources.UnloadAsset(texture);
    }

    private static void RefreshContinue(MainMenuUI menu)
    {
        Button button = Native.Field<Button>(menu, "continueButton");
        button.interactable = false;
        var preview = button.GetComponent<ContinuePreviewImageHandler>();
        if (preview != null) preview.enabled = false;
        try
        {
            // The two public preview getters each read and sort every save,
            // including its thumbnail. Resolve the native slot just once.
            var slot = Native.Call(SaveUI.Instance, "GetNewestSaveSlotData");
            if (slot != null)
            {
                string file = Native.Field<string>(slot, "fileName") + ".sav";
                button.interactable = File.Exists(Path.Combine(Application.persistentDataPath, "Saves", file)) ||
                    File.Exists(Path.Combine(Application.persistentDataPath, file));
            }
            if (preview == null) return;
            var target = Native.Field<CanvasGroupFader>(preview, "target");
            target.FadeOut();
            var image = target.transform.GetChild(0).GetComponent<Image>();
            Sprite old = image.sprite;
            image.sprite = null;
            if (old != null)
            {
                Object.Destroy(old.texture);
                Object.Destroy(old);
            }
            var description = target.transform.GetChild(1).GetComponent<TextMeshProUGUI>();
            description.text = "";
            if (!button.interactable || slot == null) return;
            description.text = Native.Field<string>(slot, "description");
            image.sprite = (Sprite?)Native.Call(SaveUI.Instance, "GetSaveDescriptionImageSprite", slot);
            preview.enabled = image.sprite != null;
        }
        catch (System.Exception e)
        {
            Plugin.Log.LogWarning("Could not refresh the Continue preview: " + e);
        }
    }
}

// Native Claim/Release scans every loaded sprite against every character.
// Defer those scans only within our synchronous menu loops. Preview loaders
// that never request cleanup do not trigger an extra sweep.
[HarmonyPatch(typeof(CustomPlayerCharacterDefinitionSpriteLoader), nameof(CustomPlayerCharacterDefinitionSpriteLoader.DestroyOrphaned))]
internal sealed class PortraitCleanupBatch : System.IDisposable
{
    private static int depth;
    private static bool requested;
    internal PortraitCleanupBatch() => depth++;
    private static bool Prefix()
    {
        if (depth == 0) return true;
        requested = true;
        return false;
    }
    public void Dispose()
    {
        if (--depth != 0 || !requested) return;
        requested = false;
        CustomPlayerCharacterDefinitionSpriteLoader.DestroyOrphaned();
    }
}
