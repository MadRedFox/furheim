using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace ValheimFurryProject;

/// <summary>Opt-in, main-thread-only overrides for registered bundle diffuse skins.</summary>
internal static class DevSkinOverrides
{
    private const int MaxPngBytes = 64 * 1024 * 1024;
    private const int MaxDimension = 8192;
    private const long MaxPixels = 4096L * 4096L;
    private const float RebindRetrySeconds = 1f;

    private static ConfigEntry<bool>? _enabledConfig;
    private static ConfigEntry<KeyboardShortcut>? _refreshKey;
    private static ConfigEntry<string>? _directoryConfig;
    private static bool _wasEnabled;
    private static bool _inputWarningLogged;
    private static string? _lastDirectory;

    private static Dictionary<string, Texture2D> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<Texture2D> _retired = new();
    private static bool _rebindPending;
    private static bool _rebindWarningLogged;
    private static float _nextRebindTime;
    private static readonly uint[] CrcTable = CreateCrcTable();
    private delegate bool LoadImageDelegate(Texture2D texture, byte[] data, bool markNonReadable);
    private static LoadImageDelegate? _loadImage;

    internal static void Init(ConfigFile config)
    {
        _enabledConfig = config.Bind("Skin testing", "EnableSkinOverrides", false,
            "Preview local PNG coat textures on this client. Disable to restore the bundled textures.");
        _refreshKey = config.Bind("Skin testing", "ReloadShortcut",
            new KeyboardShortcut(KeyCode.F8), "Reload the PNG files while skin testing is enabled.");
        _directoryConfig = config.Bind("Skin testing", "TextureDirectory",
            Path.Combine(Paths.ConfigPath, FurheimIds.Guid, "DevTextures"),
            "Folder containing the coat textures. Create it before enabling skin testing.");
        _wasEnabled = false;
        _inputWarningLogged = false;
        _lastDirectory = null;
    }

    internal static void Update()
    {
        if (_enabledConfig == null || _refreshKey == null || _directoryConfig == null) return;

        bool enabled = _enabledConfig.Value;
        string directory = _directoryConfig.Value ?? string.Empty;
        if (!enabled)
        {
            if (_wasEnabled || _overrides.Count != 0)
            {
                _wasEnabled = false;
                _lastDirectory = null;
                Publish(new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase));
            }
        }
        else
        {
            bool refresh = !_wasEnabled || !string.Equals(directory, _lastDirectory, StringComparison.Ordinal);
            _wasEnabled = true;
            _lastDirectory = directory;
            if (!refresh)
            {
                try
                {
                    refresh = _refreshKey.Value.IsDown();
                    _inputWarningLogged = false;
                }
                catch (Exception ex)
                {
                    if (!_inputWarningLogged)
                        Plugin.Log.LogWarning($"[DevSkinOverrides] Cannot poll the refresh shortcut: {ex.Message}");
                    _inputWarningLogged = true;
                }
            }
            if (refresh) Refresh(directory);
        }

        if (_rebindPending && Time.realtimeSinceStartup >= _nextRebindTime)
            TryRebind();
    }

    internal static void Shutdown()
    {
        _enabledConfig = null;
        _refreshKey = null;
        _directoryConfig = null;
        _wasEnabled = false;
        _inputWarningLogged = false;
        _lastDirectory = null;

        bool changed = Publish(new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase));
        if (!changed && _rebindPending) TryRebind();
        if (_rebindPending)
            Plugin.Log.LogWarning("[DevSkinOverrides] Shutdown could not rebind every rig; " +
                "retaining old textures rather than destroying textures still in use.");
    }

    internal static Texture2D? Resolve(string? variantKey, Texture2D? bundledSkin)
    {
        return variantKey != null && _overrides.TryGetValue(variantKey, out var texture) && texture != null
            ? texture : bundledSkin;
    }

    private static void Refresh(string directory)
    {
        Dictionary<string, Texture2D> variants;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string supported;
        try
        {
            variants = new Dictionary<string, Texture2D>(
                BeastBodyPatch.GetBundledSkinVariants(), StringComparer.OrdinalIgnoreCase);
            var keys = new List<string>(variants.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            supported = keys.Count == 0 ? "(none with bundled diffuse skins)" : string.Join(", ", keys);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[DevSkinOverrides] Could not obtain registered skin variants: {ex.Message}");
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("The directory is empty.");
            directory = Path.GetFullPath(directory);
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                string name = Path.GetFileName(path);
                if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
                string key = name.Substring(0, name.Length - 4);
                if (!variants.ContainsKey(key)) continue;
                if (files.ContainsKey(key)) ambiguous.Add(key);
                else files.Add(key, path);
            }
        }
        catch (DirectoryNotFoundException)
        {
            Plugin.Log.LogWarning($"[DevSkinOverrides] Directory '{directory}' does not exist; " +
                $"keeping existing overrides. Supported variant keys: {supported}.");
            return;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[DevSkinOverrides] Cannot read directory '{directory}': {ex.Message}; " +
                $"keeping existing overrides. Supported variant keys: {supported}.");
            return;
        }

        var next = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        var created = new List<Texture2D>();
        int loaded = 0, retained = 0, removed = 0;
        try
        {
            foreach (var variant in variants)
            {
                string key = variant.Key;
                if (ambiguous.Contains(key))
                {
                    Plugin.Log.LogWarning($"[DevSkinOverrides] Multiple PNGs match '{key}' in '{directory}'; " +
                        "keeping its previous override.");
                    if (_overrides.TryGetValue(key, out var previous)) { next[key] = previous; retained++; }
                    continue;
                }
                if (!files.TryGetValue(key, out var path))
                {
                    if (_overrides.ContainsKey(key)) removed++;
                    continue;
                }

                try
                {
                    var texture = LoadTexture(path, key, variant.Value);
                    created.Add(texture);
                    next[key] = texture;
                    loaded++;
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"[DevSkinOverrides] Could not load '{path}': {ex.Message}; " +
                        "keeping its previous override.");
                    if (_overrides.TryGetValue(key, out var previous)) { next[key] = previous; retained++; }
                }
            }

            Publish(next);
            Plugin.Log.LogInfo($"[DevSkinOverrides] Refreshed '{directory}': {loaded} loaded, " +
                $"{retained} retained after errors, {removed} removed. Supported variant keys: {supported}.");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[DevSkinOverrides] Refresh failed: {ex.Message}");
        }
        finally
        {
            // Textures never published cannot have reached a material.
            if (!ReferenceEquals(_overrides, next))
                foreach (var texture in created)
                    if (texture != null) UnityEngine.Object.Destroy(texture);
        }
    }

    // Publish first: rebind calls Resolve and may only partially update materials on failure.
    private static bool Publish(Dictionary<string, Texture2D> next)
    {
        bool changed = next.Count != _overrides.Count;
        if (!changed)
            foreach (var pair in _overrides)
                if (!next.TryGetValue(pair.Key, out var texture) || !ReferenceEquals(texture, pair.Value))
                {
                    changed = true;
                    break;
                }

        if (changed)
        {
            var retained = new HashSet<Texture2D>(next.Values);
            var retired = new HashSet<Texture2D>(_retired);
            foreach (var texture in _overrides.Values)
                if (!retained.Contains(texture)) retired.Add(texture);
            retired.ExceptWith(retained);
            _retired = retired;
        }
        _overrides = next;
        if (!changed) return false;

        _rebindPending = true;
        TryRebind();
        return true;
    }

    private static void TryRebind()
    {
        _nextRebindTime = Time.realtimeSinceStartup + RebindRetrySeconds;
        try
        {
            if (BeastBodyPatch.RebindDevSkinOverrides())
            {
                // A complete rebind is the only point at which retired textures are safe to destroy.
                foreach (var texture in _retired)
                    if (texture != null) UnityEngine.Object.Destroy(texture);
                _retired.Clear();
                _rebindPending = false;
                _rebindWarningLogged = false;
                return;
            }
            if (!_rebindWarningLogged)
                Plugin.Log.LogWarning("[DevSkinOverrides] Some rigs could not be rebound; " +
                    "keeping replaced textures and retrying.");
        }
        catch (Exception ex)
        {
            if (!_rebindWarningLogged)
                Plugin.Log.LogWarning($"[DevSkinOverrides] Rebind failed: {ex.Message}; " +
                    "keeping replaced textures and retrying.");
        }
        _rebindPending = true;
        _rebindWarningLogged = true;
    }

    private static Texture2D LoadTexture(string path, string key, Texture2D source)
    {
        byte[] bytes;
        // Deny simultaneous writers; a save in progress is a failed read, not a partial refresh.
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            long length = stream.Length;
            if (length < 57 || length > MaxPngBytes)
                throw new InvalidDataException($"PNG file size must be between 57 bytes and {MaxPngBytes} bytes.");
            bytes = new byte[(int)length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) throw new EndOfStreamException("PNG was truncated during reading.");
                offset += count;
            }
            if (stream.Length != length || stream.ReadByte() != -1)
                throw new IOException("PNG changed during reading.");
        }

        ValidatePng(bytes, out int width, out int height);
        int gpuLimit = SystemInfo.maxTextureSize;
        if (gpuLimit > 0 && (width > gpuLimit || height > gpuLimit))
            throw new InvalidDataException($"PNG exceeds the GPU texture size limit of {gpuLimit}.");

        int maxMipCount = 1;
        for (int size = Math.Max(width, height); size > 1; size >>= 1) maxMipCount++;
        int mipCount = Math.Max(1, Math.Min(source.mipmapCount, maxMipCount));
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipCount, linear: false);
        try
        {
            texture.name = "Furheim_DevSkin_" + key;
            if (!LoadImage(texture, bytes) || texture.width != width || texture.height != height)
                throw new InvalidDataException("Unity could not decode the complete PNG at the declared dimensions.");
            texture.filterMode = source.filterMode;
            texture.wrapModeU = source.wrapModeU;
            texture.wrapModeV = source.wrapModeV;
            texture.wrapModeW = source.wrapModeW;
            texture.anisoLevel = source.anisoLevel;
            texture.mipMapBias = source.mipMapBias;
            return texture;
        }
        catch
        {
            UnityEngine.Object.Destroy(texture);
            throw;
        }
    }

    private static bool LoadImage(Texture2D texture, byte[] bytes)
    {
        // Unity's image module targets .NET Standard 2.1, while this plugin targets net48.
        // Resolve the game's byte[] overload at runtime instead of referencing that module.
        if (_loadImage == null)
        {
            var imageConversion = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule", false)
                ?? throw new InvalidOperationException("Unity's ImageConversion module is unavailable.");
            var method = imageConversion.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) })
                ?? throw new MissingMethodException("Unity's ImageConversion.LoadImage byte[] overload is unavailable.");
            _loadImage = (LoadImageDelegate)Delegate.CreateDelegate(typeof(LoadImageDelegate), method);
        }
        return _loadImage(texture, bytes, true);
    }

    private static void ValidatePng(byte[] data, out int width, out int height)
    {
        byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        for (int i = 0; i < signature.Length; i++)
            if (data[i] != signature[i]) throw new InvalidDataException("Invalid PNG signature.");

        width = height = 0;
        bool hasIdat = false, hasIdatData = false, idatEnded = false;
        int offset = signature.Length, chunkIndex = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 12) throw new InvalidDataException("Truncated PNG chunk.");
            uint size = ReadUInt32(data, offset);
            if (size > data.Length - offset - 12) throw new InvalidDataException("Truncated PNG chunk data.");
            int length = (int)size;
            uint type = ReadUInt32(data, offset + 4);
            if (Crc32(data, offset + 4, length + 4) != ReadUInt32(data, offset + 8 + length))
                throw new InvalidDataException("PNG chunk checksum mismatch; the file may be incomplete.");

            const uint Ihdr = 0x49484452, Idat = 0x49444154, Iend = 0x49454E44;
            if (chunkIndex == 0)
            {
                if (type != Ihdr || length != 13) throw new InvalidDataException("Invalid PNG IHDR.");
                uint w = ReadUInt32(data, offset + 8), h = ReadUInt32(data, offset + 12);
                if (w == 0 || h == 0 || w > MaxDimension || h > MaxDimension || (long)w * h > MaxPixels)
                    throw new InvalidDataException($"PNG dimensions exceed {MaxDimension} per side or {MaxPixels} pixels.");
                width = (int)w;
                height = (int)h;
                int depth = data[offset + 16], color = data[offset + 17];
                bool validDepth = color switch
                {
                    0 => depth == 1 || depth == 2 || depth == 4 || depth == 8 || depth == 16,
                    2 => depth == 8 || depth == 16,
                    3 => depth == 1 || depth == 2 || depth == 4 || depth == 8,
                    4 or 6 => depth == 8 || depth == 16,
                    _ => false
                };
                if (!validDepth || data[offset + 18] != 0 || data[offset + 19] != 0 || data[offset + 20] > 1)
                    throw new InvalidDataException("Unsupported or invalid PNG header.");
            }
            else if (type == Ihdr) throw new InvalidDataException("Duplicate PNG IHDR.");

            if (type == Idat)
            {
                if (idatEnded) throw new InvalidDataException("PNG IDAT chunks are not consecutive.");
                hasIdat = true;
                hasIdatData |= length > 0;
            }
            else if (hasIdat) idatEnded = true;

            offset += length + 12;
            chunkIndex++;
            if (type == Iend)
            {
                if (length != 0 || !hasIdatData || offset != data.Length)
                    throw new InvalidDataException("Incomplete PNG or invalid IEND.");
                return;
            }
        }
        throw new InvalidDataException("PNG is missing its IEND chunk.");
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) |
        ((uint)data[offset + 2] << 8) | data[offset + 3];

    private static uint Crc32(byte[] data, int offset, int count)
    {
        uint crc = 0xffffffff;
        for (int i = offset; i < offset + count; i++)
            crc = CrcTable[(int)((crc ^ data[i]) & 0xff)] ^ (crc >> 8);
        return crc ^ 0xffffffff;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xedb88320 ^ (crc >> 1) : crc >> 1;
            table[i] = crc;
        }
        return table;
    }
}
