using System.Text;
using UnityEngine;
using ValheimFurryProject;

namespace HarmonyLib
{
    public sealed class HarmonyPatch : Attribute
    {
        public HarmonyPatch() { }
        public HarmonyPatch(Type type, string method) { }
    }
    public sealed class HarmonyPostfix : Attribute { }
}

namespace UnityEngine
{
    public sealed class Sprite { }

    public readonly record struct Vector3(float x, float y, float z)
    {
        public static Vector3 zero => default;
    }

    public class MonoBehaviour
    {
        public GameObject gameObject = new("");
        public Transform transform => gameObject.transform;
        public T? GetComponent<T>() where T : class => gameObject.GetComponent<T>();
        protected void InvokeRepeating(string method, float delay, float interval) { }
        protected static void Destroy(GameObject obj) { }
    }

    public sealed class GameObject(string name)
    {
        private readonly Dictionary<Type, MonoBehaviour> _components = new();
        public string Name => name;
        public bool activeSelf { get; private set; } = true;
        public void SetActive(bool active) => activeSelf = active;
        public readonly Transform transform = new();
        public T? GetComponent<T>() where T : class => _components.GetValueOrDefault(typeof(T)) as T;
        public T AddComponent<T>() where T : MonoBehaviour, new()
        {
            var component = new T { gameObject = this };
            _components.Add(typeof(T), component);
            return component;
        }
    }

    public sealed class Transform { public void SetParent(Transform parent, bool worldPositionStays) { } }
}

public class Humanoid : MonoBehaviour
{
    public ZNetView? m_nview;
    public readonly VisEquipment m_visEquipment = new();
    public void Awake() { }
}
public sealed class VisEquipment
{
    public readonly int[] m_models = [0, 1];
    public readonly List<GameObject> m_chestItemInstances = new(), m_legItemInstances = new(),
        m_shoulderItemInstances = new(), m_utilityItemInstances = new(), m_trinketItemInstances = new();
    public GameObject? m_hairItemInstance, m_beardItemInstance, m_helmetItemInstance;
}
public sealed class Player : Humanoid
{
    public static Player? m_localPlayer;
    public string Name = "SameName";
    public string GetPlayerName() => Name;
    public int m_modelIndex, PublishedChanges;
    public string m_hairItem = "HairNone", m_beardItem = "BeardNone";
    public Vector3 m_hairColor;
    public int GetPlayerModel() => m_modelIndex;
    public string GetHair() => m_hairItem;
    public string GetBeard() => m_beardItem;
    public Vector3 GetHairColor() => m_hairColor;
    public void SetPlayerModel(int model) { m_modelIndex = model; PublishedChanges++; }
    public void SetHair(string hair) { m_hairItem = hair; PublishedChanges++; }
    public void SetBeard(string beard) { m_beardItem = beard; PublishedChanges++; }
    public void SetHairColor(Vector3 color) { m_hairColor = color; PublishedChanges++; }
    public Dictionary<string, string> m_customData = new();
    internal readonly SpeciesController Controller;
    public readonly ZNetView View;
    public Player()
    {
        m_nview = View = gameObject.AddComponent<ZNetView>();
        Controller = gameObject.AddComponent<SpeciesController>();
        Controller.Setup(this);
    }
}

public sealed class ZNetView : MonoBehaviour
{
    public bool Valid = true, Owner = true;
    public bool IsValid() => Valid;
    public bool IsOwner() => Owner;
    public readonly ZDO Data = new();
    public ZDO GetZDO() => Data;
}

public sealed class ZDO
{
    private readonly Dictionary<string, string> _strings = new();
    public readonly Dictionary<int, Vector3> Vectors = new();
    public int Writes;
    public void Set(string key, string value) { _strings[key] = value; Writes++; }
    public string GetString(string key, string fallback) => _strings.GetValueOrDefault(key, fallback);
    public void Set(int key, Vector3 value) { Vectors[key] = value; Writes++; }
    public Vector3 GetVec3(int key, Vector3 fallback) => Vectors.GetValueOrDefault(key, fallback);
}

internal static class OffsetKeys
{
    internal static int GetStableHashCode(this string key) => key switch
    {
        "ArcticFox.Furheim.Hair" => 1,
        "ArcticFox.Furheim.Helmet" => 2,
        "ArcticFox.Furheim.Beard" => 3,
        _ => throw new ArgumentException("Unexpected offset key: " + key)
    };
}

internal sealed class ConfigurationManagerAttributes { internal bool IsAdminOnly { get; set; } }

namespace BepInEx.Configuration
{
    internal sealed class ConfigEntry<T>(T value)
    {
        internal event EventHandler? SettingChanged;
        internal T Value
        {
            get;
            set { field = value; SettingChanged?.Invoke(this, EventArgs.Empty); }
        } = value;
    }
    internal sealed class ConfigDescription
    {
        public ConfigDescription(string text, object? values, ConfigurationManagerAttributes attributes)
        {
            if (!attributes.IsAdminOnly) throw new ArgumentException("Server rule is editable locally.");
        }
    }
    internal sealed class ConfigFile
    {
        internal static string Legacy = "fox";
        internal string ConfigFilePath { get; }
        internal bool SaveOnConfigSet { get; set; } = true;
        internal ConfigFile(string path = "test.cfg", bool saveOnInit = true) => ConfigFilePath = path;
        internal ConfigEntry<string> Bind(string section, string key, string value) =>
            !SaveOnConfigSet ? new ConfigEntry<string>(Legacy) : throw new InvalidOperationException("Writable legacy import.");
        internal readonly Dictionary<string, ConfigEntry<bool>> Entries = new();
        internal ConfigEntry<bool> Bind(string section, string key, bool value, object description)
        {
            if (section == "Server" && description is not ConfigDescription)
                throw new ArgumentException("Server rule has no sync attributes.");
            if ((section + key).IndexOfAny(['[', ']', '=', '\'']) >= 0) throw new ArgumentException("Invalid config key.");
            var entry = new ConfigEntry<bool>(value);
            Entries.Add(section + "/" + key, entry);
            return entry;
        }
    }
}

public sealed class FejdStartup
{
    public static FejdStartup? instance;
    public readonly List<PlayerProfile> m_profiles = new();
    public int m_profileIndex;
    public Player? Preview;
    public Player? GetPreviewPlayer() => Preview;
}

public enum SaveSystemSessionFlags { DontSaveCharacter }
public static class SaveSystem
{
    public static bool Disabled;
    public static bool HasSessionFlag(SaveSystemSessionFlags flag) => Disabled;
}
public sealed partial class ZNet
{
    public static ZNet instance = new();
    public bool Server = true;
    public bool IsServer() => Server;
    public bool Block;
    public bool HardSaveBlock() => Block;
}

public sealed class EnvMan
{
    public static EnvMan? instance;
    public bool m_debugTimeOfDay;
    public float m_debugTime;
}

public sealed class PlayerProfile(string filename, int source)
{
    public byte[] m_playerData = Array.Empty<byte>();
    public int m_fileSource = source;
    public string GetFilename() => filename;
    public string GetName() => filename;
    public bool Load()
    {
        m_playerData = Game.instance.Persisted.ToArray();
        return true;
    }
}

public sealed class Game
{
    private readonly PlayerProfile _profile = new("test", 0);
    public static readonly Game instance = new();
    public byte[] Persisted = Array.Empty<byte>();
    public bool Fail, Mismatch;
    public PlayerProfile GetPlayerProfile() => _profile;
    public void SavePlayerProfile(bool setLogoutPoint, bool isFromRpc)
    {
        if (setLogoutPoint || !isFromRpc) throw new Exception("Wrong save mode.");
        var player = Player.m_localPlayer!;
        string species = player.m_customData.GetValueOrDefault(RaceIdentity.Key, "unconfirmed");
        string body = player.m_customData.TryGetValue(BodyProportions.Key, out var value) ? "|" + value : "";
        _profile.m_playerData = Encoding.UTF8.GetBytes(
            $"saved:{species}|{player.m_modelIndex}|{player.m_hairItem}|{player.m_beardItem}|{player.m_hairColor}{body}");
        if (Fail) throw new IOException("Expected simulated write failure.");
        if (!Mismatch) Persisted = _profile.m_playerData.ToArray();
    }
}

namespace ValheimFurryProject
{
    internal static class Haircuts
    {
        internal static bool Compatible(string hair, string coat, int model) =>
            hair != "HairFurheim_Silverwind" || (SpeciesManager.SpeciesFor(coat) == "cat1" && model == 1);
    }
    internal static class Loc
    {
        internal static string T(string key) => key;
        internal static string F(string key, params object[] args) => key + string.Join(",", args);
    }
    internal static class CharacterCreationRace
    {
        internal static string Draft = RaceIdentity.Human;
        internal static string GetPreviewRace(Player player) => Draft;
        internal static BodyProportions Body;
        internal static BodyProportions GetPreviewBody(Player player) => Body;
    }
    internal static class Plugin
    {
        internal const string AzuEpiGuid = "Azumatt.AzuExtendedPlayerInventory";
        internal static class Log
        {
            internal static void LogInfo(string message) { }
            internal static void LogWarning(string message) { }
            internal static void LogError(string message) { }
        }
    }
}
