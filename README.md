# Aircraft Low-Altitude Jet Water Spray — Nuclear Option (0.35)

A **BepInEx 5** client-side visual effects plugin for **Nuclear Option 0.35**, compatible with **NOMM** (Nuclear Option Mod Manager).

## Features
- **Continuous Foaming Water-Surface Trail Ribbon**: Renders a seamless, dynamic 13-vertex-wide procedural mesh ribbon directly on top of the ocean surface (zero discrete oval particle stamps) with a **smooth, corner-free rounded V-bow** directly beneath the aircraft. Features longitudinal jet-wash foam streaks, twin aerated vortex shoulders, soft leading-edge alpha feathering over the first ~13% of the trail, lateral turbulent expansion as it ages, automatic day/night light matching, clean breaks over land/high altitude, and `Datum.origin` local space so it never glitches during floating-origin shifts.
- **Altitude-Responsive Towering 3D Jet-Blast Mist**: Blasts turbulent 3D water spray upward and aft behind low-flying jets with realistic air-drag deceleration, gravity arc, billowing expansion, turbulence, and throttle/afterburner scaling. The lower you skim over the waves, the higher the spray rockets — rising above the aircraft's own altitude on very low passes.
- **Bank-Aware Wingtip-Vortex Spray Curtains**: Twin counter-rotating spray walls erupt outward and upward beneath each wingtip, intensifying on the low wing when banking close to the water.
- **Open-Water Aware**: Works over both the ocean and elevated lakes (`WaterManager`), and automatically stops over land, runways, bridges, and carrier decks.
- **Player & AI Aircraft**: Works on all aircraft by default (or switch `PlayerOnly = true` in config).
- **In-Flight Toggle**: Press **F11** (configurable) to toggle on/off mid-flight with a HUD notice.

## AI Assistance Disclosure
In accordance with the [NOMNOM Mod Submission Policy](https://github.com/KopterBuzz/NOMNOM#mod-submission-acceptance-policy): **this mod was created with substantial generative and agentic AI assistance**, including C# implementation, procedural foam texture generation, build scripting, and release packaging.

## Assets & Licensing
- **No game assets are redistributed.** The water-surface foam ribbon texture is procedurally generated in code at runtime, and the 3D mist plumes clone in-memory particle systems already loaded by the user's local copy of Nuclear Option.
- Released under the [MIT License](LICENSE).

## Installation
### Via NOMM (Recommended)
Download `AircraftWaterSpray-1.3.2.zip` from the latest GitHub Release and import it in NOMM (**Add From Files**), or install directly once listed in NOMNOM.

### Manual (BepInEx 5)
1. Ensure **BepInEx 5** is installed in your Nuclear Option directory.
2. Extract `AircraftWaterSpray-1.3.2.zip` into `<Nuclear Option>/BepInEx/plugins/AircraftWaterSpray/`.

## Configuration
Edit `<Nuclear Option>/BepInEx/config/com.aircraftwaterspray.nuclearoption.cfg` (or use BepInEx Configuration Manager with `F1` in-game):
- `[General]`
  - `Enabled` (default `true`)
  - `ToggleKey` (default `F11`)
  - `PlayerOnly` (default `false`)
- `[Trigger]`
  - `MaxAltitude` (default `55.0` m)
  - `MinSpeed` (default `25.0` m/s)
  - `FullIntensitySpeed` (default `160.0` m/s)
  - `BehindOffset` (default `8.0` m)
  - `AltitudeTrailSlope` (default `0.45`)
- `[Appearance]`
  - `EnableSurfaceTrail` (default `true`)
  - `EnableExhaustPlume` (default `true`)
  - `EnableWingtipVortices` (default `true`)
  - `SurfaceTrailWidth` (default `1.0`)
  - `SurfaceTrailOpacity` (default `1.0`)
  - `SurfaceTrailLifetime` (default `4.5` s)
  - `SprayScale` (default `1.0`)
  - `SprayHeight` (default `1.0`)
  - `SprayDensity` (default `1.0`)
  - `SprayOpacity` (default `1.0`)
  - `SprayLifetimeMultiplier` (default `1.0`)
- `[Performance]`
  - `MaxParticlesPerSystem` (default `1500`)
- `[Debug]`
  - `VerboseLogging` (default `false`)

## Building from Source
The build system follows XDG base directory conventions (`XDG_DATA_HOME`, `XDG_CONFIG_HOME`, `WINEPREFIX`) and automatically discovers your Steam / NOMM Nuclear Option installation with no hardcoded paths.

```bash
# Auto-detect game path (or override with GAME_DIR="/path/to/Nuclear Option")
./build.sh
```

Or with the .NET SDK:

```bash
dotnet build -c Release -p:GameDir="/path/to/Nuclear Option"
```
