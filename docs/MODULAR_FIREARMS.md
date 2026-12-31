# Modular & Parametric Firearms Design Doc

## 1. Goal

Support dozens of distinct faction weapons (**Freedom Rangers**, **Terran Empire**, **Ruin Splicers**), field-stripped Receiver-2-style internals, and **cross-faction reverse engineering / kitbashing** without hand-modeling every variant from scratch.

Instead of pure-math procedural gun meshes (which look generic), firearms are **modular CAD assemblies** where:
- **Hard mechanical modules** (receivers, handguards, stocks, grips, magazines, optics, triggers) snap together via typed sockets.
- **Parametric geometry** handles everything defined by simple math (revolved barrels/chambers, revolved cartridges/bullets, GPU helical springs, and procedural scope reticles).
- **1D `WeaponMechanism` linkages** compose dynamically from the installed modules so swapping a barrel, bolt, or gas system physically changes cycle rate, recoil, reliability, and ballistics.

---

## 2. Module Slot Hierarchy & Shell-Glue Spine

Functional parts snap directly to **each other** via typed sockets (optics to rails, suppressors to barrels, mags to magwells, grips/stocks to receivers). Separately, an optional **Shell-Glue Spine** acts as the lightweight internal guide that wraps a cohesive outer body/shroud around complex assemblies (such as multi-barrel clusters, kitbashed receivers, or energy cores) without forcing parts to mount to the spine itself:

- **Faction Shroud Profiles:** The spine-guided shell wraps the enclosed parts and subtracts functional cutouts (ejection port, magwell, trigger, muzzle) using the faction's manufacturing style:
  - `Grown` (**Ruin Splicers**): Smooth-union SDF / metaball wrap (`k > 0`) flowing organically around multiple barrels and cores.
  - `Machined` (**Terran Empire**): Crisp beveled/chamfered shroud with flat facets and cooling vents (`k ≈ 0`).
  - `Stamped` (**Freedom Rangers**): Folded sheet-metal box wrap with welded/riveted seams.

Every firearm is rooted at a **Receiver** (or **Core** for Ruin Splicers) and exposes typed attachment sockets:

| Slot | Role | Drives |
| :--- | :--- | :--- |
| `Receiver` (Root) | Frame, magwell, fire-control pocket, sights/rail | Base mass, selector modes (`Safe`/`Semi`/`Burst`/`Auto`), grip/trigger sockets |
| `Action` / `BCG` | Bolt carrier, slide, rotating breech, or energy emitter | Reciprocating mass, travel, lockup strength, ejection/feed timing |
| `Barrel` | Parametric revolved tube + chamber + gas port | Caliber, muzzle velocity, heat capacity, length, muzzle socket position |
| `GasSystem` / `Drive` | Direct impingement, short-stroke piston, blowback, rotary motor, or bio-capacitor | `Drive` impulse, delay, dwell time, ROF |
| `Handguard` | Support-hand ergonomics, cooling vents, accessory rails | `SupportHand` socket, heat dissipation, rail/sling sockets |
| `Stock` | Fixed, folding, buffer tube, or brace | `hold` stiffness/inertia, recoil pitch/rise damping, action spring housing |
| `Magazine` / `Feed` | Box mag, drum, belt chute, or bio-cell | Capacity, feed angle, reload duration, `MagazineGrip` socket |
| `Muzzle` | Flash hider, compensator, brake, suppressor | Acoustic `noiseMultiplier`, muzzle flash, recoil kick/rise |
| `Optic` | Iron sights, flat-lens raytraced magnifying scopes (`IOR = M`), reflex | `Sight` centerline, magnification, procedural reticle ticks |

---

## 3. Parametric & GPU-Generated Subsystems

1. **Barrels & Chambers (Parametric Revolve):**
   - Generated from `(caliberMm, chamberLengthMm, barrelLengthMm, contourProfile, twistRate, fluting)` by revolving a 2D inner/outer profile.
   - Automatically computes muzzle socket Z, gas-port distance, and barrel mass/inertia.
2. **Cartridges & Projectiles (Parametric Revolve):**
   - Generated from caliber data `(rimDia, caseDia, neckDia, caseLen, bulletDia, ogiveLen, tipType)` — zero per-caliber static meshes.
3. **Helical Springs (GPU Vertex Shader — `SpringRenderPass`):**
   - Already implemented in `Assets/Shaders/spring.vert` + `SpringRenderPass.cs`.
   - Each module contributes spring entries (`bone_start`, `bone_end`, `start_m`, `end_m`, `coil_radius_m`, `wire_radius_m`, `turns`, `oval_aspect`).
   - Automatically compresses/expands with live bone poses and culls to **0 draw calls** when X-ray (`H`) is off or beyond inspect range.
4. **Scope Optics & Reticles:**
   - Single flat glass disk at the rear eyepiece (`IOR = magnification`, split/flat rim normals `(0, ±1, 0)`) using `glass.glsl` for edge-to-edge upright ray-traced magnification, paired with procedural ballistic/mil-dot reticle ticks scaled to magnification.

---

## 4. Composable 1D Mechanism (`MechanismSimulation`)

Rather than copying full YAML `mechanism:` blocks per gun, a `ModularFirearmComponent` compiles its `WeaponMechanism` at assembly/spawn time from its installed modules:

- **Mass & Inertia:** Sum of all installed module masses and moment-of-inertia offsets → feeds `hold` stiffness and recoil impulse.
- **Bolt / Slide Dynamics:** `Action.mass`, `Stock.bufferSpringRate` + `preload`, and `GasSystem.driveImpulse` determine exact cyclic ROF and whether weak/under-gassed loads short-stroke or over-gassed loads bolt-bounce.
- **Caliber & Chamber Check:** `Barrel.caliber` must match `Magazine.caliber` and `Action.boltFace`; mismatched kitbashes either refuse to chamber or jam on feed.
- **Coupled Cam Keyframes (`Move` + `Tilt` + `Twist`):** Each 1D `MechanismPart` keeps a single travel parameter `x ∈ [0 .. travel]` with optional cam keyframes so one slider drives simultaneous drop, muzzle raise, and twist (M1911 short-recoil barrel, M16 rotating bolt head, rotating-barrel pistols) without link-on-link cycles.
- **Multi-Barrel `IndexSplitter` (Zero Spaghetti):** Rather than duplicating bolts/links per barrel, a single shared action feeds an `IndexSplitter` (`barrelCount = N`, extending the existing `MechanismLinkKind.Index` cylinder logic) with three clean modes:
  - `Rotary` (Terran miniguns / Gatling barrels): A single 1D `Rotor` part turns `1/N` rev per cycle, indexing muzzle socket, chamber, and heat per barrel `i % N`.
  - `Alternating` (double-barrel / twin autocannons): Advances `i = (i + 1) % N` on each shot/cycle.
  - `Volley` (salvo/shotgun discharge): Fires all `N` loaded barrels simultaneously on a single `Strike`.
- **Velocity-Scaled Mechanical Audio & Stop Hysteresis:**
  - `MechanismEvent` impacts (`BoltBack`, `BoltClosed`, `BoltLocked`, `HammerCocked`, `Fed`, `CaseOut`) scale volume and pitch by actual impact speed `|v|` and part mass (quiet *snick* on a gentle press-check, loud *clack* when slammed).
  - Stop impacts require a **re-arm hysteresis distance** (must move off the stop before re-triggering) so holding a charging handle or slide against the rear stop never loops audio.
- **Reverse Engineering & Cross-Faction Kitbashing:**
  - **Freedom Rangers (Blue):** Heavy stamped/welded receivers, high-pressure `.50`/4-gauge chambers, heavy recoil buffers — high impulse, slow cyclic rate.
  - **Terran Empire (Red):** Precision machined multi-barrel/rotary assemblies, belt-feed trays, heavy cooling jackets — extreme cyclic rate, high heat output.
  - **Ruin Splicers (Purple):** Sleek grown-metal ergonomic shells, zero-drop directed energy / slow high-yield plasma cores, bio-capacitors instead of mechanical springs.
  - Players can salvage enemy modules (e.g., grafting a Terran rotary barrel or Ruin Splicer emitter onto a Freedom Ranger chassis at a workbench) with compatibility adapters and real physical trade-offs (weight, heat, recoil, power draw).

---

## 5. 300-Player Performance & Culling Rules

- **Merged Exterior Draw:** When a modular gun is assembled or modified, bake its static exterior modules (`frame` bone) into a cached combined mesh per unique module hash so equipped rifles remain **1 instanced draw call**.
- **Interior Culling:** Internal parts (`Bolt`, `Hammer`, `FiringPin`, `Sear`, `Buffer`, `SpringRenderPass`) are skipped for distant players (`> 6 m`) or when X-ray (`H`) is disabled.
- **Zero Per-Frame Allocations:** Module-to-mechanism compilation runs only on spawn or workbench modification, never inside `Update()`.
