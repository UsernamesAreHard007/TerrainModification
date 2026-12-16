# Terrain Modification (AuroraPatch mod)

**Targets Aurora C# 3.3.1.** (Hard-coded to 3.3.1 obfuscated member names; validates every target at startup and disables itself cleanly if a future Aurora build changes them.)

Adds a **Terrain** dropdown and **Apply (10k Wealth)** button directly to the **Economics** window's **Environment** tab, letting you change a colonized body's terrain to any terrain type Aurora itself considers valid for that body:

| UI Control | Location | Behavior |
|---|---|---|
| **Terrain Dropdown** | Economics window → Environment tab (top row) | Lists all terrain types valid for the selected colony's body (matching base terrain family, temperature, atmosphere, hydrographics, and gas rules) |
| **Apply (`10k Wealth`)** | Next to the Terrain dropdown | Immediately switches the body's terrain, deducts **10,000 wealth**, and logs the expense under **Terrain Modification** in your empire's wealth ledger |

The controls hide themselves whenever **Spacemaster** mode is turned on so they never overlap Spacemaster's own row controls.

<img width="1042" height="865" alt="Screenshot 2026-12-16 002848" src="https://github.com/user-attachments/assets/ec4ef618-e7eb-4de5-83e8-99c6afdae2c5" />


> [!CAUTION]
> **Do not report bugs on a modded save file.** Never submit bug reports to the Aurora developer using a save file created or played with this (or any other) mod installed.

## What problem it solves

In vanilla Aurora, terraforming alters atmospheric gases and temperature, but a body's underlying terrain classification only updates automatically under specific transitions or via Spacemaster mode. If you want a legitimate, non-cheat way to reshape a colony's surface environment within the bounds of what that planet can physically support, this mod lets you pay **10,000 wealth** to transition the body to any terrain type Aurora's own rules deem valid for its current physical and atmospheric conditions.

## Install

1. Ensure **AuroraPatch** is already installed in your Aurora folder (providing `AuroraPatch.exe` and `0Harmony.dll`).
2. Download the release `.zip` and extract it into `<Aurora>\Patches\` so that `TerrainModification.dll` sits inside `<Aurora>\Patches\TerrainModification\`.
3. Launch Aurora via `AuroraPatch.exe` and check the AuroraPatch log for:
   ```text
   [TerrainModification] Wealth category 'Terrain Modification' (ID 61) ready.
   [TerrainModification] Watching for the Economics window.

## Building from source

If you prefer to compile the mod yourself:

1. Ensure the **.NET Framework 4.8 targeting pack** and **.NET SDK** are installed.
2. Clone or download this repository, open a terminal in the project folder, and run:
   ```powershell
   dotnet build -c Release -p:AuroraRoot="C:\Path\To\Aurora"
