using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimFurryProject;

internal static class RaceSaveCapture
{
    private sealed class Capture
    {
        internal Player Player = null!;
        internal ZPackage Package = null!;
        internal byte[] Original = null!;
        internal int Offset = -1;
        internal bool FullyConsumed;
    }

    [ThreadStatic] private static Capture? _loading;
    private static readonly ConditionalWeakTable<Player, Capture> _captures = new();

    internal static byte[] WithRace(Player player, PlayerProfile profile, string race)
    {
        if (!_captures.TryGetValue(player, out var capture) || profile.m_playerData == null ||
            !capture.Original.SequenceEqual(profile.m_playerData))
            throw new InvalidDataException("No matching original player-data capture.");
        // До версии 26 словаря не было. Обновляем только полностью прочитанный старый формат.
        int version = BitConverter.ToInt32(capture.Original, 0);
        if (version < (int)global::Version.PlayerData.EitrStamina)
        {
            if (!capture.FullyConsumed)
                throw new InvalidDataException("Unrecognized data in an old character save.");
            var upgraded = new ZPackage();
            player.Save(upgraded);
            return upgraded.GetArray();
        }
        if (capture.Offset < sizeof(int))
            throw new InvalidDataException("No custom-data section was observed. The original save was left untouched.");
        return RaceSaveData.Insert(capture.Original, capture.Offset, race);
    }

    // Player.Load передаёт сохранённое имя в SetHair до чтения m_customData.
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.SetHair), typeof(string))]
    internal static class HairPatch
    {
        internal static void Prefix(ref string __0)
        {
            if (!string.IsNullOrEmpty(__0)) __0 = FurheimIds.UpgradeStyle(__0);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.Load))]
    internal static class LoadPatch
    {
        private static void Postfix(Player __instance) => FurheimIds.UpgradeCharacter(__instance.m_customData);

        private static void Prefix(Player __instance, ZPackage pkg, out Capture? __state)
        {
            __state = _loading;
            _loading = null;
            if (FejdStartup.instance == null) return;
            _captures.Remove(__instance);
            byte[] bytes = pkg.GetArray();
            if (bytes.Length < sizeof(int)) return;
            _loading = new Capture { Player = __instance, Package = pkg, Original = bytes };
        }

        private static void Finalizer(Player __instance, Exception? __exception, Capture? __state)
        {
            if (_loading != null && ReferenceEquals(_loading.Player, __instance) && __exception == null)
            {
                _loading.FullyConsumed = _loading.Package.GetPos() == _loading.Original.Length;
                _captures.Remove(__instance);
                _captures.Add(__instance, _loading);
            }
            _loading = __state;
        }
        private static void ObserveCount(ZPackage pkg)
        {
            if (_loading != null && ReferenceEquals(pkg, _loading.Package))
                _loading.Offset = pkg.GetPos();
        }

        // В Player.Load ищем единственный цикл чтения пар строк именно в m_customData.
        [HarmonyTranspiler]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var count = typeof(ZPackage).GetMethod(nameof(ZPackage.ReadInt), Type.EmptyTypes);
            var text = typeof(ZPackage).GetMethod(nameof(ZPackage.ReadString), Type.EmptyTypes);
            var field = typeof(Player).GetField(nameof(Player.m_customData));
            var setter = typeof(Dictionary<string, string>).GetProperty("Item")!.GetSetMethod()!;
            int match = -1;
            if (count != null && text != null && field != null)
            {
                for (int i = 3; i + 15 < code.Count; i++)
                {
                    if (!code[i].Calls(count) || !code[i - 1].IsLdarg(1) ||
                        (code[i - 2].opcode != OpCodes.Blt_S && code[i - 2].opcode != OpCodes.Blt) ||
                        !code[i - 3].LoadsConstant((long)global::Version.PlayerData.EitrStamina) ||
                        !code[i + 1].IsStloc() || !code[i + 2].LoadsConstant(0L) || !code[i + 3].IsStloc() ||
                        (code[i + 4].opcode != OpCodes.Br_S && code[i + 4].opcode != OpCodes.Br) ||
                        !code[i + 5].IsLdarg(1) || !code[i + 6].Calls(text) || !code[i + 7].IsStloc() ||
                        !code[i + 8].IsLdarg(1) || !code[i + 9].Calls(text) || !code[i + 10].IsStloc() ||
                        !code[i + 11].IsLdarg(0) || !code[i + 12].LoadsField(field) ||
                        !code[i + 13].IsLdloc() || !code[i + 14].IsLdloc() || !code[i + 15].Calls(setter))
                        continue;
                    if (match >= 0)
                    {
                        match = -1;
                        break;
                    }
                    match = i;
                }
            }
            if (match < 0)
            {
                Plugin.Log.LogError("[RaceSaveCapture] Expected one custom-data read in Player.Load. " +
                    "Existing character migration disabled. Original load and save data left untouched.");
                return code;
            }

            // В версии 34 переход через блок занимает 125 байт. После вставки он не помещается в blt.s.
            code[match - 2] = new CodeInstruction(code[match - 2]) { opcode = OpCodes.Blt };
            code.Insert(match, new CodeInstruction(OpCodes.Dup));
            code.Insert(match + 1, new CodeInstruction(OpCodes.Call, ((Action<ZPackage>)ObserveCount).Method));
            return code;
        }
    }
}
