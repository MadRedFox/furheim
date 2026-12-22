using System;
using System.Collections.Generic;
using System.Globalization;

namespace ValheimFurryProject;

internal readonly struct HairPosition
{
    internal const float Limit = 10000f;
    internal readonly float X, Y, Z;
    internal HairPosition(float x, float y, float z) { X = x; Y = y; Z = z; }
    internal bool IsValid => Valid(X) && Valid(Y) && Valid(Z);
    private static bool Valid(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= Limit;
    internal string Serialize() => string.Join("|", "1", X.ToString("R", CultureInfo.InvariantCulture),
        Y.ToString("R", CultureInfo.InvariantCulture), Z.ToString("R", CultureInfo.InvariantCulture));
    internal static bool TryParse(string text, out HairPosition value)
    {
        value = default;
        var parts = text.Split('|');
        if (parts.Length != 4 || parts[0] != "1" ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
            !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) return false;
        var parsed = new HairPosition(x, y, z);
        if (!parsed.IsValid) return false;
        value = parsed;
        return true;
    }
}

internal static class HairPositionData
{
    internal static string RacePrefix(string race) => FurheimIds.Hair + "/" + Uri.EscapeDataString(race) + "/";
    internal static string Key(string race, int model, string hair) => RacePrefix(race) +
        model.ToString(CultureInfo.InvariantCulture) + "/" + Uri.EscapeDataString(hair);

    internal static HairPosition Read(IDictionary<string, string> data, string key, HairPosition fallback) =>
        data.TryGetValue(key, out var text) && text != null && HairPosition.TryParse(text, out var value) ? value : fallback;

    internal static void Write(IDictionary<string, string> data, string key, HairPosition value)
    {
        if (!value.IsValid) throw new ArgumentOutOfRangeException(nameof(value));
        data[key] = value.Serialize();
    }
}

internal sealed class HairPositionDraft
{
    private readonly Dictionary<string, HairPosition> _values = new();
    internal HairPosition Get(string key, HairPosition fallback) => _values.TryGetValue(key, out var value) ? value : fallback;
    internal void Set(string key, HairPosition value)
    {
        if (!value.IsValid) throw new ArgumentOutOfRangeException(nameof(value));
        _values[key] = value;
    }
    internal void Clear() => _values.Clear();

    internal IDisposable Inject(IDictionary<string, string> data, string race)
    {
        var restore = new TemporaryEntries(data);
        string prefix = HairPositionData.RacePrefix(race);
        foreach (var pair in _values)
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal)) restore.Set(pair.Key, pair.Value.Serialize());
        return restore;
    }

    private sealed class TemporaryEntries : IDisposable
    {
        private readonly IDictionary<string, string> _data;
        private readonly Dictionary<string, string?> _previous = new();
        internal TemporaryEntries(IDictionary<string, string> data) => _data = data;
        internal void Set(string key, string value)
        {
            _previous[key] = _data.TryGetValue(key, out var old) ? old : null;
            _data[key] = value;
        }
        public void Dispose()
        {
            foreach (var pair in _previous)
                if (pair.Value == null) _data.Remove(pair.Key);
                else _data[pair.Key] = pair.Value;
            _previous.Clear();
        }
    }
}
