---
name: "asswipe-concept-slicing"
description: "Refactoring and migration skill for Asswipe Engine (C#, Arch ECS, BepuPhysics) that slices monolithic or partial-heavy systems into small, distinct domain concepts (hands, weapons, combat, animations, locomotion, ragdolls) piecemeal while reusing existing helpers and keeping each file under about 700 lines, or 300 lines for each file of a partial class."
---

# Asswipe Engine Concept Slicing

Use this skill when breaking existing systems or components into specialized domain concepts **one slice at a time**.

## Non-Negotiable Size & Structure Rules

1. **Size limits:** Treat **about 700 lines** as the limit for a single-file system or concept, and **300 lines** as the limit for each file of a class split across `partial` files. If a single file is over about 700 lines, any partial file is over 300, *or* `partial` files are hiding a system's size, break it into distinct concepts instead of keeping the partial cluster.
2. **Distinct domain concepts:** Separate responsibilities into clean concepts—such as **hands**, **weapons**, **combat**, **animations**, **locomotion**, **defense/intercept**, or **ragdoll recovery**—each with narrow components and focused systems.
3. **Piecemeal execution:** Never rewrite an entire domain in one sweep. Pick **one concept** per turn/batch, keep existing public contracts or event signatures intact until callers are updated, and leave unrelated concepts untouched.
4. **Reuse before creating:** Search the codebase first for existing helpers, caches, hierarchy lookups, bone resolvers, event buses, and math utilities (`SkeletonHierarchy`, `PoseCache`, `BakedPoseSet`, `PoseBaking`, `EventBus`). Extract shared utilities only when two or more concepts genuinely need them—do not duplicate logic.
5. **Data-driven / no hardcoding:** Do not copy inline pose names, bone/hand IDs, combo edges, decay rates, or tuning literals into the new concept systems; route them through prototypes, config, or existing component fields.
6. **Targeted events & guards:** Prefer `EventBus.Raise(ent, ref ev)` when the entity is known, reserve `EventBus.Send(ref ev)` for global/unknown-entity events, and guard cancellable events (`bool Cancelled = false`) with `if (args.Cancelled) return;`.

## Piecemeal Slicing Workflow

1. **Pick one concept & measure:** Name the target concept (e.g., *hands* or *defense*) and count lines across the system and all its `partial` files.
2. **Inventory reusable code:** List existing helpers, components, and `[Event]` subscribers to reuse; check who else reads or writes each component before changing its shape.
3. **Carve the narrowest slice:** Move one cohesive behavior (e.g., child-based hand item queries, hand cycling, or the handler for one `PoseEvaluationStage`) into a small new system or helper.
4. **Rewire callers & prune:** Update call sites, remove dead fields/methods from the old partial, and verify no duplicate handlers or stale broadcasts remain.
5. **Stop after the slice:** Summarize the concept moved, line counts, reused helpers, and the next single concept to slice. Verify the slice first (see below).

## Design Docs & Verification

- Before slicing a gameplay concept, check its design doc (listed in `asswipe-engine-architecture`). A slice is a refactor: do not change behavior in it, and report any gap between the doc and the code.
- Verify with the integration tests (`dotnet test Asswipe.IntegrationTests/Asswipe.IntegrationTests.csproj`), not by launching the game, taking screenshots, or writing a custom harness.

## Concept Slice Checklist

- [ ] Target concept is isolated (no multi-concept god-system).
- [ ] Resulting file(s) are **no more than about 700 lines** (**300** for each `partial` file) and avoid `partial`-file sprawl.
- [ ] Existing engine helpers, caches, and lookups were reused rather than duplicated.
- [ ] No new hardcoded IDs, tuning constants, or combo edges were introduced.
- [ ] Event usage matches `EventBus.Raise` / `EventBus.Send` and `Cancelled` guard rules.
- [ ] Design docs checked and integration tests run.
