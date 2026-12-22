using System;
using System.IO;
using System.Text;

namespace ValheimFurryProject;

internal static class RaceSaveData
{
    // Меняем только словарь m_customData. Данные инвентаря, интерфейса строительства
    // и расширений других модов нельзя восстанавливать по объекту предпросмотра.
    internal static byte[] Insert(byte[] original, int customDataOffset, string race)
    {
        if (customDataOffset < sizeof(int) || customDataOffset > original.Length - sizeof(int))
            throw new InvalidDataException("Invalid custom-data position.");
        using var source = new MemoryStream(original, false);
        using var reader = new BinaryReader(source, Encoding.UTF8);
        source.Position = customDataOffset;
        int count = reader.ReadInt32();
        if (count < 0 || count > (source.Length - source.Position) / 2)
            throw new InvalidDataException("Invalid custom-data count.");
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString();
            string value = reader.ReadString();
            if (key == RaceIdentity.Key || key == FurheimIds.LegacyRace)
            {
                if (value != race)
                    throw new InvalidDataException("The character already has a different species.");
                return (byte[])original.Clone();
            }
        }
        int end = checked((int)source.Position);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8);
        writer.Write(original, 0, customDataOffset);
        writer.Write(checked(count + 1));
        writer.Write(original, customDataOffset + sizeof(int), end - customDataOffset - sizeof(int));
        writer.Write(RaceIdentity.Key);
        writer.Write(race);
        writer.Write(original, end, original.Length - end);
        writer.Flush();
        return output.ToArray();
    }
}
