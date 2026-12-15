using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using HarmonyLib;
using Silverpine.ModdingTools;
using UnityEngine;

namespace Silverpine.QuitToMainMenu;

internal static class Snapshots
{
    internal static string CreatePath(string purpose)
    {
        string folder = Path.Combine(BepInEx.Paths.CachePath, "QuitToMainMenu");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, purpose + "-" + Guid.NewGuid().ToString("N") + ".sav");
    }

    internal static void CaptureStartup(string path)
    {
        // Use the native serializers (including prefab/filter patches), but do not
        // publish a save event for the throwaway main-menu ID or create save metadata.
        using var errors = new SerializationErrors();
        Player player = Player.Instance;
        string? originalName = player.playerName;
        try
        {
            // Startup has no named player yet; VersionSafeStorage cannot encode null
            // strings. Supply an empty name solely while serializing the menu world.
            player.playerName ??= "";
            var objects = (HashSet<GameObject>)AccessTools.Method(typeof(SerializationManager), "GetGameObjectsForSerialization").Invoke(null, null);
            byte[] world = SerializationManager.SerializeSerializable(objects);
            byte[] persistent = (byte[])AccessTools.Method(typeof(SerializationManager), "SerializePersistent").Invoke(null, null);
            errors.ThrowIfAny();
            using var stream = File.Create(path);
            using var writer = new BinaryWriter(stream);
            writer.WriteCountedByteArray(world);
            writer.WriteCountedByteArray(persistent);
        }
        finally { player.playerName = originalName; }
    }

    internal static string Fingerprint(string path)
    {
        using var stream = File.OpenRead(path);
        using var hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(stream));
    }

    internal static void SaveRecovery(string path)
    {
        using var errors = new SerializationErrors();
        // A companion file is optional when there are no mod payloads. The
        // completion event also covers that case, but isn't raised on write failure.
        bool completed = false;
        void Saved() => completed = true;
        ModSaveData.Saved += Saved;
        try { SerializationManager.Save(path); }
        finally { ModSaveData.Saved -= Saved; }
        errors.ThrowIfAny();
        if (!completed) throw new InvalidDataException("ModdingTools did not complete the recovery save.");

        // Validate both counted blocks before the current world can be replaced.
        using var reader = new BinaryReader(File.OpenRead(path));
        var stream = reader.BaseStream;
        for (int i = 0; i < 2; i++)
        {
            int length = reader.ReadInt32();
            if (length <= 0 || length > stream.Length - stream.Position)
                throw new InvalidDataException("Incomplete recovery save.");
            stream.Position += length;
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected recovery save format.");
    }

    internal static void Load(string path)
    {
        using var errors = new SerializationErrors();
        // SaveUI.Load normally owns this queue. Our snapshots bypass its UI,
        // so release the retiring world's generated sprites before loading.
        var sprites = Native.Field<List<Sprite>>(SaveUI.Instance, "spritesToDestroyOnLoad");
        foreach (Sprite sprite in sprites)
        {
            if (sprite == null) continue;
            if (sprite.texture != null) UnityEngine.Object.Destroy(sprite.texture);
            UnityEngine.Object.Destroy(sprite);
        }
        sprites.Clear();
        bool completed = false;
        void Loaded() => completed = true;
        ModSaveData.Loaded += Loaded;
        try { SerializationManager.Load(path); }
        finally { ModSaveData.Loaded -= Loaded; }
        errors.ThrowIfAny();
        if (!completed) throw new InvalidDataException("ModdingTools did not complete the snapshot load.");
    }

    internal static void Delete(string? path)
    {
        if (path == null) return;
        foreach (string suffix in new[] { "", ".moddingtools", ".moddingtools.bak" })
        {
            try { File.Delete(path + suffix); }
            catch (Exception e) { Plugin.Log.LogWarning("Could not remove temporary snapshot: " + e.Message); }
        }
    }
}

// Native serialization catches component errors and continues. Do not mistake a
// partial snapshot or partial restore for a successful session transition.
internal sealed class SerializationErrors : IDisposable
{
    private readonly List<string> errors = new();
    private static SerializationErrors? active;
    private readonly SerializationErrors? previous = active;
    internal SerializationErrors()
    {
        active = this;
        Application.logMessageReceived += Receive;
    }
    internal static void ModWarning(string message)
    {
        if (active != null && (message.Contains(": capture failed") || message.Contains(": save reset failed") ||
            message.Contains(": save restore/migration failed") || message.StartsWith("Mod save data could not be read") ||
            message.StartsWith("Missing saved prefab:")))
            active.errors.Add(message);
    }
    private void Receive(string message, string stack, LogType type)
    {
        if ((type == LogType.Error || type == LogType.Exception) &&
            (message.Contains("serializing") || message.Contains("deserialized") || message.Contains("Failed AddToStorage Serialize") ||
             message.Contains("Failed GetSerializable Deserialize") || message.Contains("to VersionSafeStorage.") ||
             message.Contains("Missing prefab:") || message.Contains("Missing persistent:") ||
             message.Contains("Missing serializable monobehavior:") || message.Contains("Component count mismatch") ||
             message.Contains("Encountered an exception while processing DoAfterXFramesCoroutine") ||
             message.Contains("CustomNPCManager: Failed to spawn")))
            errors.Add(message);
    }
    internal void ThrowIfAny()
    {
        if (errors.Count != 0) throw new InvalidDataException(string.Join("\n", errors));
    }
    public void Dispose()
    {
        Application.logMessageReceived -= Receive;
        active = previous;
    }
}

// A failed provider can still produce a Saved event with stale payloads.
// Observe only the current operation, before the framework deduplicates warnings.
[HarmonyPatch(typeof(ModSaveData), "Warn")]
internal static class SnapshotWarningPatch
{
    private static bool Prepare() => AccessTools.DeclaredMethod(typeof(ModSaveData), "Warn") != null;
    private static void Prefix(string __0) => SerializationErrors.ModWarning(__0);
}
