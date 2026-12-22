using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Jotunn.Entities;
using Jotunn.Managers;

namespace ValheimFurryProject;

[BepInPlugin(GUID, NAME, VERSION)]
[BepInDependency("com.jotunn.jotunn")]
[BepInDependency(AzuEpiGuid, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BaseUnityPlugin
{
    internal const string AzuEpiGuid = "Azumatt.AzuExtendedPlayerInventory";
    public static Plugin Instance { get; private set; } = null!;
    public const string GUID    = FurheimIds.Guid;
    public const string NAME    = "Furheim";
    public const string VERSION = "1.1.5";

    public static ManualLogSource Log { get; private set; } = null!;

    void Awake()
    {
        Instance = this;
        Log = Logger;

        if (LegacySettings.Import(Config.ConfigFilePath))
        {
            Config.Reload();
            Log.LogInfo("Imported Furheim settings from the development profile.");
        }
        Loc.Init();
        EquipmentVisibility.Init(Config);
        CapeMotion.Init(Config);
        HairAndHelmetFix.Init(Config);
        FemaleDigitigradeLocomotion.Init(Config);
        BeastBodyPatch.Init();
        SpeciesManager.Init();
        Haircuts.Init(prefab => ItemManager.Instance.AddItem(new CustomItem(prefab, fixReference: false)));
        SpeciesConfig.Init(Config);
        SpeciesMenu.Init(Config);
        CommandManager.Instance.AddConsoleCommand(new SpeciesMenuCommand());
        ArmorFixPatch.Init();
        TailPhysics.Init(Config);
#if !THUNDERSTORE
        DevSkinOverrides.Init(Config);
#endif

        var harmony = new Harmony(GUID);
        harmony.PatchAll();

        Log.LogInfo($"[{NAME}] Patches applied.");
    }

    // Дополнения загружаются после Furheim. Каждое из них может работать отдельно.
    private void Start()
    {
        LoadTurning();
        LoadOverhaul();
    }

    private static void LoadTurning()
    {
        const string id = "ArcticFox.FurheimTurning";
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(id, out var info)) return;
        if (info.Instance == null || info.Instance is not ITurningProviderV1 provider || !provider.Ready)
        {
            Log.LogWarning($"[{id}] Expected an initialized ITurningProviderV1. Keeping standard Furheim movement.");
            return;
        }
        BeastBodyPatch.TurningProvider = provider;
        Log.LogInfo($"[{id}] Connected turning API v1.");
    }

    private static void LoadOverhaul()
    {
        const string id = "ArcticFox.FurheimArmorOverhaul";
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(id, out var info) || info.Instance == null)
            return;

        using var stream = info.Instance.GetType().Assembly.GetManifestResourceStream(id + ".assets.bundles.armor.bundle");
        if (stream == null)
        {
            Log.LogWarning($"[{id}] Missing armor.bundle. Keeping standard Furheim armor.");
            return;
        }
        ArmorFixPatch.LoadOverhaul(stream);
    }

    private float _nextRigCleanup;

    private void Update()
    {
        DevSkinOverrides.Update();
        if (UnityEngine.Time.realtimeSinceStartup < _nextRigCleanup) return;
        _nextRigCleanup = UnityEngine.Time.realtimeSinceStartup + 30f;
        BeastBodyPatch.PruneDestroyedRigs();
    }

    private void OnDestroy()
    {
        BeastBodyPatch.TurningProvider = null;
        SpeciesMenu.Close();
        TailPhysics.ClearAll();
        DevSkinOverrides.Shutdown();
        BeastBodyPatch.UnloadSpeciesBundle();
    }
}
