# Asswipe Engine Architecture

## 1. ECS Execution Phases

Systems inherit from `EntitySystem` and declare an `ExecutionPhase` and integer `Order` (lower runs first):

1. **`PrePhysics`** — Input gathering, ship/car driving (`CarDriveSystem`), power/data/pipe simulation, UI layout & interaction.
2. **`Physics`** — `BepuPhysicsSystem`, `RagdollSystem` (hybrid Bepu/Verlet LOD).
3. **`Main`** — Character movement (`CombatMovementSystem` @ `-70`), falls (`FallSystem` @ `-51`), `AnimationEvaluationSystem` (`-50`), combat actions, damage (`DamageSystem` @ `-56`), firearms (`FirearmSystem`), body/circulation/nerve/wound updates.
4. **`PostPhysics`** — `FABRIKSolverSystem`, `WeaponPlacementSystem`, `InventorySystem`, `SkinningPaletteSystem`, `BodyDamageSystem`, `SoundSystem` & `SurfSoundSystem`.
5. **`Render`** — `CameraFocusSystem`, `SceneGeometrySystem`, `VulkanRenderSystem`.
6. **`Overlay`** — `WidgetRenderSystem`, `DebugOverlaySystem`.

## 2. Pose Evaluation Pipeline (`AnimationEvaluationSystem`)

Every evaluated rig runs through `PoseEvaluationEvent` in strict stage order:

1. `Locomotion` — Base gait cycles (`ProceduralLocomotionSystem`).
2. `OverlayPose` — Full/masked authored keyframe blends (`ManeuverAnimationSystem`, `FallSystem`, `LedgeAnimationSystem`, `ClimbAnimationSystem`, `SwimAnimationSystem`).
3. `OverlayAdditive` — Additive lean, hit reactions, stumble/catch (`FallPoseSystem`), secondary motion.
4. `Priority` — High-priority pose overrides.
5. **`Commit()`** — Writes `WorkingBones` to bone entity transforms. **Never mutate `WorkingBones` after this point.**
6. `IkTargets` — Base IK effector placement (feet, locomotion).
7. `IkOverrides` — Maneuver & combat IK overrides.
8. `IkPriority` — Final hand/foot ownership in fixed order: `FirearmViewSystem` → `BowViewSystem` → `HolsterSystem` (swaps/guards) → `AnimationHandsSystem` (Alt-click reach & `DrawPhysics` spring whip) → `MachineHandSystem` → `PedalFootSystem` → `NerveSystem` (wound clutch).

## 3. EventBus Conventions

- **Targeted entity events (preferred):** When the subject entity is known, use `EventBus.Raise(entity, ref ev)` with a handler signature `public void OnFoo(Entity<SomeComponent> ent, ref FooEvent ev)`.
- **Global broadcasts:** Use `EventBus.Send(ref ev)` only for global or multi-entity events.
- **`partial` requirement:** Any `EntitySystem` declaring `[Event]` methods **must** be marked `partial` so the source generator wires subscriptions.
- **Cancellable events:** Include `bool Cancelled = false` (or `bool Handled = false` for `AltClickEvent`) and guard subscribers with `if (ev.Cancelled) return;`.
- **Diegetic Alt-Click:** World interactions dispatch `AltClickEvent` via `EventBus.Raise(target, ref ev)` rather than hardcoding entity-type branches in `AltClickSystem`.

## 4. 1D Firearm Mechanisms (`MechanismSimulation`)

Firearms are modeled as deterministic 1D constrained linkages (`WeaponMechanism`, `MechanismPart`, `MechanismLink`) stepped at `0.00025 s`:
- **Parts:** 1D `Slide` or `Turn` along `axis` between `0` and `travel`, with mass, spring rate, preload, damping, bounce, and `SafetyLocks`.
- **Links:** `Catch` (sear/disconnector/auto-sear), `HoldOpen` (empty-mag bolt catch), `Push` (mass-weighted unilateral contact), `Strike`, `Drive` (gas impulse), `Eject`, `Feed`, and `Index`.
- **Events:** Emits `MechanismEvent` (`Fired`, `Click`, `CaseOut`, `RoundOut`, `Fed`, `BoltBack`, `BoltClosed`, `BoltLocked`, `HammerCocked`), which drive both ballistic spawning and close-range (`<= 22 m`) procedural mechanical audio.

## 5. Audio & 300-Player Scalability Rules

- **Audio Buses:** `Sfx`, `Voice`, `Ambience`, `Ui` (`SoundSystem.PlayUiSound` bypasses all acoustic raycasts).
- **Acoustic LOD:** Top 12 nearest/highest-priority voices within `35 m` get full multi-bounce acoustic solving; distant voices use 1-ray occlusion + shared room reverb.
- **Non-looping vs. Looping:** Never call `SoundSystem.PlayOn` with a `loop: true` prototype (`ScrapeMetal`, etc.) unless the caller owns the returned `ActiveSound` handle and guarantees `SoundSystem.Stop` on release/despawn.
- **300-Player Hot-Path Rules:**
  - Avoid per-frame LINQ, closures, `ToList()`, or `new Dictionary` inside `Update()`.
  - Always clean up per-entity dictionaries on `EntityBeforeDeletedEvent` (note: `DespawnEntity` fires `EntityBeforeDeletedEvent`, not `ComponentRemovedEvent`).
  - Never call `AddComponent` / `RemoveComponent` directly inside an active `Core.World.Query(...)` callback—collect entities into a reusable scratch list first.
  - Guard all `Vector3.Normalize` calls with `LengthSquared() > 1e-6f` and clamp `deltaTime` on fixed-step accumulators.

## 6. Procedural Geometry & GPU Shaders (Cartridges & Helical Springs)

High-triangle, parametrically repeating mechanical parts are generated procedurally rather than baked into static meshes:

- **Cartridges & Bullets (Parametric Revolve):** Every cartridge/case/projectile caliber is generated in-engine by revolving its 2D profile (head, extractor groove, neck, ogive, hollow-point/FMJ nose) rather than authoring separate static meshes per caliber.
- **Helical Springs (GPU Vertex Shader — `SpringRenderPass`):**
  - **Shader:** `Assets/Shaders/spring.vert` paired with `Assets/Shaders/gbuffer.frag` (`Assets/Prototypes/Shaders/Spring.yml`, `vertexLayout: None`, zero vertex buffer). Each instance is a 64-byte `GpuSpring` (`startPos`, `endPos`, `coilRadius`, `wireRadius`, `turns`, `ovalAspect`, `glow`, `color`) extruded along an analytic Frenet frame so compression/extension never squashes wire thickness.
  - **Shared Multi-System Pass:** Any system can submit live springs into the same single instanced G-buffer draw call via `SpringRenderPass.Submit(in GpuSpring)` (or `Stage`):
    - **Firearm Internals (`FirearmXraySystem`):** Recoil, firing-pin, mainspring, magazine-catch, plunger, and oval magazine springs loaded from per-weapon `springs.json` specs, culled completely (`0` draw calls) when X-ray cutaway (`H`) is off or beyond inspect range.
    - **Vehicle & Tank Suspension:** Car coilovers, buggy shocks, tank road-wheel/bogie suspension springs, and mechanical actuators can submit world/eye-relative endpoints directly to `SpringRenderPass` each frame.
  - **CAD Workflow Rule:** When authoring weapons or vehicles in FreeCAD (`Assets/Models/<Category>/<Asset>/`), skip helical springs from static `.obj`/`.glb` tessellation and export their endpoint/coil specs to `springs.json` for `SpringRenderPass`.
