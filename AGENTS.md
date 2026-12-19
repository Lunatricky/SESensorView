# AGENTS.md — SE Sensor View

## Repo-Only Confinement (Hard Rule)
- You may **only** create, modify, move, or delete files inside this repository (`C:\Users\Morto\source\repos\SESensorView`).
- **Never** modify files outside this repo: do not touch Pulsar configs (`sources.xml`, `Current.xml`), Torch configs (`Torch.cfg`, `Plugins/`), `%APPDATA%\SpaceEngineers`, or sibling repos.
- You may read policy/roadmap files in `C:\Users\Morto\source\repos\MD files` as **read-only reference**:
  - `Shared\COMMON_RULES.md`
  - `Shared\agent-rules\README.md`
  - `Plugins\00-plugin-guidelines.md`
  - `Plugins\SESensorView\00-roadmap.md`
- Never run `git push` unless explicitly instructed by the owner.

## Architecture & Compiler Rules
- Solution: `SESensorView.sln`
  - `ClientPlugin/SESensorView.csproj` — Pulsar Legacy client plugin (`net48`, `x64`, **C# 7.3**).
  - `TorchPlugin/SensorViewServer.csproj` — Torch dedicated server companion (`net48`, `x64`, **C# 7.3**).
- **Strict C# 7.3:** Pulsar compiles `ClientPlugin/` from source. Never use C# 8+ features (`using var`, switch expressions, `??=`, ranges, nullable annotations, file-scoped namespaces).
- Keep `ClientPlugin/` and `TorchPlugin/` cleanly separated so `SensorView.xml` (`SourceDirectories = ClientPlugin`) compiles without Torch references.
- Guard all `VRage.Render11` / SharpDX calls with `try/catch` and clean up GPU/Harmony resources on world unload and `Dispose()`.
- Avoid per-frame LINQ or heap allocations in `Draw` / `Update` / HUD callbacks.
- Gate all time-control features (slow-mo, pause, tick-stepping) strictly to offline single-player and reset to `1.0x` on unload.

## Build & Verification
Run before finishing any task:
```powershell
dotnet build SESensorView.sln -c Release
```
Requirement: **0 errors, 0 warnings** across both projects. Keep diffs small and commit only your intended changes (never `git add -A` blindly).
