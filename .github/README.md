# Furheim

Furheim adds playable foxes, cats, deer, wolves and dragons to Valheim. Characters keep their skills and progression when they switch species. The core plugin handles character creation, saves, multiplayer appearance, equipment fitting, movement and physics.

**Looking to play?** Install Furheim through Thunderstore. This repository contains the core plugin source, translations and standalone tests. A checkout alone cannot produce a playable mod because the artwork and Unity asset bundles are distributed separately with the game-ready release.

## Run the standalone tests

Install the .NET 10 SDK and run these commands from the repository root. Both suites use test doubles and work without Valheim, Unity, Dynamic Bone or any mod files.

```sh
dotnet run --project tests/RaceIdentityChecks -c Release
dotnet run --project tests/PreviewRenderingChecks -c Release
```

The first suite covers character identity, save migration, menus, translations, equipment and multiplayer state. The second checks body mesh restoration and attachment transforms. Neither suite renders a frame in Unity.

## Find the code

- [Plugin.cs](../ValheimFurryProject/Plugin.cs) initializes the plugin and connects optional add-ons.
- [Identity](../ValheimFurryProject/Identity) defines save keys, character data and migration.
- [SpeciesMenu.cs](../ValheimFurryProject/SpeciesMenu.cs) and [CharacterCreationRace.cs](../ValheimFurryProject/CharacterCreationRace.cs) handle character customization.
- [BeastBodyPatch.cs](../ValheimFurryProject/BeastBodyPatch.cs) maps the species rig to the player. [ArmorFixPatch.cs](../ValheimFurryProject/ArmorFixPatch.cs) handles fitted equipment.
- [Translations](../ValheimFurryProject/Translations) contains the UI text. Keep the keys and numbered placeholders consistent across languages.

## Build with local dependencies

The [plugin project](../ValheimFurryProject/ValheimFurryProject.csproj) targets .NET Framework 4.8. A complete build requires the targeting pack, Valheim's managed assemblies, BepInEx with Harmony, Jotunn, licensed Dynamic Bone runtime scripts and access to the three matching private Furheim bundles. NuGet restores Krafs.Publicizer at build time.

Keep those inputs outside the checkout. For a Windows build, adjust the paths in this PowerShell example.

```powershell
dotnet build ValheimFurryProject -c Thunderstore `
  "-p:GamePath=D:\Games\Valheim" `
  "-p:BepInExPath=D:\Profiles\Default\BepInEx" `
  "-p:DynamicBoneSourcePath=D:\Licensed\DynamicBone\Scripts" `
  "-p:BundlePath=D:\Private\Furheim"
```

The project looks under `valheim_Data\Managed` for the game and Unity assemblies, and under `BepInEx\core` and `BepInEx\plugins\ValheimModding-Jotunn` for the mod libraries. For a different layout, set `GameManagedPath`, `BepInExCore` and the full DLL path in `JotunnPath`. The bundle directory must contain `species.bundle`, `armor.bundle` and `haircuts.bundle`.

The resulting `Furheim.dll` embeds the private bundles and compiles in Dynamic Bone. Keep build outputs, third-party sources and assets out of pull requests.

## License

The Furheim source code, tests, translations and documentation in this repository are available under the [MIT License](../LICENSE). The license does not cover Furheim artwork, models, textures, animations, bundles, asset production tools or third-party software.
