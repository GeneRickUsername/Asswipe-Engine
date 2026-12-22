---
name: "asswipe-engine-architecture"
description: "Core authoring conventions for Asswipe Engine (C#, Arch ECS, BepuPhysics). Enforces component-first decomposition, small single-purpose systems (no 700+ line files, no partial-class file over 300 lines), targeted EventBus.Raise events, cancellable event structs, and clean animation/physics boundaries."
---

# Asswipe Engine Architecture

Use this skill whenever creating, editing, or reviewing components, systems, events, or animation/physics/combat code in **Asswipe Engine**.

## Core Rules

1. **Component-first decomposition (no mega-components)**
   - Split state into small, cohesive components (e.g., stance/spring state, gait phase, climb state, wall-run state, grip state, pain/nerve state, lock state) instead of cramming everything into one giant component.
   - Keep components pure data structs where possible so ECS queries stay narrow and composable.

2. **Keep systems small and cohesive**
   - Avoid growing any system past ~700 lines or scattering one god-system across multiple `partial` files. If a class is split across `partial` files, keep each of those files to 300 lines or fewer. The `partial` keyword on a single-file class is fine, and the 700-line limit applies to it.
   - Separate distinct domain behaviors (e.g., climb, wall-run, defense, organ circulation, hit reactions, ragdoll motors) into standalone systems or focused helpers.

3. **Default to targeted entity events (`EventBus.Raise`)**
   - When the subject entity is known, always raise on the entity:
     ```csharp
     var ev = new ExampleEvent();
     EventBus.Raise(ent, ref ev);
     ```
     ```csharp
     [Event]
     public void ExampleSub(Entity<ExampleComponent> ent, ref ExampleEvent args)
     {
     }
     ```
   - Use broadcast `EventBus.Send(ref ev)` only when the target entity is genuinely unknown or the event is global:
     ```csharp
     var ev = new ExampleEvent();
     EventBus.Send(ref ev);
     ```
     ```csharp
     [Event]
     public void ExampleSub(ref ExampleEvent args)
     {
     }
     ```

4. **Cancellable events via `Cancelled`**
   - For interruptible/vetoable events, define `bool Cancelled = false`:
     ```csharp
     public record struct ExampleEvent(bool Cancelled = false);
     ```
   - Guard `[Event]` subscribers early:
     ```csharp
     [Event]
     public void ExampleSub(ref ExampleEvent args)
     {
         if (args.Cancelled)
             return;

         // handler logic
     }
     ```

5. **Respect animation & physics stage boundaries**
   - Keep pose evaluation cleanly separated across `PoseEvaluationStage`, which runs in this order: `Locomotion` -> `OverlayPose` -> `OverlayAdditive` -> `Priority` -> commit -> `IkTargets` -> `IkOverrides` -> `IkPriority`.
   - Do not modify `WorkingBones` after the commit (`IkTargets` / `IkOverrides` / `IkPriority`).
   - Drive authored pose transitions via baked poses (`PoseBaking.BlendBaked`) before applying secondary runtime IK (`FABRIKSolverSystem`).
   - Keep BepuPhysics bodies/motors, `BodySystem` organ health, and animation/IK layers decoupled through focused components and events.

6. **No hardcoded tuning, names, or topology in systems**
   - Do not embed magic numbers, tuning constants, pose/bone/socket names, combo edges, or damage/force tables directly in ECS systems.
   - Author pose IDs, bone/effector names, blend curves, spring frequencies/damping, decay rates, combat graph transitions, and organ/limb thresholds in data/prototypes (YAML / `ProtoId<T>` / `PoseCache` / `BakedPoseSet` / component config fields) and read them at runtime.
   - Keep hardcoded values strictly to mathematical identities (`0f`, `1f`, `MathF.PI`, epsilon guards) or genuine fallback defaults when a prototype/config field is unset—and document the fallback.

## Design Docs

The design docs say how the game should behave. They are not in this repository. Read the one for your area before changing gameplay:

- [Combat system workflow](https://claude.ai/artifact/GqhkwrgEvsQZ5gm6wBM3Gt)
- [Parry-based blocking with simulated weapons](https://claude.ai/artifact/Cd6kVXuSxDx92cTessfsGe)
- [Bind lock: walking forward and weapon sweeps](https://claude.ai/artifact/Sq5NAeaaQo12SDit4utSmQ)
- [Hit reactions and stepping design](https://claude.ai/artifact/CUUFDCXhETmoHgVfb8JZeg)
- [Animation system and override order](https://claude.ai/artifact/SfPWFaTky2SdGFvJjVQY1V)
- [Items and inventory design](https://claude.ai/artifact/DxVNvvAdXhPXWTZ5szyjHw)
- [Rolls and skills design](https://claude.ai/artifact/5xEhVf4WG36oYeRwVKc5EZ)

The links are private. If you cannot open one, ask the user for the relevant part instead of guessing. If a doc and the code disagree, say so rather than silently picking one.

## Verifying Changes

- Verify with the integration tests, not by launching the game, taking screenshots, or writing a custom harness:
  `dotnet test Asswipe.IntegrationTests/Asswipe.IntegrationTests.csproj`
- While fixing a failure, re-run only that test with `--filter FullyQualifiedName~<TestClass>`.
- Scenario tests run the real game and need a display and Vulkan (headless setup: `.github/workflows/integration-tests.yml`). If they cannot run where you are, say that the change is untested.

## Before Editing

1. Check existing components, `[Event]` subscribers, and `EventBus.Raise` / `EventBus.Send` call sites.
2. Put new state in a focused component rather than expanding an existing catch-all component.
3. Put new domain logic in a standalone system rather than adding another `partial` file to a large system.
4. Confirm every tunable constant, pose/bone identifier, and transition rule comes from a prototype, config, or component rather than a string/float literal in the system.

## Authoring Checklist

- [ ] State is split into focused components (no monolithic catch-all component).
- [ ] System stays concise and single-purpose (no 700+ line files, no `partial` file over 300 lines, no partial-file sprawl).
- [ ] Entity-known events use `EventBus.Raise(ent, ref ev)` with `(Entity<T> ent, ref TEvent args)`.
- [ ] Global broadcasts (`EventBus.Send(ref ev)`) are used only when the entity is unknown/global.
- [ ] Cancellable events include `bool Cancelled = false` and guard with `if (args.Cancelled) return;`.
- [ ] No hardcoded pose names, bone/socket strings, combat graph edges, or tuning constants inside systems.
- [ ] Design doc checked and integration tests run.