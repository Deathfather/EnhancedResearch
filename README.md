# Space Engineers [Enhanced] - Research

Spend Space Credits to unlock blocks, queue your next projects and keep researching while you're offline. Ship welders and grinders follow the same personal unlocks as the build menu.

**One Torch server plugin. One Steam Workshop mod.** Players join with the standard Space Engineers PC client. Steam downloads [Research](https://steamcommunity.com/sharedfiles/filedetails/?id=3855812688) when you connect. No client plugin is needed.

Multiplayer testing has been completed on Torch. Torch is the only server platform tested so far.

## Playing

Open **G > Open Research**, press **Alt+R**, or type `/research` in chat. **View Variants** shows the blocks included in each technology.

- **Research queue:** One project trains at a time. Reorder projects freely. Canceling a project preserves your payment and progress for when you resume.
- **Training speed:** By default, research runs at 5x online and for 60 seconds after disconnecting, then continues at 1x offline. Ordinary blocks built without Computers take half the normal time. Prototech takes 50% longer, even without Computers.
- **Finish Now:** Review the price and confirm to finish your active technology with Space Credits. Engineering certifications cannot be bought out.
- **Ship tools:** Open a ship welder or grinder in the control panel to manage targets and paint filters. Welding requires research for both the welder and its target. A researched grinder can salvage blocks you haven't unlocked.

Research works with vanilla blocks and other block mods. Space Engineers [Enhanced] adds tiered blocks and Quantum technology. Research does not grant DLC ownership.

## Server setup

1. [Download the Torch plugin](https://github.com/Deathfather/EnhancedResearch/releases/latest). Back up your world, research data and settings. Standalone script saves are not imported automatically.
2. Stop Torch. Place `EnhancedResearch-Torch-0.1.14.zip` in the Plugins folder without extracting it. Replace any older Research ZIP. If upgrading from separate ship tools, remove their old server plugin and manually listed Workshop item.
3. Start your Steam Survival world with Economy enabled. Torch loads the Research Workshop mod automatically by default.

If you maintain a Torch plugin list, add `8ed3b686-1e68-4d5d-92c1-b1247980319c`. To manage the mod list manually, turn off `AutoLoadWorkshopInterfaces` and add [Research on Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3855812688) once.

Configure training rates, prices and free blocks in the Research panel in Torch, or edit `EnhancedResearch.Settings.xml` with the server stopped. The Welders & Grinders tab controls ship tools. Restart Torch to apply settings.

[MIT License](LICENSE)
