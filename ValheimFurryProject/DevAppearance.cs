using UnityEngine;

namespace ValheimFurryProject;

internal sealed class DevAppearance(Player player)
{
    private readonly int _originalModel = player.GetPlayerModel();
    private readonly string _originalBeard = player.GetBeard();
    internal int Model = player.GetPlayerModel();
    internal string Hair = player.GetHair();
    internal Vector3 HairColor = player.GetHairColor();

    // Как в редакторе Вальхейма, при переходе на женскую модель убираем бороду.
    private string Beard => Model == 1 && _originalModel == 0 ? "BeardNone" : _originalBeard;
    internal bool ClearsBeard => Beard != _originalBeard;

    internal bool Changed(Player local) => Model != local.GetPlayerModel() || Hair != local.GetHair() ||
        HairColor != local.GetHairColor() || Beard != local.GetBeard();

    internal bool ValidFor(Player local, string coat) =>
        Model is 0 or 1 && local.m_visEquipment != null && Model < local.m_visEquipment.m_models.Length &&
        (Hair == local.GetHair() || (!string.IsNullOrEmpty(Hair) && Haircuts.Compatible(Hair, coat, Model))) &&
        (HairColor == local.GetHairColor() || (HairColor.x is >= 0 and <= 1 &&
            HairColor.y is >= 0 and <= 1 && HairColor.z is >= 0 and <= 1));

    // Player.Save читает эти поля напрямую. Сеттеры сразу отправили бы изменения в сеть.
    internal void StageForSave(Player local)
    {
        local.m_modelIndex = Model;
        local.m_hairItem = Hair;
        local.m_hairColor = HairColor;
        local.m_beardItem = Beard;
    }

    internal void Publish(Player local)
    {
        if (Model != local.GetPlayerModel()) local.SetPlayerModel(Model);
        if (HairColor != local.GetHairColor()) local.SetHairColor(HairColor);
        if (Hair != local.GetHair()) local.SetHair(Hair);
        if (Beard != local.GetBeard()) local.SetBeard(Beard);
    }
}
