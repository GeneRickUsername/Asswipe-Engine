# Asswipe Engine

A C# / .NET 10 procedural-animation and deep-simulation game engine built on **Arch ECS**, **Vulkan** (deferred rendering + inline ray-traced shadows & reflections), and **BepuPhysics**, targeting **300 concurrent players** via a thin relay server and client-side simulation with shifting space origins.

## Core Design Pillars

- **Procedural Animation (David Rosen Philosophy):** Few authored keyframes (`Assets/Prototypes/Poses/*.yml`) blended via baked poses (`PoseBaking.BlendBaked`), driven by center-of-mass dynamics, `SecondOrderDynamics` springs, pendulum ledge/climb physics, and runtime FABRIK IK (`FABRIKSolverSystem`).
- **Diegetic Physical Interaction:** Alt-click world entities (`AltClickEvent`) and held items (`CloseLookView`), physical 1D firearm mechanism dragging & cycling (`MechanismSimulation`), multi-axis machine controls (`ControlKind.Joystick`, detented levers, cranks), and directional scabbard/belt-loop draws (`DrawPhysics`).
- **Deep Simulation (SS13-Inspired):** Layered anatomical damage (`BodyLayerSystem` → `BodySystem` → `WoundSystem` → `CirculationSystem` → `NerveSystem`), fluid/pipe/gas networks (`PipeSystem`, `RoomAirSystem`), PCB/power/data/mechanical machines, and throughput-based factory logistics.
- **HackMaster "Inspired" Skills & Rolls:** Penetrating dice (`d20p`, `d100p`, `d1000p`), opposed contests, skill mastery (`0..100`) & improvement checks (`SkillSystem`, `SkillWorkSystem`), and combat fumble tables (`FumbleTables.yml`).
- **300-Player Scale:** Thin server authentication/relay + PVS, client-side simulation, hybrid Bepu/Verlet ragdoll LOD, per-box greedy block meshing, and 300-player Acoustic LOD (`SoundSystem`).

## Repository Layout

| Directory | Purpose |
|---|---|
| `Asswipe.Engine` | Low-level ECS runtime, `EntitySystem`, `EventBus`, math/extension utilities |
| `Asswipe.Shared` | Shared components, prototypes, movement, 1D firearm mechanisms, skills/rolls, body/fluids/pipes/machines/vehicles |
| `Asswipe.Client` | Vulkan renderer, procedural audio synthesizer & acoustics, animation/IK/ragdoll, diegetic UI & 9 in-engine editors |
| `Asswipe.Server` | Thin authoritative/relay server, PVS replication, auth, item/ship/car authority |
| `Assets/Prototypes` | YAML data definitions for entities, weapons, armor, poses, combat graphs, skills, audio, UI, blocks, and maps |
| `Assets/Shaders` | Runtime-compiled GLSL 450 shaders (G-buffer, deferred lighting, RT shadows, ocean FFT/shoaling, blood, wormholes) |
| `Asswipe.IntegrationTests` | Unit and integration test suites |
| `docs/` | Engine architecture and authoring conventions ([docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)) |

## Building & Testing (Windows PowerShell)

Single-node `Release` build (avoids MSBuild server lock issues on Windows):

```powershell
dotnet build "Asswipe.Client\Asswipe.Client.csproj" -c Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false
```

Fast unit test suite (<150 ms):

```powershell
dotnet test "Asswipe.IntegrationTests\Asswipe.IntegrationTests.csproj" -c Release --no-build --filter "FullyQualifiedName~CombatMovementRulesTests|FullyQualifiedName~RollTests|FullyQualifiedName~ConditionRollTests" --blame-hang-timeout 15s --verbosity minimal
```

## Asset Conventions

### Custom Mesh UV Channels (`VulkanMeshManager.cs`)
- **`UV0` (`TEXCOORD_0`):** Packed `[0, 1]` UV map.
- **`UV1` (`TEXCOORD_1`):** `X` = material slot index `(i + 0.5) / slotCount` in `[0, 1]`; `Y` = per-part random variation in `[0, 1]`.
- **`UV2` (`TEXCOORD_2`):** World-scale detail UV map extending past `[0, 1]` for tiled detail textures.

### Prototypes
- All prototype files live under `Assets/Prototypes/` using `.yml` extension and are auto-loaded by `PrototypeManager`.
- UI screens and studio editors live under `Assets/Prototypes/UI/` (menus are modularized under `Assets/Prototypes/UI/Menus/`).

## Documentation
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — ECS phases, pose evaluation stages, event bus, firearm mechanisms, and 300-player performance guidelines.
- `.qwen/skills/` — Coding conventions and system-slicing checklists for contributors and AI agents.

Owner Remark:
Hey, this is an engine I made. I'll probably add a license on this, but its free to use, just put the name of this engine in whatever game you're making. Uh, yeah, see ya.