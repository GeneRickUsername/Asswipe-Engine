---
name: "asswipe-system-migration"
description: "Safe step-by-step workflow for refactoring and splitting large (700+ line or multi-partial) systems and bloated components in Asswipe Engine into focused components, standalone systems, and targeted EventBus.Raise handlers without breaking runtime behavior."
---

# Asswipe Engine System Migration

Use this skill only when decomposing an existing large system, `partial`-file cluster (e.g., `ManeuverAnimationSystem` + `Climb`/`Defense`/`Wall` partials), or mega-component into smaller ECS units.

## Migration Workflow

### 1. Map Everything Before Editing
- List every field on the source component(s) and note which subsystems actually read/write each field.
- List every method, private dictionary/cache, and `[Event]` handler across all `partial` files of the system.
- Search for all callers referencing the source component(s), event types, and public debug/test properties.
- Flag any duplicated logic (e.g., two handlers blending the same recovery pose or fighting over the same `PoseLock` / `WorkingBones`).
- Flag any hardcoded pose IDs, bone/socket names, spring frequencies, thresholds, or combo transitions inside the old `partial` files so they can be moved to prototypes/config instead of copied verbatim.

### 2. Slice by Domain
- Group fields into cohesive, single-purpose new components (e.g., `ClimbStateComponent`, `LedgeHangComponent`, `WallRunComponent`, `DefensePoseComponent`).
- Assign each slice a standalone system or small helper class with a clear responsibility and execution order.
- Prefer `EventBus.Raise(ent, ev)` for entity-scoped communication between slices; keep `EventBus.Send(ev)` only for global/unknown-entity events and preserve `bool Cancelled = false` early-return guards where logic can be vetoed.

### 3. Extract One Slice at a Time
- Create the new component(s) and move one domain slice out of the `partial` file into its new system.
- Keep `PoseEvaluationEvent` stage order (`Locomotion` -> `Overlay` -> `Commit` -> `IkTargets` -> `IkOverrides`) and physics/update ordering identical during extraction so behavior does not silently shift.
- Update only the call sites for the migrated slice, keeping the project compiling after each step.

### 4. Remove Dead State & Verify
- Delete fields from the old mega-component once no system reads or writes them.
- Delete emptied `partial` files and consolidate any leftover per-rig caches with proper entity-lifetime cleanup.
- Confirm:
  - No duplicate `[Event]` handlers run on the same entity/stage by mistake.
  - No stale `EventBus.Send` broadcasts remain where an entity is known and `EventBus.Raise` fits.
  - No unguarded handlers ignore `args.Cancelled` on cancellable events.
  - All modified files and extracted components/systems are summarized clearly.

## Migration Checklist

- [ ] Mapped all component fields, partial methods, caches, and callers before moving code.
- [ ] Sliced state into focused domain components rather than keeping one mega-component.
- [ ] Extracted one slice at a time while preserving stage/execution order and compilation.
- [ ] Converted entity-known broadcasts to `EventBus.Raise(ent, ev)` where appropriate.
- [ ] Removed dead fields, emptied `partial` files, and duplicate handlers.
- [ ] Extracted literals/constants from old partials into prototypes, config, or component parameters.