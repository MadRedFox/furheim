// Tombstone — old OnSpawned re-apply logic is gone.
// SpeciesController owns its own UpdateStates loop and starts polling as
// soon as ZNetView is valid; the first tick that sees a valid ZDO picks
// up ArcticFox.Furheim.Appearance naturally, and the SpeciesMenuPreview path covers the
// pre-spawn (FejdStartup) case. No explicit OnSpawned hook required.
namespace ValheimFurryProject;
