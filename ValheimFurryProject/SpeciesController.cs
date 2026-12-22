using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

internal sealed class SpeciesController : MonoBehaviour
{
    private Player? _player;
    public Humanoid? VFPPlayer => _player;
    public ZNetView? m_nview { get; private set; }
    public string CurrentSpecies { get; private set; } = RaceIdentity.Human;
    internal BodyProportions Proportions { get; set; }

    internal void Setup(Player player)
    {
        _player = player;
        m_nview = GetComponent<ZNetView>();
        InvokeRepeating(nameof(Tick), 0.5f, 0.2f);
    }

    private void Tick()
    {
        // Harmony вызывает визуальные постфиксы даже при раннем выходе из метода.
        // Предпросмотр инвентаря обновляется отдельно в AzuPreviewCompat.
        if (_player == null) return;
        if (m_nview != null && m_nview.IsValid()) UpdateStates();
        else if (FejdStartup.instance != null && ReferenceEquals(FejdStartup.instance.GetPreviewPlayer(), _player))
            SpeciesMenuPreview();
    }

    public void UpdateStates()
    {
        if (_player == null || m_nview == null || !m_nview.IsValid()) return;
        var zdo = m_nview.GetZDO();
        string worn = zdo.GetString(SpeciesEquip.ZdoKey, RaceIdentity.Human);
        string body = zdo.GetString(BodyProportions.Key, "");
        if (ReferenceEquals(_player, Player.m_localPlayer))
        {
            string expected = CharacterRace.WireValue(CharacterRace.GetEffective(_player));
            if (worn != expected && m_nview.IsOwner()) zdo.Set(SpeciesEquip.ZdoKey, expected);
            worn = expected;
            var saved = BodyProportions.Read(_player.m_customData);
            string encoded = saved.Encode();
            if (body != encoded && m_nview.IsOwner()) zdo.Set(BodyProportions.Key, encoded);
            Proportions = SpeciesMenu.PreviewBody(_player, saved);
        }
        else Proportions = BodyProportions.Decode(body);
        SetAppearance(worn);
    }

    public void SpeciesMenuPreview()
    {
        var fs = FejdStartup.instance;
        if (fs == null || _player == null || !ReferenceEquals(fs.GetPreviewPlayer(), _player)) return;
        Proportions = CharacterCreationRace.GetPreviewBody(_player);
        SetAppearance(CharacterCreationRace.GetPreviewRace(_player));
    }

    public void ApplyForeignSpecies(string? speciesCode) => SetAppearance(RaceIdentity.Normalize(speciesCode));

    private void SetAppearance(string code) => CurrentSpecies = CharacterRace.WireValue(code);
}

[HarmonyPatch(typeof(Humanoid), nameof(Humanoid.Awake))]
internal static class SpeciesControllerAttachPatch
{
    private static void Postfix(Humanoid __instance)
    {
        if (__instance is not Player player || player.GetComponent<SpeciesController>() != null) return;
        player.gameObject.AddComponent<SpeciesController>().Setup(player);
    }
}
