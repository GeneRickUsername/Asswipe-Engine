---
name: "asswipe-concept-slicing"
description: "Refactoring and migration skill for Asswipe Engine (C#, Arch ECS, BepuPhysics) that slices monolithic or partial-heavy systems into small, distinct domain concepts piecemeal while reusing existing helpers and enforcing a ~300-line ceiling."
---

# Asswipe Engine Concept Slicing

Use this skill when breaking existing systems or components into specialized domain concepts **one slice at a time**.

## Size & Structure Rules

1. **~300-line ceiling (including partials):** Treat **300 lines** as the target ceiling for a single system or concept file. If a system is over 300 lines *or* split across `partial` files to hide its size, break it into distinct concepts instead of keeping the partial cluster.
2. **Distinct domain concepts:** Separate responsibilities into clean concepts—such as **hands**, **weapons**, **combat**, **animations**, **locomotion**, **defense/intercept**, or **ragdoll recovery**—each with narrow components and focused systems.
3. **Piecemeal execution:** Never rewrite an entire domain in one sweep. Pick **one concept** per batch, keep existing public contracts or event signatures intact until callers are updated, and leave unrelated concepts untouched.
4. **Reuse before creating:** Search the codebase first for existing helpers, caches, hierarchy lookups, bone resolvers, event buses, and math utilities (`SkeletonHierarchy`, `PoseCache`, `BakedPoseSet`, `PoseBaking`, `SecondOrderDynamics`, `DrawPhysics`, `EventBus`). Extract shared utilities only when two or more concepts genuinely need them.
5. **Data-driven / no hardcoding:** Do not copy inline pose names, bone/hand IDs, combo edges, decay rates, or tuning literals into new concept systems; route them through YAML prototypes or component config fields.
6. **Targeted events & guards:** Prefer `EventBus.Raise(ent, ref ev)` when the entity is known, reserve `EventBus.Send(ref ev)` for global/unknown-entity events, mark systems with `[Event]` handlers as `partial`, and guard cancellable events (`if (args.Cancelled) return;`).

## Piecemeal Slicing Workflow

1. **Pick one concept & measure:** Name the target concept and count lines across the system and all its `partial` files.
2. **Inventory reusable code:** List existing helpers, components, and `[Event]` subscribers to reuse; note any shared state or ordering dependencies.
3. **Carve the narrowest slice:** Move one cohesive behavior into a small new system or helper under 300 lines.
4. **Rewire callers & prune:** Update call sites, remove dead fields/methods from the old file, clean up per-entity caches on `EntityBeforeDeletedEvent`, and verify no duplicate handlers remain.
5. **Verify & stop:** Build in `-c Release`, run fast unit tests, and summarize the concept moved, line counts, reused helpers, and next slice.

## Concept Slice Checklist

- [ ] Target concept is isolated (no multi-concept god-system).
- [ ] Resulting file(s) are **<= 300 lines** and avoid `partial`-file sprawl.
- [ ] Existing engine helpers, caches, and lookups were reused rather than duplicated.
- [ ] No new hardcoded IDs, tuning constants, or combo edges were introduced.
- [ ] Event usage matches `EventBus.Raise` / `EventBus.Send`, `partial` class, and `Cancelled` guard rules.
