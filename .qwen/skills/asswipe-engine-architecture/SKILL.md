---
name: "asswipe-engine-architecture"
description: "Core authoring conventions for Asswipe Engine (C#, .NET 10, Arch ECS, Vulkan, BepuPhysics). Enforces component-first decomposition, small single-purpose systems, targeted EventBus.Raise events, 300-player hot-path safety, and clean animation/physics stage boundaries."
---

# Asswipe Engine Architecture

Use this skill whenever creating, editing, or reviewing components, systems, events, or animation/physics/combat code in **Asswipe Engine**.

## Core Rules

1. **Component-first decomposition (no mega-components)**
   - Split state into small, cohesive components instead of cramming unrelated fields into one giant component.
   - Keep components pure data structs where possible so ECS queries stay narrow and composable.

2. **Keep systems small and cohesive**
   - Avoid growing any system past ~300–500 lines or scattering one god-system across multiple `partial` files.
   - Separate distinct domain behaviors into standalone systems or focused helpers (e.g., `DrawPhysics`, `MovementManeuvers`).

3. **Targeted entity events (`EventBus.Raise`) & `partial` classes**
   - Any `EntitySystem` declaring `[Event]` methods **must** be `partial` (`public sealed partial class ...`) for the source generator.
   - When the subject entity is known, raise on the entity:
     ```csharp
     var ev = new ExampleEvent();
     EventBus.Raise(ent, ref ev);
     ```
   - Reserve `EventBus.Send(ref ev)` for global or unknown-entity events.
   - Guard cancellable/handled events early (`if (args.Cancelled) return;` / `if (args.Handled) return;`).

4. **Respect animation & physics stage boundaries**
   - `PoseEvaluationStage` order: `Locomotion` → `OverlayPose` → `OverlayAdditive` → `Priority` → **`Commit()`** → `IkTargets` → `IkOverrides` → `IkPriority`.
   - Never modify `WorkingBones` after `Commit()` (`IkTargets`, `IkOverrides`, `IkPriority`).
   - Drive authored pose transitions via baked poses (`PoseBaking.BlendBaked`) before applying runtime IK (`FABRIKSolverSystem`).
   - Keep BepuPhysics bodies/motors, `BodySystem` organ health, and animation/IK layers decoupled through focused components and events.

5. **300-Player & ECS Lifetime Safety**
   - Never call `AddComponent` / `RemoveComponent` inside an active `Core.World.Query(...)` lambda—buffer into a reusable scratch `List<Entity>` first.
   - Clean up per-entity caches and native/physics/audio handles on `EntityBeforeDeletedEvent` (`DespawnEntity` fires `EntityBeforeDeletedEvent`, not `ComponentRemovedEvent`).
   - Avoid per-frame LINQ, closures, `ToList()`, and reflection in hot loops.
   - Never fire `loop: true` sound prototypes via `PlayOn`/`PlayAt` without storing and stopping the `ActiveSound` handle.
   - Guard `Vector3.Normalize(...)` with `LengthSquared() > 1e-6f` and clamp `deltaTime` in fixed-step accumulators.

6. **Data-driven authoring (no hardcoded tuning or topology)**
   - Author pose IDs, bone/socket names, spring frequencies/damping, combat graph transitions, skills, and audio prototypes in YAML (`Assets/Prototypes/**/*.yml`).
   - Keep hardcoded values strictly to mathematical identities (`0f`, `1f`, `MathF.PI`, epsilon guards) or documented fallbacks when a prototype field is unset.

## Authoring Checklist

- [ ] State is split into focused components (no monolithic catch-all component).
- [ ] System is concise, single-purpose, and marked `partial` if it declares `[Event]` handlers.
- [ ] Entity-known events use `EventBus.Raise(ent, ref ev)`; cancellable events guard `if (args.Cancelled) return;`.
- [ ] No structural ECS mutations inside active queries; per-entity caches cleaned on `EntityBeforeDeletedEvent`.
- [ ] No hardcoded pose names, bone/socket strings, combat graph edges, or tuning constants inside systems.
- [ ] Built cleanly in `-c Release` and fast unit tests pass before committing.
