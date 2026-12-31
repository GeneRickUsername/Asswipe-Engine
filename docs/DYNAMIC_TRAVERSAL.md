# Dynamic Posture & 4-Point Traversal Design

> Unified design for **Dynamic Clearance (Rolls & Ducking)**, **Crawling (Prone)**, **Automatic 4-Point Scramble/Bracing** (buggies, trusses, chimneying between walls), and **Ladders**.

---

## 1. Core Problem
Currently, `CombatMovementSystem` probes walls at fixed standing heights (`WallProbeHeights = { 0.4f, 1.0f, 1.45f }`, `DepenetrateHeights = { 0.45f, 1.25f }`), `ClimbMovementSystem` requires a single continuous vertical wall plane at chest + head height, and `LedgeMovementSystem` requires full standing headroom on top of any lip.

As a result:
- **Rolls** cannot pass through ~0.8–1.0 m holes (such as the parkour ship openings) because shoulder probes still fire at `1.45 m`.
- **Vehicles & open structures** (buggy roll-cages, trusses, scaffolding) fail the flat-wall check.
- **Tight gaps** (between two walls, under vehicles, inside ducts) stall out the upright walking capsule.
- **Ladders** have no dedicated traversal path.

---

## 2. Dynamic Posture Envelope (Rolls, Ducking, & Crawling)

Replace fixed wall/depenetration probe heights with a posture-driven **clearance envelope** (`CurrentHeight`, `CurrentRadius`):

| Posture / Mode | Clearance Height | Body Radius | Wall Probe Heights (m) | Depenetrate Heights (m) |
| :--- | :---: | :---: | :---: | :---: |
| **Standing** | `1.65 m` | `0.30 m` | `0.35, 0.95, 1.50` | `0.45, 1.25` |
| **Crouch / Duck** | `1.10 m` | `0.30 m` | `0.30, 0.70, 1.02` | `0.35, 0.95` |
| **Roll / Dive** | `0.68 m` | `0.28 m` | `0.22, 0.58` | `0.25, 0.55` |
| **Crawl / Prone** | `0.45 m` | `0.26 m` | `0.18, 0.38` | `0.20, 0.38` |
| **Scramble / Brace** | `0.75 m` | `0.32 m` | Tucked torso sphere (`±0.32 m`) | Torso sphere |

### Automatic Headroom Hold
- **Roll → Crawl/Crouch:** When a roll finishes under a low ceiling (e.g., inside a parkour ship hole or under a buggy), the character checks upward clearance (`HeadroomCheck`). If headroom `< 1.65 m`, the character seamlessly exits the roll into **Crawl** (`< 1.10 m`) or **Crouch** (`< 1.65 m`) rather than clipping into the roof or getting pushed back out.
- **Auto-Stand Guard:** Attempting to stand from Prone/Crouch checks upward headroom first; if blocked, the character stays low until clear.

---

## 3. Crawling (Prone Traversal)
- Uses the existing `idle -> crouch -> duck -> prone` stance chain in `PoseBaking.cs`.
- **Entry:** Dedicated Prone toggle (or hold Crouch), or automatic exit from a Roll/Dive into a low aperture.
- **Surface Conformance:** Torso pitch/roll aligns smoothly to the local floor normal (including sloped ramps, ship decks, and curved planetary terrain).
- **Transitions:**
  - **Crawl → Scramble:** If the floor drops out beneath the character (e.g., crawling onto open trusses or through a buggy roll-cage) and limb probes find holds, the character automatically shifts into 4-Point Scramble.
  - **Crawl → Roll:** Quick lateral evasive roll while staying at `0.45–0.68 m` clearance.

---

## 4. Automatic 4-Point Scramble & Bracing

Instead of sticking to a single flat wall plane, climbing uses **4 independent limb holds (2 hands + 2 feet)** driving a **tucked torso collider** (`0.32–0.38 m` radius) + existing `FabrikChainSourceComponent` IK.

### Automatic Engagement
Scrambling/bracing engages **automatically** when the player pushes toward non-walkable or tight geometry where normal walking cannot progress:
- **No walkable floor ahead** (open trusses, rafters, scaffolding, narrow beams).
- **Vehicle / cluttered geometry** (buggy roll-cages, tank hulls, fenders) that blocks the standing capsule.
- **Narrow gaps between two walls** (chimneying / opposing-wall bracing).
- **Ladders** (see §7).

When solid walkable ground is beneath the character and headroom opens up, the character smoothly transitions back to Walking (or Crouch/Crawl if headroom is low).

### How Each Scenario Works with One Solver
1. **Buggy / Roll-Cage Entry:** Hands grab the roll-cage bars or seat frame, feet brace on the wheel well/chassis, and the tucked torso sphere slips cleanly through the frame toward the seat.
2. **Trusses & Scaffolding:** Each limb fires a small sphere-sweep / ray fan in the wish direction to catch thin struts, pipes, or edges. As `WASD` + `Space`/`Ctrl` moves the torso in 3D, whichever limb is stretched furthest re-steps to the next hold in the movement direction.
3. **Chimneying Between Two Walls:** Because each limb probes independently (no shared wall normal), left hand + left foot brace against Wall A while right hand + right foot brace against Wall B. Opposing contact normals provide a stable friction wedge, allowing vertical climbing or sideways shimmying through tight alleys.
4. **Moving Vehicles & Ships:** Every active limb hold stores its anchor in the **hit entity/grid's local space** (`CarSpaceSystem` / `ShipSystem`), so scrambling onto a moving buggy or ship truss moves cleanly with the vehicle.

---

## 5. Weapon Tucking (Hands Busy)
- When the player is holding a firearm or melee weapon and enters **Scramble**, **Crawl**, or a **tight space**:
  - The weapon automatically **tucks close to the chest/torso** (collapsing `WeaponBumperReach` so the barrel/blade does not snag on trusses, roll-cages, or narrow walls).
  - Because one or both hands are occupied (`FreeHands < 2`), grip stability and climb speed take the existing free-hand penalty — enough to clamber over a buggy frame or step across wide trusses, while holstering/slinging for 2 free hands unlocks full-speed chimneying, overhangs, and tricky truss traversal.

---

## 6. Blood-Flow Exertion & Slip Risk (`Circulation` + `Climbing` Skill)
- **Blood-Flow Exertion (`CirculationComponent.LimbDraw` & `Oxygen`):**
  - Holding or moving in Scramble/Brace adds oxygen demand directly to `CirculationComponent.LimbDraw` (which drives `BreathingComponent.Effort` and drains blood oxygen), scaled by:
    - **Support geometry:** Ladder rungs = minimal draw; trusses/buggies = moderate draw; vertical chimneying / one-handed holds = high draw.
    - **Occupied hands** (`FreeHands`) and active climbing vs. resting in place.
- **Slip Risk & `Climbing` Skill:**
  - Ties directly into `ClimbMovementSystem.CheckClimbSkill` (`Climbing` skill mastery), `ClimbSurfaceComponent` difficulty, and current blood `Oxygen` (low oxygen from heavy exertion, blood loss, or thin atmosphere increases slip penalties).
  - **Telegraphed Slips:** Before losing grip completely, a failed skill check triggers a **micro-slip** (brief downward lurch) giving the player time to stabilize, find a better foothold, or drop cleanly.
  - Severe oxygen starvation (`Oxygen <= 0.22`) forces a controlled release into free-fall.

---

## 7. Ladders (First-Class 4-Point Holds)
- Ladders do **not** require a rigid magnet-rail state machine.
- A ladder (either via physical rung colliders or a lightweight `LadderComponent` defining start/end/facing/rung spacing) feeds guaranteed, high-friction holds directly into the 4-point solver:
  - **Zero slip risk** under normal stamina and minimal stamina drain.
  - **Fast vertical cadence** (`W`/`S` climbs up/down, `Space` kicks off backward/sideways, reaching the top smoothly vaults/steps onto the deck).
  - Works identically on stationary buildings, moving ships (`ShipSystem`), and vehicles.

---

## 8. Implementation Roadmap (When Ready)
1. **Dynamic Posture Envelope & Headroom Hold** in `CombatMovementSystem.cs` (immediately fixes rolling through parkour-ship holes).
2. **Crawl / Prone Mode** (`MovementMode.Crawl`, `0.45 m` clearance, floor-normal conformance, Roll → Crawl exit).
3. **Weapon Tucking** in tight spaces / Scramble / Crawl (`WeaponBumperReach` collapse + close-chest IK pose).
4. **4-Point Scramble, Trusses, Chimneying & Ladders** (`ScrambleMovementSystem` + `LadderComponent` + stamina drain + telegraphed `Climbing` skill slip checks + local-space vehicle anchoring).
