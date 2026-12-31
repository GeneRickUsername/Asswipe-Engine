---
name: "asswipe-system-migration"
description: "Safe step-by-step workflow for refactoring and splitting large systems and bloated components in Asswipe Engine into focused components, standalone systems, and targeted EventBus.Raise handlers without breaking runtime behavior."
---

# Asswipe Engine System Migration

Use this skill when decomposing an existing large system, `partial`-file cluster, or mega-component into smaller ECS units.

## Migration Workflow

### 1. Map Everything Before Editing
- List every field on the source component(s) and note which subsystems read/write each field.
- List every method, private dictionary/cache, and `[Event]` handler across all `partial` files of the system.
- Search for all callers referencing the source component(s), event types, and public debug/test properties.
- Flag any duplicated logic, stale/unpopulated caches (e.g., unused per-rig dictionaries), or hardcoded pose IDs, bone/socket names, spring frequencies, and thresholds.

### 2. Slice by Domain
- Group fields into cohesive, single-purpose components.
- Assign each slice a standalone `partial` system (if it has `[Event]` handlers) or focused static helper with explicit `ExecutionPhase` and `Order`.
- Prefer `EventBus.Raise(ent, ref ev)` for entity-scoped communication; reserve `EventBus.Send(ref ev)` for global/unknown-entity events and preserve `bool Cancelled = false` / `bool Handled = false` early-return guards.

### 3. Extract One Slice at a Time
- Create the new component(s) and move one domain slice into its new system.
- Preserve `PoseEvaluationEvent` stage order (`Locomotion` → `OverlayPose` → `OverlayAdditive` → `Priority` → `Commit` → `IkTargets` → `IkOverrides` → `IkPriority`) and physics/update ordering so behavior does not silently shift.
- Update call sites for the migrated slice and verify `-c Release` compilation after each step.

### 4. Remove Dead State & Verify
- Delete fields from the old mega-component once no system reads or writes them.
- Delete emptied `partial` files and ensure every per-entity dictionary cleans up on `EntityBeforeDeletedEvent`.
- Confirm:
  - No duplicate `[Event]` handlers run on the same entity/stage by mistake.
  - No structural `AddComponent`/`RemoveComponent` calls occur inside active `Core.World.Query(...)` loops.
  - No stale `EventBus.Send` broadcasts remain where `EventBus.Raise` fits.
  - No unguarded handlers ignore `args.Cancelled` on cancellable events.

## Migration Checklist

- [ ] Mapped all component fields, partial methods, caches, and callers before moving code.
- [ ] Sliced state into focused domain components rather than keeping one mega-component.
- [ ] Extracted one slice at a time while preserving stage/execution order and compilation.
- [ ] Converted entity-known broadcasts to `EventBus.Raise(ent, ref ev)` where appropriate.
- [ ] Removed dead fields, emptied `partial` files, and leaked per-entity caches.
- [ ] Extracted literals/constants into prototypes, config, or component parameters.
