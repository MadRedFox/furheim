using UnityEngine;

namespace ValheimFurryProject;

internal static class OffsetSync
{
    private static readonly int Hair = FurheimIds.Hair.GetStableHashCode();
    private static readonly int Helmet = FurheimIds.Helmet.GetStableHashCode();
    private static readonly int Beard = FurheimIds.Beard.GetStableHashCode();

    internal static void Push(Humanoid player, Vector3 hair, Vector3 helmet, Vector3 beard)
    {
        var view = player.m_nview;
        if (view == null || !view.IsValid() || !view.IsOwner()) return;
        var zdo = view.GetZDO();
        zdo.Set(Hair, hair);
        zdo.Set(Helmet, helmet);
        zdo.Set(Beard, beard);
    }

    private static Vector3 Read(Humanoid player, int key) =>
        player.m_nview?.GetZDO()?.GetVec3(key, Vector3.zero) ?? Vector3.zero;

    internal static Vector3 ReadHair(Humanoid player) => Read(player, Hair);
    internal static Vector3 ReadHelm(Humanoid player) => Read(player, Helmet);
    internal static Vector3 ReadBeard(Humanoid player) => Read(player, Beard);
}
