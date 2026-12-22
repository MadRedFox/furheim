using System.Text;
using ValheimFurryProject;

int checks = 0;
void Check(bool result, string message)
{
    if (!result) throw new Exception(message);
    checks++;
}

var config = new BepInEx.Configuration.ConfigFile();
SpeciesConfig.Init(config);
SpeciesManager.Init();
Check(config.Entries.Count == 2 && SpeciesConfig.AllowSpeciesChange && !SpeciesConfig.EnableRacialFeatures,
    "Unexpected species settings.");
SpeciesConfig.SetArmorHidden("Test'[Fox]", true);
Check(SpeciesConfig.IsArmorHidden("Test'[Fox]") && !SpeciesConfig.IsArmorHidden("Test"),
    "Character appearance settings did not stay separate.");
Check(config.Entries.Keys.All(key => key is "Server/AllowSpeciesChanges" or "Server/EnableRacialFeatures" ||
    (key.StartsWith("Character.") && key.EndsWith("/HideArmor"))), "Unexpected gameplay setting.");

var player = new Player();
Player.m_localPlayer = player;
var controller = player.Controller;
var zdo = player.View.Data;
const string otherKey = "OtherMod.Race";
const string otherNetworkKey = "OtherMod.NetworkSpecies";
player.m_customData[otherKey] = "reference";
zdo.Set(otherNetworkKey, "reference");
Check(!CharacterRace.TryGet(player, out _), "Another mod locked this character.");
controller.UpdateStates();
Check(controller.CurrentSpecies == "fox", "Legacy config did not load.");
Check(zdo.GetString("ArcticFox.Furheim.Appearance", "") == "fox", "Legacy species was not replicated.");
Check(!CharacterRace.TryGet(player, out _), "Reading config committed an unconfirmed character.");
int writes = zdo.Writes;
controller.UpdateStates();
Check(zdo.Writes == writes, "Unchanged species wrote to ZDO.");

var preview = new Player();
preview.View.Valid = false;
FejdStartup.instance = new FejdStartup { Preview = preview };
preview.Controller.SpeciesMenuPreview();
Check(preview.Controller.CurrentSpecies == RaceIdentity.Human, "New character inherited the last selected species.");
CharacterCreationRace.Body = new(115, 100);
foreach (var (code, _, _) in SpeciesSelectionChecks.Coats)
{
    CharacterCreationRace.Draft = code;
    preview.Controller.SpeciesMenuPreview();
    Check(preview.Controller.CurrentSpecies == code, $"Creation preview did not switch to '{code}'.");
    Check(preview.Controller.Proportions.Matches(CharacterCreationRace.Body), "Creation preview lost body settings.");
}
CharacterCreationRace.Body = default;
Check(preview.View.Data.Writes == 0 && preview.m_customData.Count == 0, "Browsing wrote persistent state.");
Check(!SpeciesEquip.Set(preview, "fox"), "Menu preview could overwrite a live character.");
FejdStartup.instance = null;
preview.Controller.ApplyForeignSpecies("fox");
Check(preview.Controller.CurrentSpecies == "fox" && preview.View.Data.Writes == 0, "Inventory preview wrote a ZDO.");

Game.instance.Fail = true;
Check(!SpeciesEquip.Set(player, "fox_polar") && !CharacterRace.TryGet(player, out _),
    "Failed writes must restore the absence of a legacy identity.");
Game.instance.Fail = false;
Check(RaceIdentity.TryCommit(player.m_customData, RaceIdentity.Human), "Cannot commit Human.");
Check(!RaceIdentity.TryCommit(player.m_customData, "fox"), "Confirmation silently replaced a saved species.");
Check(CharacterRace.TryGet(player, out var race) && race == "", "Human was treated as unconfirmed.");
controller.UpdateStates();
Check(controller.CurrentSpecies == RaceIdentity.Human && zdo.GetString("ArcticFox.Furheim.Appearance", "?") == "", "Human retained a fox body.");
Check(SpeciesEquip.Set(player, "fox_polar"), "In-game selection failed.");
Check(controller.CurrentSpecies == "fox_polar" && zdo.GetString("ArcticFox.Furheim.Appearance", "") == "fox_polar",
    "Successful save was not published.");
Check(player.m_customData[otherKey] == "reference" && zdo.GetString(otherNetworkKey, "") == "reference",
    "Selecting a species changed another mod's data.");
Check(!SpeciesEquip.Set(player, "reference"), "Unknown species could be selected.");
var profile = Game.instance.GetPlayerProfile();
byte[] saved = profile.m_playerData;
config.Entries["Server/AllowSpeciesChanges"].Value = false;
Check(!SpeciesEquip.Set(player, "fox"), "Disabled changes were allowed.");
config.Entries["Server/AllowSpeciesChanges"].Value = true;
Game.instance.Fail = true;
Check(!SpeciesEquip.Set(player, "fox"), "A failed write reported success.");
Game.instance.Fail = false;
Game.instance.Mismatch = true;
Check(!SpeciesEquip.Set(player, "fox"), "A mismatched read-back reported success.");
Game.instance.Mismatch = false;
SaveSystem.Disabled = true;
Check(!SpeciesEquip.Set(player, "fox"), "A no-save session changed species.");
SaveSystem.Disabled = false;
ZNet.instance.Block = true;
Check(!SpeciesEquip.Set(player, "fox"), "Hard save block ignored.");
ZNet.instance.Block = false;
player.View.Owner = false;
Check(!SpeciesEquip.Set(player, "fox"), "Non-owner could change species.");
player.View.Owner = true;
Check(ReferenceEquals(profile.m_playerData, saved) && CharacterRace.GetEffective(player) == "fox_polar" &&
    zdo.GetString("ArcticFox.Furheim.Appearance", "") == "fox_polar", "Failed selection changed the character.");
var reloaded = new Player { Name = "Renamed", m_customData = new(player.m_customData) };
Player.m_localPlayer = reloaded;
BepInEx.Configuration.ConfigFile.Legacy = "";
reloaded.Controller.UpdateStates();
Check(reloaded.Controller.CurrentSpecies == "fox_polar", "Character depended on its old name or config.");
Check(!SpeciesEquip.Set(player, ""), "Stale menu could apply to a new character.");
foreach (var (code, _, _) in SpeciesSelectionChecks.Coats)
{
    Check(SpeciesEquip.Set(reloaded, code) && reloaded.Controller.CurrentSpecies == code &&
        reloaded.m_customData[RaceIdentity.Key] == code && reloaded.View.Data.GetString("ArcticFox.Furheim.Appearance", "") == code &&
        Encoding.UTF8.GetString(Game.instance.Persisted).StartsWith($"saved:{code}|", StringComparison.Ordinal),
        $"Failed to persist and replicate '{code}'.");
    Check(!SpeciesEquip.Set(reloaded, code + "_F") && reloaded.Controller.CurrentSpecies == code,
        $"An asset name replaced the saved species code '{code}'.");
}
Check(SpeciesEquip.Set(reloaded, ""), "Could not return to Human.");
Check(reloaded.Controller.CurrentSpecies == RaceIdentity.Human && reloaded.View.Data.GetString("ArcticFox.Furheim.Appearance", "?") == "",
    "In-game Human selection did not restore the body.");
reloaded.m_customData[RaceIdentity.Key] = "future";
reloaded.Controller.UpdateStates();
Check(reloaded.Controller.CurrentSpecies == RaceIdentity.Human && CharacterRace.GetEffective(reloaded) == "future",
    "Unknown identity was discarded or used for rendering.");
var remote = new Player();
remote.View.Owner = false;
foreach (var (code, _, _) in SpeciesSelectionChecks.Coats)
{
    remote.View.Data.Set("ArcticFox.Furheim.Appearance", code);
    int before = remote.View.Data.Writes;
    remote.Controller.UpdateStates();
    Check(remote.Controller.CurrentSpecies == code && remote.View.Data.Writes == before && remote.m_customData.Count == 0,
        $"Remote player failed to display '{code}' or wrote persistent data.");
}
remote.View.Data.Set("ArcticFox.Furheim.Appearance", "future");
int remoteWrites = remote.View.Data.Writes;
remote.Controller.UpdateStates();
Check(remote.Controller.CurrentSpecies == RaceIdentity.Human && remote.View.Data.Writes == remoteWrites &&
    remote.View.Data.GetString("ArcticFox.Furheim.Appearance", "") == "future", "Unknown remote species was overwritten or rendered.");

byte[] prefix = { 34, 0, 0, 0, 255, 13, 7, 99 };
byte[] suffix = { 8, 7, 6, 0, 255, 44, 1, 2, 3, 4 };
using var fixture = new MemoryStream();
using (var writer = new BinaryWriter(fixture, Encoding.UTF8, true))
{
    writer.Write(prefix);
    writer.Write(1);
    writer.Write(otherKey);
    writer.Write("untouched \u2603");
    writer.Write(suffix);
}
byte[] original = fixture.ToArray();
byte[] migrated = RaceSaveData.Insert(original, prefix.Length, "fox");
Check(original.SequenceEqual(fixture.ToArray()), "Migration modified the original.");
using (var reader = new BinaryReader(new MemoryStream(migrated), Encoding.UTF8))
{
    Check(reader.ReadBytes(prefix.Length).SequenceEqual(prefix), "Prefix changed.");
    Check(reader.ReadInt32() == 2, "Custom-data count is wrong.");
    Check(reader.ReadString() == otherKey && reader.ReadString() == "untouched \u2603", "Other data changed.");
    Check(reader.ReadString() == RaceIdentity.Key && reader.ReadString() == "fox", "Missing Furheim identity.");
    Check(reader.ReadBytes(suffix.Length).SequenceEqual(suffix) && reader.BaseStream.Position == migrated.Length,
        "Trailing bytes changed.");
}
Check(RaceSaveData.Insert(migrated, prefix.Length, "fox").SequenceEqual(migrated), "Migration was not idempotent.");
void Reject(byte[] data, int offset)
{
    try { RaceSaveData.Insert(data, offset, "fox_polar"); }
    catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
    {
        Check(CharacterRace.IsSaveError(ex), "UI failed to recognize an invalid save.");
        return;
    }
    throw new Exception("Unsafe migration was accepted.");
}
Reject(migrated, prefix.Length);
Reject(original, -1);
Reject(original.Take(prefix.Length + 6).ToArray(), prefix.Length);
MigrationChecks.Run(Check);
SpeciesSelectionChecks.Run(Check);
DevMenuChecks.Run(Check, config);
SpeciesMenuChecks.Run(Check, config);
HairPositionChecks.Run(Check);
EquipmentVisibilityChecks.Run(Check);
InventoryPreviewChecks.Run(Check);
Console.WriteLine($"Passed {checks} identity, selector, preview, hair, equipment and replication checks.");
