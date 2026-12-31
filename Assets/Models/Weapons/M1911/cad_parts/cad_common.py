import math
import FreeCAD as App
import Part

# =====================================================================
# SHARED M1911-A1 REDUX DATUMS & GEOMETRY HELPERS (Rio Benson ©2012)
# =====================================================================
# All dimensions in the Benson drawings are in INCHES; FreeCAD uses mm.
IN = 25.4
V = App.Vector

# Unified Engine / Assembly Coordinate System (mm):
#   -Y = Muzzle forward,  +Y = Rearward
#   +Z = Up,              -Z = Down
#   +X = Shooter's Left (Thumb safety, Slide stop, Plunger tube, Mag catch)
#   -X = Shooter's Right (Ejection port, Extractor)
#
# Primary Benson Receiver Datums (Pages 50-51):
Y_X = -41.50                     # Datum X = Slide Stop Pin center
Z_Y =  40.50                     # Datum Y = Top of dust cover / bottom of slide
Z_B =  Z_Y + 0.496 * IN          # +53.10 mm = Barrel bore centerline (Slide p.54: .496)
Z_R =  Z_B - 0.635 * IN          # +36.97 mm = Recoil spring centerline (Slide p.54: .635)
Y_REAR = Y_X + 3.368 * IN        # +44.05 mm = Rear face of frame rails & slide

# Receiver Cross-Pin Centers (mm) from Benson Sheet 1 (Page 50):
PIN_SLIDE_STOP   = (Y_X,                 Z_Y - 0.195 * IN)  # (-41.50, 35.55) Ø.201
PIN_MAG_CATCH    = (Y_X + 1.402 * IN,    Z_Y - 0.924 * IN)  # ( -5.89, 17.03)
PIN_SEAR         = (Y_X + 2.602 * IN,    Z_Y - 0.431 * IN)  # ( 24.59, 29.55) Ø.110
PIN_HAMMER       = (Y_X + 2.973 * IN,    Z_Y - 0.252 * IN)  # ( 34.01, 34.10) Ø.1575
PIN_SAFETY_LOCK  = (Y_X + 3.018 * IN,    Z_Y - 0.450 * IN)  # ( 35.16, 29.07) Ø.1558
PIN_MSH          = (Y_X + 3.745 * IN,    Z_Y - 3.309 * IN)  # ( 53.62,-43.55) Ø.157
PIN_EJECTOR      = (Y_X + 2.328 * IN,    Z_Y - 0.016 * IN)  # ( 17.63, 40.09) Ø.0625

# Grip Geometry (17.5 deg back, 8.4 deg heel rise)
GRIP_DEG = 17.5
GRIP_RAD = math.radians(GRIP_DEG)
TAN_G    = math.tan(GRIP_RAD)
SIN_G    = math.sin(GRIP_RAD)
COS_G    = math.cos(GRIP_RAD)

def y_front_strap(z):
    """Y coordinate of grip front strap at height Z (17.5° slant)."""
    return -14.50 + (12.0 - z) * TAN_G

def y_frame_back(z):
    """Y coordinate of rear frame face (MSH dovetail seat) at height Z."""
    return y_front_strap(z) + 41.00

def extrude_yz(pts_yz, x_width, x_center=0.0):
    """Extrude a closed 2D polygon in the YZ plane symmetrically along X."""
    vecs = [V(x_center - x_width * 0.5, y, z) for (y, z) in pts_yz]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    wire = Part.makePolygon(vecs)
    face = Part.Face(wire)
    return face.extrude(V(x_width, 0.0, 0.0))

def extrude_xz(pts_xz, y_len, y_start=0.0):
    """Extrude a closed 2D polygon in the XZ plane along +Y from y_start."""
    vecs = [V(x, y_start, z) for (x, z) in pts_xz]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    wire = Part.makePolygon(vecs)
    face = Part.Face(wire)
    return face.extrude(V(0.0, y_len, 0.0))

def extrude_xy(pts_xy, z_height, z_start=0.0):
    """Extrude a closed 2D polygon in the XY plane along +Z from z_start."""
    vecs = [V(x, y, z_start) for (x, y) in pts_xy]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    wire = Part.makePolygon(vecs)
    face = Part.Face(wire)
    return face.extrude(V(0.0, 0.0, z_height))

def make_cyl_x(x_start, cy, cz, radius, length):
    return Part.makeCylinder(radius, length, V(x_start, cy, cz), V(1, 0, 0))

def make_cyl_y(cx, y_start, cz, radius, length):
    return Part.makeCylinder(radius, length, V(cx, y_start, cz), V(0, 1, 0))

def make_cyl_z(cx, cy, z_start, radius, length):
    return Part.makeCylinder(radius, length, V(cx, cy, z_start), V(0, 0, 1))

def make_cone_x(x_start, cy, cz, r1, r2, length):
    return Part.makeCone(r1, r2, length, V(x_start, cy, cz), V(1, 0, 0))

def make_cone_y(cx, y_start, cz, r1, r2, length):
    return Part.makeCone(r1, r2, length, V(cx, y_start, cz), V(0, 1, 0))

def make_cone_z(cx, cy, z_start, r1, r2, length):
    return Part.makeCone(r1, r2, length, V(cx, cy, z_start), V(0, 0, 1))

def sample_arc(c1, c2, r, a0_deg, a1_deg, steps=10):
    """Sample a 2D circular arc around (c1, c2) from a0_deg to a1_deg."""
    pts = []
    for i in range(steps + 1):
        a = math.radians(a0_deg + (a1_deg - a0_deg) * (i / float(steps)))
        pts.append((c1 + r * math.cos(a), c2 + r * math.sin(a)))
    return pts

def make_helix_spring(p0, p1, radius, wire_r, turns, ccw=True):
    """Build a swept helical compression spring from p0 to p1."""
    axis = p1 - p0
    length = axis.Length
    if length < 1e-4 or turns < 1:
        return Part.makeCylinder(radius, max(length, 1.0), p0, axis if length > 1e-4 else V(0, 0, 1))
    pitch = length / float(turns)
    helix = Part.makeHelix(pitch, length, radius, 0.0, not ccw)
    rot = App.Rotation(V(0, 0, 1), axis)
    helix.Placement = App.Placement(p0, rot)
    e0 = helix.Edges[0]
    t0 = e0.tangentAt(e0.FirstParameter)
    c0 = e0.valueAt(e0.FirstParameter)
    circle = Part.Wire([Part.makeCircle(wire_r, c0, t0)])
    try:
        return helix.makePipeShell([circle], True, True)
    except Exception:
        # Fallback: stacked tori if pipe shell fails on tight coil
        solids = []
        u = axis / length
        for i in range(int(turns)):
            pos = p0 + u * ((i + 0.5) * pitch)
            solids.append(Part.makeTorus(radius, wire_r, pos, u))
        out = solids[0]
        for s in solids[1:]:
            out = out.fuse(s)
        return out

def try_fillet(shape, radius, edges=None):
    try:
        return shape.makeFillet(radius, edges if edges is not None else shape.Edges)
    except Exception:
        return shape

def try_chamfer(shape, dist, edges=None):
    try:
        return shape.makeChamfer(dist, edges if edges is not None else shape.Edges)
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
