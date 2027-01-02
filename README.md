# Asswipe Engine

A C# / .NET 10 zero-keyframe procedural-animation and deep-simulation game engine built on **Arch ECS**, **Vulkan** (deferred rendering + inline ray-traced shadows & reflections), and **BepuPhysics v2**, targeting **300 concurrent players** via a thin authoritative/relay server and client-side simulation with shifting space origins.

## Core Design Pillars

- **Zero-Keyframe Procedural Animation & Parkour:** Pure-math parametric biomechanical models driven by center-of-mass dynamics, `SecondOrderDynamics` springs, quintic pose inertialization, and runtime 2-bone/FABRIK IK (`ProceduralAnimationSystem`, `FABRIKSolverSystem`):
  - **MGSV-Style Locomotion & Groundwork:** Standing, walking, jogging, high-knee running, crouch/walk-crouch/jog-crouch, braking & foot-pivoting, head-first steering anticipation, dive-leap rolling, prone/supine crawling, and directional getups.
  - **Dynamic Traversal & Parkour:** Grounded jumps, vaults (speed/kong/lazy/dash/safety), wall-runs/scrambles/tic-tacs, ledge grabs/mantles/clambers, pole swings/climbs, truss scrambling, external-force clinging, and automatic slip-flail catches.
  - **Swimming & Air Moves:** Breaststroke, sidestroke, eggbeater treading, underwater dive, front/back/side air flips, NASA-STD-3001 Zero-G Neutral Body Posture, freefall belly-arch, pre-impact brace, and *ukemi* fall recovery.
- **Unified Procedural Combat & Dynamic Scabbard:** Mix-and-match combat styles derived from universal `"Nameless"` armed/unarmed base stances with organic familiarity costs (`CombatStyle`, `ParametricCombatModel`), covering Western HEMA Longsword (Liechtenauer guards & *Meisterhau*), Eastern Kenjutsu/Iaido (*Chudan/Jodan/Hasso*, *Shomen-Uchi*, *Nukitsuke*, *Noto*), Boxing/Muay Thai striking, and Judo/Ringen clinching & throws — paired with continuous sub-stepped capsule collider sweeps (`MeleeSweepSystem`) and a 2-DOF non-clipping dynamic hip scabbard (`ScabbardPhysicsModel`, `ScabbardPhysicsSystem`).
- **Generic Weapon Handling, Aiming & Dynamic 2-Point Sling:** FM/TC 3-22.9 ADS (shoulder pocket, cheek weld, tucked firing elbow, `HandSocketsComponent` palm grips), Low/High Ready, Hipfire, Relaxed/Patrol/Back/American Shoulder carries, and 5-phase 2-point sling loop-throw / swim-through donning (`ParametricWeaponHandlingModel`) coupled to an 18-node PBD non-clipping dynamic webbing solver (`WeaponSlingModel`, `WeaponSlingSystem`) anchored to generic `SlingFront` / `SlingRear` weapon sockets.
- **Diegetic Physical Interaction:** Alt-click world entities (`AltClickEvent`) and held items (`CloseLookView`), physical 1D firearm mechanism dragging & cycling (`MechanismSimulation`), and multi-axis machine controls (`ControlKind.Joystick`, detented levers, cranks).
- **Deep Simulation (SS13-Inspired):** Layered anatomical damage (`BodyLayerSystem` → `BodySystem` → `WoundSystem` → `CirculationSystem` → `NerveSystem`), fluid/pipe/gas networks (`PipeSystem`, `RoomAirSystem`), PCB/power/data/mechanical machines, and throughput-based factory logistics.
- **HackMaster-Inspired Skills & Rolls:** Penetrating dice (`d20p`, `d100p`, `d1000p`), opposed contests, skill mastery (`0..100`) & improvement checks (`SkillSystem`, `SkillWorkSystem`), and combat fumble tables (`FumbleTables.yml`).
- **300-Player Scale:** Thin server authentication/relay + PVS, client-side simulation, hybrid Bepu/Verlet ragdoll LOD, per-box greedy block meshing, and 300-player Acoustic LOD (`SoundSystem`).

## Repository Layout

| Directory | Purpose |
|---|---|
| `Asswipe.Engine` | Low-level ECS runtime, `EntitySystem`, `EventBus`, math/extension utilities |
| `Asswipe.Shared` | Shared components, prototypes, parametric animation/combat/handling models, 1D firearm mechanisms, skills/rolls, body/fluids/pipes/machines/vehicles |
| `Asswipe.Client` | Vulkan renderer, procedural audio synthesizer & acoustics, animation/IK/ragdoll, dynamic scabbard & 2-point sling systems, diegetic UI & in-engine studio editors |
| `Asswipe.Server` | Thin authoritative/relay server, PVS replication, auth, item/ship/car authority |
| `Asswipe.ServerTests` | Fast xUnit unit test suite (parametric locomotion, combat, scabbard, weapon handling, 2-point slings, skills, mechanisms, fluids) |
| `Asswipe.IntegrationTests` | End-to-end integration test suites |
| `Assets/Prototypes` | YAML data definitions for entities, weapons, armor, skills, audio, UI, blocks, and maps |
| `Assets/Shaders` | Runtime-compiled GLSL 450 shaders (G-buffer, deferred lighting, RT shadows, ocean FFT/shoaling, blood, wormholes) |
| `docs/` | Engine architecture and subsystem documentation ([docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)) |

## Building & Testing (Windows PowerShell)

Build client and server in `Release`:

```powershell
dotnet build "Asswipe.Client\Asswipe.Client.csproj" -c Release -v minimal
dotnet build "Asswipe.Server\Asswipe.Server.csproj" -c Release -v minimal
```

Run the unit test suite (`Asswipe.ServerTests`):

```powershell
dotnet test "Asswipe.ServerTests\Asswipe.ServerTests.csproj" -c Release --verbosity minimal
```

Run integration tests (`Asswipe.IntegrationTests`):

```powershell
dotnet test "Asswipe.IntegrationTests\Asswipe.IntegrationTests.csproj" -c Release --verbosity minimal
```

## In-Engine Studio Editors

Accessible from the main menu / editor selector (`Assets/Prototypes/UI/`):
- **Procedural Motion Editor (`ProceduralEditor`)** — real-time parameter tuning & playback for locomotion, parkour, swimming, air moves, combat styles, dynamic scabbard, and weapon handling/slinging.
- **Weapon Editor (`WeaponEditor`) & Workbench (`Workbench`)** — modular firearm sockets (`Grip`, `SupportHand`, `SlingFront`, `SlingRear`, `Sight`, `Muzzle`), 1D mechanical linkages, and procedural springs.
- **Armor Editor / Workshop (`ArmorEditor`, `ArmorWorkshop`)**, **Map Editor (`MapEditor`)**, **Plant Editor (`PlantEditor`)**, **Hull Editor (`HullEditor`)** (hatches, viewing ports, doors and deckhouses stamped into tank and ship hulls), **Creature Editor (`CreatureEditor`)**, **Collider & Constraints Editors (`ColliderEditor`, `ConstraintsEditor`)**, **Inventory Editor (`InventoryEditor`)**, **Hand Pose & Animation Editors (`HandPoseEditor`, `AnimationEditor`)**, and **Factory Floor (`FactoryFloor`)**.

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
- [docs/DYNAMIC_TRAVERSAL.md](docs/DYNAMIC_TRAVERSAL.md) — Parkour, vaulting, wall-running, ledge/truss climbing, and traversal mechanics.
- [docs/MODULAR_FIREARMS.md](docs/MODULAR_FIREARMS.md) — Modular firearm assembly, sockets, and 1D mechanical linkage authoring.

## License

Licensed under the **MIT License** — see [LICENSE](LICENSE) for full terms.

### Owner Remark
Hey, this is an engine I made. It's free to use under the MIT License — if you build a game with it, putting the name of this engine in your credits is appreciated. Uh, yeah, see ya.
