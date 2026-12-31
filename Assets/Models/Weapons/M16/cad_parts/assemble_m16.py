import os
import sys
import json
import importlib
import traceback
import FreeCAD as App
import Part
import MeshPart

CAD_PARTS_DIR = r"C:\Users\Tired\GitHub\Asswipe Engine\Assets\Models\Weapons\M16\cad_parts"
OUT_DIR       = r"C:\Users\Tired\GitHub\Asswipe Engine\Assets\Models\Weapons\M16"
PARTS_OBJ_DIR = os.path.join(OUT_DIR, "parts_obj")
PARTS_STP_DIR = os.path.join(OUT_DIR, "parts_step")

os.makedirs(OUT_DIR, exist_ok=True)
os.makedirs(PARTS_OBJ_DIR, exist_ok=True)
os.makedirs(PARTS_STP_DIR, exist_ok=True)

if CAD_PARTS_DIR not in sys.path:
    sys.path.insert(0, CAD_PARTS_DIR)

import cad_common
importlib.reload(cad_common)

MODULES = [
    "part_01_lower_and_stock",
    "part_02_upper_and_barrel",
    "part_03_bcg_and_internals",
    "part_04_magazine",
]

DOC_NAME = "M16_CAD"
for dname in list(App.listDocuments().keys()):
    if dname == DOC_NAME:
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
            shape = p["shape"]
            if shape is None or shape.isNull():
                errors.append(f"{mod_name}.{name}: NULL shape")
                continue
            obj = doc.addObject("Part::Feature", name)
            obj.Shape = shape
            if hasattr(obj, "ViewObject") and obj.ViewObject is not None:
                obj.ViewObject.ShapeColor = p.get("color", (0.20, 0.21, 0.24))
            p["obj"] = obj
            all_entries.append(p)
        print(f"OK {mod_name}: {len(parts)} parts")
    except Exception as e:
        tb = traceback.format_exc()
        errors.append(f"{mod_name}: {e}\n{tb}")
        print(f"ERR {mod_name}: {e}")

doc.recompute()

fcstd_path = os.path.join(OUT_DIR, "m16.FCStd")
doc.saveAs(fcstd_path)

step_path = os.path.join(OUT_DIR, "m16.step")
Part.export([e["obj"] for e in all_entries], step_path)

manifest = []
for idx, e in enumerate(all_entries, 1):
    name = e["name"]
    obj = e["obj"]
    bone = e.get("bone", "frame")
    slot = e.get("slot", 0)
    stp_file = os.path.join(PARTS_STP_DIR, f"{idx:02d}_{name}.step")
    try:
        Part.export([obj], stp_file)
    except Exception:
        pass
    mesh = MeshPart.meshFromShape(Shape=obj.Shape, LinearDeflection=0.25, AngularDeflection=0.40, Relative=False)
    obj_path = os.path.join(PARTS_OBJ_DIR, f"{name}.obj")
    mesh.write(obj_path)
    manifest.append({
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

# Procedural GPU helical spring specs (meters, for SpringRenderPass!)
springs_spec = [
    {
        "name": "ActionBufferSpring",
        "bone_start": "bolt", "bone_end": "frame",
        "start_m": [0.0, 0.055, 0.072], "end_m": [0.0, 0.262, 0.072],
        "coil_radius_m": 0.0112, "wire_radius_m": 0.0011, "turns": 34.0,
        "color": [0.76, 0.62, 0.22], "oval_aspect": 1.0,
    },
    {
        "name": "MagazineSpring",
        "bone_start": "magazine", "bone_end": "mag_follower",
        "start_m": [0.0, -0.125, -0.130], "end_m": [0.0, -0.109, 0.034],
        "coil_radius_m": 0.0085, "wire_radius_m": 0.0009, "turns": 14.0,
        "color": [0.76, 0.62, 0.22], "oval_aspect": 2.8,
    },
]
springs_path = os.path.join(OUT_DIR, "springs.json")
with open(springs_path, "w") as f:
    json.dump(springs_spec, f, indent=2)

print(f"M16_ASSEMBLY_DONE: {len(all_entries)} parts built, {len(springs_spec)} GPU springs exported, {len(errors)} errors.")
if errors:
    for err in errors:
        print("ERROR:", err)
