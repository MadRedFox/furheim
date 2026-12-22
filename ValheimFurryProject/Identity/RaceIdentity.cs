using System.Collections.Generic;

namespace ValheimFurryProject;

internal static class RaceIdentity
{
    internal const string Key = FurheimIds.Race;
    internal const string Human = "";

    internal static string Normalize(string? code) => code ?? Human;

    // Пустое значение фиксирует выбор человека. Отсутствие ключа означает старое сохранение.
    internal static bool TryRead(IDictionary<string, string> data, out string race)
    {
        bool present = data.TryGetValue(Key, out var value);
        race = Normalize(value);
        return present;
    }

    internal static bool TryCommit(IDictionary<string, string> data, string code)
    {
        if (TryRead(data, out var saved)) return saved == code;
        data.Add(Key, code);
        return true;
    }
}
