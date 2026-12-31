import os
import sys
import json
import importlib
import traceback
import FreeCAD as App
import Part
import MeshPart

CAD_PARTS_DIR = r"C:\Users\Tired\GitHub\Asswipe Engine\Assets\Models\Weapons\M1911\cad_parts"
OUT_DIR       = r"C:\Users\Tired\GitHub\Asswipe Engine\Assets\Models\Weapons\M1911"
PARTS_OBJ_DIR = os.path.join(OUT_DIR, "parts_obj")
PARTS_STP_DIR = os.path.join(OUT_DIR, "parts_step")

os.makedirs(OUT_DIR, exist_ok=True)
os.makedirs(PARTS_OBJ_DIR, exist_ok=True)
os.makedirs(PARTS_STP_DIR, exist_ok=True)

if CAD_PARTS_DIR not in sys.path:
    sys.path.insert(0, CAD_PARTS_DIR)

# Helical springs are skipped in CAD/mesh export and rendered procedurally
# via the in-game helical spring shader using springs.json!
SKIP_HELICAL_SPRINGS = {
    "RecoilSpring",
    "FiringPinSpring",
    "Mainspring",
    "MagCatchSpring",
    "PlungerSpring",
    "MagazineSpring",
}

# Reload common first
import cad_common
importlib.reload(cad_common)

# Patch make_helix_spring to a fast no-op placeholder so modules don't spend
# time sweeping helical pipes we're skipping in favor of the GPU spring shader!
_orig_helix = cad_common.make_helix_spring
cad_common.make_helix_spring = lambda p0, p1, radius, wire_r, turns, ccw=True: Part.Shape()

MODULES = [
    "part_01_receiver",
    "part_02_slide_and_sights",
    "part_03_barrel_and_recoil",
    "part_04_fire_control",
    "part_05_controls_and_msh",
    "part_06_magazine",
]

# Close any previous M1911_A1_REDUX doc and create a clean one
DOC_NAME = "M1911_A1_REDUX"
for dname in list(App.listDocuments().keys()):
    if dname in (DOC_NAME, "M1911_A1_Benson", "M1911_CAD"):
        App.closeDocument(dname)

doc = App.newDocument(DOC_NAME)

all_entries = []
errors = []

for mod_name in MODULES:
    try:
        mod = importlib.import_module(mod_name)
        importlib.reload(mod)
        parts = mod.build_parts()
        for p in parts:
            name = p["name"]
            if name in SKIP_HELICAL_SPRINGS:
                continue
            shape = p["shape"]
            if shape is None or shape.isNull():
                errors.append(f"{mod_name}.{name}: NULL shape")
                continue
            obj = doc.addObject("Part::Feature", name)
            obj.Shape = shape
            if hasattr(obj, "ViewObject") and obj.ViewObject is not None:
                obj.ViewObject.ShapeColor = p.get("color", (0.35, 0.36, 0.40))
            p["obj"] = obj
            all_entries.append(p)
        print(f"OK {mod_name}: {len(parts)} parts")
    except Exception as e:
        tb = traceback.format_exc()
        errors.append(f"{mod_name}: {e}\n{tb}")
        print(f"ERR {mod_name}: {e}")

doc.recompute()

# Save native FreeCAD document
fcstd_path = os.path.join(OUT_DIR, "m1911.FCStd")
doc.saveAs(fcstd_path)

# Export full assembly STEP
step_path = os.path.join(OUT_DIR, "m1911.step")
Part.export([e["obj"] for e in all_entries], step_path)

# Export per-part STEP + tessellated OBJ + manifest.json
manifest = []
for e in all_entries:
    name = e["name"]
    obj = e["obj"]
    part_no = e.get("part_no", "")
    bom_item = e.get("bom_item", 0)
    bone = e.get("bone", "frame")
    slot = e.get("slot", 0)

    # Individual STEP per part (named by BOM item + PartNo + Name)
    stp_file = os.path.join(PARTS_STP_DIR, f"{bom_item:02d}_{part_no}_{name}.step")
    try:
        Part.export([obj], stp_file)
    except Exception:
        pass

    # Tessellated OBJ for Blender rigging
    mesh = MeshPart.meshFromShape(Shape=obj.Shape, LinearDeflection=0.18, AngularDeflection=0.35, Relative=False)
    obj_path = os.path.join(PARTS_OBJ_DIR, f"{name}.obj")
    mesh.write(obj_path)
    manifest.append({
        "bom_item": bom_item,
        "part_no": part_no,
        "name": name,
        "path": obj_path,
        "step_path": stp_file,
        "bone": bone,
        "slot": slot,
        "verts": mesh.CountPoints,
        "faces": mesh.CountFacets,
    })

manifest_path = os.path.join(PARTS_OBJ_DIR, "manifest.json")
with open(manifest_path, "w") as f:
    json.dump(manifest, f, indent=2)

# Write exact Rio Benson helical spring specs (in meters for engine shader!)
IN_M = 0.0254
springs_spec = [
    {
        "name": "RecoilSpring", "part_no": "5013200", "bom_item": 36,
        "bone_start": "recoil_plug", "bone_end": "frame",
        "start_m": [0.0, -0.1515, 0.03697], "end_m": [0.0, -0.0570, 0.03697],
        "coil_radius_m": 0.215 * IN_M, "wire_radius_m": 0.0215 * IN_M, "turns": 29.0,
        "color": [0.76, 0.62, 0.22],
    },
    {
        "name": "FiringPinSpring", "part_no": "5013204", "bom_item": 27,
        "bone_start": "slide", "bone_end": "firing_pin",
        "start_m": [0.0, -0.0110, 0.05310], "end_m": [0.0, 0.0235, 0.05310],
        "coil_radius_m": 0.1035 * IN_M, "wire_radius_m": 0.013 * IN_M, "turns": 38.0,
        "color": [0.75, 0.62, 0.24],
    },
    {
        "name": "Mainspring", "part_no": "5013208", "bom_item": 6,
        "bone_start": "frame", "bone_end": "hammer_strut",
        "start_m": [0.0, 0.0445, -0.0460], "end_m": [0.0, 0.0340, -0.0127],
        "coil_radius_m": 0.1365 * IN_M, "wire_radius_m": 0.0225 * IN_M, "turns": 19.5,
        "color": [0.76, 0.62, 0.22],
    },
    {
        "name": "MagCatchSpring", "part_no": "5013217", "bom_item": 20,
        "bone_start": "mag_catch", "bone_end": "frame",
        "start_m": [-0.0070, -0.00589, 0.01703], "end_m": [0.0070, -0.00589, 0.01703],
        "coil_radius_m": 0.0725 * IN_M, "wire_radius_m": 0.013 * IN_M, "turns": 11.0,
        "color": [0.76, 0.62, 0.22],
    },
    {
        "name": "PlungerSpring", "part_no": "5013194", "bom_item": 41,
        "bone_start": "frame", "bone_end": "frame",
        "start_m": [0.01208, -0.0050, 0.03060], "end_m": [0.01208, 0.00516, 0.03060],
        "coil_radius_m": 0.052 * IN_M, "wire_radius_m": 0.009 * IN_M, "turns": 12.5,
        "color": [0.76, 0.62, 0.22],
    },
    {
        "name": "MagazineSpring", "part_no": "6008607", "bom_item": 48,
        "bone_start": "magazine", "bone_end": "mag_follower",
        "start_m": [0.0, 0.0260, -0.0520], "end_m": [0.0, 0.0010, 0.0220],
        "coil_radius_m": 0.165 * IN_M, "wire_radius_m": 0.0235 * IN_M, "turns": 11.5,
        "color": [0.76, 0.62, 0.22],
        "oval_aspect": 3.5,
    },
]
springs_path = os.path.join(OUT_DIR, "springs.json")
with open(springs_path, "w") as f:
    json.dump(springs_spec, f, indent=2)

print(f"ASSEMBLY_DONE: {len(all_entries)} parts built, {len(springs_spec)} shader springs exported, {len(errors)} errors.")
if errors:
    for err in errors:
        print("ERROR:", err)
