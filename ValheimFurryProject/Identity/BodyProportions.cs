using System.Collections.Generic;
using System.Globalization;

namespace ValheimFurryProject;

internal readonly struct BodyProportions(int height, int mass)
{
    internal const string Key = FurheimIds.Guid + ".Proportions";
    internal const int MinHeight = 90, MaxHeight = 115, MinMass = -50, MaxMass = 100;

    // Нулевой экземпляр соответствует исходному телу даже у старых персонажей.
    private readonly int _heightOffset = height - 100;
    internal int Height => 100 + _heightOffset;
    internal float Scale => Height * .01f;
    internal float EquipmentScale => Scale * (1f + Mass * .001f);
    internal readonly int Mass = mass;
    internal bool Valid => Height is >= MinHeight and <= MaxHeight && Mass is >= MinMass and <= MaxMass;
    internal bool Matches(BodyProportions other) => Height == other.Height && Mass == other.Mass;
    internal string Encode() => Matches(default) ? "" :
        Height.ToString(CultureInfo.InvariantCulture) + "," + Mass.ToString(CultureInfo.InvariantCulture);

    internal static BodyProportions Decode(string? value)
    {
        if (string.IsNullOrEmpty(value)) return default;
        if (value!.Length <= 7)
        {
            int separator = value.IndexOf(',');
            if (separator is 2 or 3 &&
                int.TryParse(value.Substring(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int h) &&
                int.TryParse(value.Substring(separator + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int m))
            {
                var result = new BodyProportions(h, m);
                if (result.Valid) return result;
            }
        }
        return default;
    }

    internal static BodyProportions Read(IDictionary<string, string> data) =>
        data.TryGetValue(Key, out string? value) ? Decode(value) : default;
}
