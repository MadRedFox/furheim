using System;
using System.Collections.Generic;

namespace ValheimFurryProject;

internal static class SpeciesSelection
{
    internal static string Step(IReadOnlyList<string> codes, string current, int direction)
    {
        if (codes.Count == 0)
        {
            Plugin.Log.LogError("[SpeciesSelection] No species available.");
            return current;
        }
        for (int i = 0; i < codes.Count; i++)
            if (codes[i] == current)
                return codes[(i + direction + codes.Count) % codes.Count];
        return codes[direction > 0 ? 0 : codes.Count - 1];
    }

    // Только на время сериализации: повторная попытка создания не должна наследовать старый выбор.
    internal sealed class PreviewSave : IDisposable
    {
        private readonly IDictionary<string, string> _data;
        private readonly string? _previousRace, _previousBody;
        internal IDisposable? Hair;

        internal PreviewSave(IDictionary<string, string> data, string draft, BodyProportions body = default)
        {
            _data = data;
            data.TryGetValue(RaceIdentity.Key, out _previousRace);
            data.TryGetValue(BodyProportions.Key, out _previousBody);
            data[RaceIdentity.Key] = draft;
            if (SpeciesManager.IsBeast(draft) && body.Valid && !body.Matches(default))
                data[BodyProportions.Key] = body.Encode();
            else data.Remove(BodyProportions.Key);
        }

        public void Dispose()
        {
            Hair?.Dispose();
            if (_previousRace == null) _data.Remove(RaceIdentity.Key);
            else _data[RaceIdentity.Key] = _previousRace;
            if (_previousBody == null) _data.Remove(BodyProportions.Key);
            else _data[BodyProportions.Key] = _previousBody;
        }
    }
}
