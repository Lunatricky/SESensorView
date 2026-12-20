# SE Sensor View (Pulsar Client Plugin + Torch Server Companion)

War Thunder Sensor View-inspired missile testing, DX11 silhouette shader, telemetry overlay, and server-truth track streaming for Space Engineers.

## Features
- **Phase 1 — Trails, Telemetry & SP Slow-Mo:**
  - Persistent 3D color-coded flight ribbons (Own = Yellow, Friendly = Cyan-Blue, Enemy = Red, Neutral = Light Grey), G-load thickness scaling, velocity vectors, and post-impact markers.
  - Custom PB missile impact detection (B1): triggers impact markers on grid destruction, sudden deceleration (> 35 m/s in 1 tick), or sudden block-count loss while moving.
  - 2D HUD telemetry boxes (name, distance, speed, G-load, flight time).
  - Offline single-player slow-motion (1.0x, 0.5x, 0.25x, 0.1x, Paused) and +1 tick stepping with smooth spectator camera.
- **Phase 2 — War Thunder Sensor View DX11 Shader Pass:**
  - Works in any camera or cockpit.
  - Darkens and desaturates the world into War Thunder's muted purplish-slate Sensor View with subtle depth-edge contours while keeping bright neon trails vivid.
  - Flat glowing team-colored grid highlights over the muted world, occluded by terrain by default with an X-Ray toggle (Ctrl+Alt+X or Settings).
- **Phase 3 — Torch Server Companion (TorchPlugin/):**
  - Streams server-truth grid/missile tracks and impact events over channel 49271 to subscribed clients, removing MP prediction jitter and extending visibility past sync range.
  - Configurable via Instance/SensorViewServer.cfg (Enabled, AllowAllPlayers, UpdateRateHz, BroadcastRangeMeters).

## Default Hotkeys (all require Ctrl+Alt)
- Ctrl+Alt+V - Toggle Sensor View overlay & shader pass
- Ctrl+Alt+X - Toggle X-Ray mode (terrain occluded vs see-through)
- Ctrl+Alt+C - Clear all trails and impact markers
- Ctrl+Alt+- / Ctrl+Alt+= - Slower / faster simulation speed (offline SP only)
- Ctrl+Alt+P - Pause / Resume simulation (offline SP only)
- Ctrl+Alt+. - Step +1 simulation tick while paused (offline SP only)
- Ctrl+Alt+; - Open Sensor View settings dialog (also via Pulsar Plugins gear icon)

## Script Phase-Colored Trails (opt-in PB protocol)
Untagged grids keep their team color. A programmable block on a tracked grid can opt in either way (case-insensitive, polled ~6 Hz):

```csharp
Echo("[SV:TERMINAL]");        // or Echo("SV_PHASE: BOOST") / Echo("SV_PHASE=CRUISE")
```
or in the PB's Custom Data:
```ini
[SensorView]
Phase=TERMINAL
Color=#FF2030   ; optional override
```
Built-in colors: DETACH (silver), BOOST (amber), CRUISE (sky-blue), LOCK (magenta), TERMINAL (crimson), ORBIT_CLIMB (teal), AUTO_LAND (gold), DOCK (emerald), HOLD (lavender). Other names get a stable hashed bright color. The HUD label shows `Name [PHASE]`. Toggle with *Script Phase-Colored Trails* in Settings. Note: in multiplayer, Echo text is only visible to clients if the game syncs the PB's detailed info; Custom Data is always synced.

## Building
    dotnet build C:\Users\Morto\source\repos\SESensorView\SESensorView.sln -c Release
