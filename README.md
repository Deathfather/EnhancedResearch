# Space Engineers [Enhanced] - Research

Timed, per-player research for Space Engineers 1 servers running Torch. Players spend Space Credits on technologies, queue projects and keep training offline. Their unlocks also govern ship welders and grinders.

**Server owners install one Torch plugin.** Players can use the regular Space Engineers PC client. Steam supplies the Workshop interface when they join. Pulsar is optional with the default configuration.

## Install

1. Back up the world, research data, plugin configuration and previous binaries. Test on a copy, particularly if you are switching from another progression system. Standalone script saves are not automatically imported.
2. Stop Torch. Put `EnhancedResearch-Torch-0.1.13.zip` in its Plugins folder without extracting it. Replace the old Research package and remove the separate Welders & Grinders server plugin.
3. For a local build that is not in the Torch catalog, use [Torch's local plugin setup](https://wiki.torchapi.com/en/plugin-development). If you maintain a plugin list, keep the other entries and include the Research GUID: `8ed3b686-1e68-4d5d-92c1-b1247980319c`.
4. Start a Steam Survival world with Economy enabled. Verify that Research initializes, then connect as a normal player and press **Alt+R**. You can also use **G > Open Research** or type **/research** in chat.

Use stock blocks, add other block mods, or install Space Engineers [Enhanced] for tiered blocks and Quantum technology. The plugin builds the catalog from the installed definitions. It does not install block packs.

### Workshop interfaces

On Steam servers, automatic loading requests the Research interface and the Welders & Grinders terminal interface. Core Framework (Alpha) uses Research (Alpha) instead of regular Research. Do not load both Research interfaces, Legacy progression, or standalone research scripts together. Cross-platform worlds are excluded from automatic loading.

For manual management, disable `AutoLoadWorkshopInterfaces` and choose the matching items:

| Interface | Steam Workshop ID |
| --- | --- |
| Research | 3855812688 |
| Research (Alpha) | 3820743815 |
| Welders & Grinders | 3820977263 |

## Research and ship tools

- **Queue:** One technology trains at a time. Reordering preserves work. Canceling a paid job keeps its original payment and earned time so it can be resumed.
- **Training:** By default, online research runs at 5x. After 60 seconds disconnected it continues at 1x. Ordinary blocks with known recipes that use no Computers take half time. Prototech takes 50% longer regardless of Computers.
- **Finish Now:** Get a quote for the active technology in the window or with `!research finish`. Use `!research confirm TOKEN` to accept the quoted price. Certifications cannot be bought out.
- **Construction:** The server checks unlocks. A ship welder requires permission for the tool and the target. A researched grinder can salvage a target that has not been researched. Research does not grant DLC ownership.

Configure rates, pricing and exemptions in the Research tab in Torch, or edit `EnhancedResearch.Settings.xml` while stopped. The Welders & Grinders tab controls ship tools. Restart after changing settings. In-place upgrades are off by default.

## Build and check

Use Windows, the .NET 10 SDK, .NET Framework 4.8 reference assemblies and your own Torch and game installations. Set the `TorchRoot` environment variable to the Torch installation directory. By default the build uses its DedicatedServer64 assemblies. Set `GameBin` to override this. Machine-specific MSBuild settings can go in the ignored `Local.Build.props` file.

```powershell
./tools/Build-Server.ps1
dotnet run --project tests/EnhancedResearch.Tests -c Release -f net48
dotnet run --project tests/EnhancedResearch.Tests -c Release -f net10.0
```

The packaging script builds the server and runs a detached check of the compiled plugin. It writes the ZIP and checksum under `dist`. It does not launch Torch, change a world or publish anything.

For contributors: `src/EnhancedResearch.Core` holds the rules and persistence. `src/EnhancedResearch.Torch` hosts the server and compiles the code in `src/EnhancedWeldersGrinders`. `WorkshopCompanion` contains the regular Workshop UI. `src/EnhancedResearch.Client` is the separate optional Pulsar interface. To build client projects use the matching game client assemblies and, for Pulsar, set `PulsarRoot`.

### Test before deploying

Automated checks do not replace a multiplayer test. On a disposable world, connect two ordinary accounts. Verify a locked block stays locked for the second player after the first completes it. Check manual and projected construction, welding, grinder salvage, and DLC restrictions. Buy and queue research, save, restart, and reconnect. Confirm one debit, the same queue order and retained progress.

## License

[MIT](LICENSE) covers the original project code. Space Engineers, Torch and other third-party dependencies are not bundled and retain their own licenses.
