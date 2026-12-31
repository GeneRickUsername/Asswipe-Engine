import math
import FreeCAD as App
import Part

# =====================================================================
# SHARED M16 GAME-ASSET COORDINATES & GEOMETRY HELPERS (mm)
# =====================================================================
# Matches Asswipe Engine weapon frame (converted from glTF Y-up meters):
#   glTF (+X left?, +Y up, +Z muzzle) <-> FreeCAD/Blender Z-up (mm):
#     -Y = Muzzle forward (glTF +Z = -Y / 1000)
#     +Z = Up             (glTF +Y = +Z / 1000)
#     +X = Shooter's Left (glTF +X = +X / 1000, -X = Shooter's Right / Ejection Port)
#
# Key Engine Socket Landmarks from M16.yml (mm):
#   Trigger:        Y = -30.5,  Z =  -1.0
#   Grip palm:      Y = +56.0,  Z = -22.0
#   MagazineWell:   Y = -109.0, Z =  +2.0
#   EjectionPort:   X = -13.5,  Y = -98.0,  Z = +72.0
#   Bore axis:      X =   0.0,              Z_B = +72.0
#   ChargingHandle: Y = +52.0,  Z = +90.5
#   RearSight:      Y = +30.0,  Z = +127.5
#   Optic rail:     Y = -30.0,  Z = +118.0
#   Handguard:      Y = -225.0, Z = +52.5
#   FrontSight:     Y = -452.0, Z = +130.0
#   Muzzle:         Y = -546.0, Z = +72.0
#   Buttstock rear: Y = +275.0 (approx 990 mm total OAL)

V = App.Vector

Z_BORE = 72.0     # Barrel & BCG centerline
Z_SPLIT = 50.0    # Upper / Lower receiver split plane
Y_REAR_REC = 45.0 # Rear of upper/lower receiver (buffer tube thread)
Y_FRONT_REC = -148.0 # Front of receiver / barrel nut
Y_MAG_CTR = -109.0
Y_TRIG = -30.5
Y_MUZZLE = -546.0
Y_FSB = -452.0

def extrude_yz(pts_yz, x_width, x_center=0.0):
    vecs = [V(x_center - x_width * 0.5, y, z) for (y, z) in pts_yz]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    face = Part.Face(Part.makePolygon(vecs))
    return face.extrude(V(x_width, 0.0, 0.0))

def extrude_xz(pts_xz, y_len, y_start=0.0):
    vecs = [V(x, y_start, z) for (x, z) in pts_xz]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    face = Part.Face(Part.makePolygon(vecs))
    return face.extrude(V(0.0, y_len, 0.0))

def extrude_xy(pts_xy, z_height, z_start=0.0):
    vecs = [V(x, y, z_start) for (x, y) in pts_xy]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    face = Part.Face(Part.makePolygon(vecs))
    return face.extrude(V(0.0, 0.0, z_height))

def make_cyl_x(x_start, cy, cz, radius, length):
    return Part.makeCylinder(radius, length, V(x_start, cy, cz), V(1, 0, 0))

def make_cyl_y(cx, y_start, cz, radius, length):
    return Part.makeCylinder(radius, length, V(cx, y_start, cz), V(0, 1, 0))

def make_cyl_z(cx, cy, z_start, radius, length):
    return Part.makeCylinder(radius, length, V(cx, cy, z_start), V(0, 0, 1))

def make_cone_y(cx, y_start, cz, r1, r2, length):
    return Part.makeCone(r1, r2, length, V(cx, y_start, cz), V(0, 1, 0))

def sample_arc(c1, c2, r, a0_deg, a1_deg, steps=10):
    pts = []
    for i in range(steps + 1):
        a = math.radians(a0_deg + (a1_deg - a0_deg) * (i / float(steps)))
        pts.append((c1 + r * math.cos(a), c2 + r * math.sin(a)))
    return pts

def try_fillet(shape, radius, edges=None):
    try:
        return shape.makeFillet(radius, edges if edges is not None else shape.Edges)
    except Exception:
        return shape

def safe_fuse(shapes):
    shapes = [s for s in shapes if s is not None and not s.isNull()]
    if not shapes:
        return None
    out = shapes[0]
    for s in shapes[1:]:
        try:
            out = out.fuse(s)
        except Exception:
            out = Part.makeCompound([out, s])
    return out

def safe_cut(base, cutter):
    if base is None or cutter is None or cutter.isNull():
        return base
    try:
        return base.cut(cutter)
    except Exception:
        return base
