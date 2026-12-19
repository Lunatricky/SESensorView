# SE Sensor View (Pulsar Client Plugin - Phase 1)

War Thunder Sensor View-inspired missile testing and telemetry overlay for Space Engineers (Pulsar Legacy net48).

## Features (Phase 1)
- **3D Persistent Trails**: Color-coded glowing flight ribbons for moving grids and vanilla rockets (Own = Yellow, Friendly = Cyan-Blue, Enemy = Red, Neutral = White/Grey), with G-load thickness scaling, velocity vectors, and post-impact markers.
- **2D HUD Telemetry Tags**: Screen-space callout boxes showing grid name, distance, speed (m/s), smoothed G-load, and flight time.
- **Offline Single-Player Slow-Motion & Tick-Step**: Scale simulation speed (1.0x, 0.5x, 0.25x, 0.1x, Paused) or advance +1 simulation tick at a time while keeping Havok physics & PB Update1 scripts at their native 1/60s step and keeping the spectator camera smooth. Automatically disabled in multiplayer.
- **Persistent Settings & In-Game Config Dialog**: Saved to %APPDATA%\SpaceEngineers\Storage\SensorView.xml, accessible via Pulsar's Plugins gear icon or Ctrl+Alt+;.

## Default Hotkeys
All hotkeys require Ctrl+Alt:
- Ctrl+Alt+V - Toggle Sensor View overlay
- Ctrl+Alt+C - Clear all trails and impact markers
- Ctrl+Alt+- - Slower simulation speed (offline SP only)
- Ctrl+Alt+= - Faster simulation speed (offline SP only)
- Ctrl+Alt+P - Pause / Resume simulation (offline SP only)
- Ctrl+Alt+. - Step +1 simulation tick while paused (offline SP only)
- Ctrl+Alt+; - Open Sensor View settings dialog

## Installing in Pulsar Legacy
1. Launch Pulsar Legacy with -sources (Legacy.exe -sources).
2. In the Space Engineers main menu, click **Plugins** -> **Sources** -> **Add Development Folder**.
3. Browse to C:\Users\Morto\source\repos\SESensorView and select SensorView.xml.
4. Tick **Sensor View** in the Plugins list, apply, and restart the game.

## Building Locally
    dotnet build C:\Users\Morto\source\repos\SESensorView\SESensorView.sln -c Release
