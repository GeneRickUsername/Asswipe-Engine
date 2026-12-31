import math
import FreeCAD as App
import Part

from cad_common import (
    IN, V, Z_Y, Y_REAR,
    PIN_SEAR, PIN_HAMMER, PIN_EJECTOR,
    GRIP_DEG, GRIP_RAD, TAN_G, SIN_G, COS_G,
    y_frame_back,
    extrude_yz, extrude_xz, extrude_xy,
    make_cyl_x, make_cyl_y, make_cyl_z,
    sample_arc, try_fillet, try_chamfer, safe_fuse,
)


def _ribbon_yz(spine_yz, thickness, x_width, x_center=0.0):
    """Build a manifold 3D flat ribbon from a 2D YZ spine curve."""
    n = len(spine_yz)
    left_pts = []
    right_pts = []
    half_t = thickness * 0.5
    for i in range(n):
        y, z = spine_yz[i]
        if i == 0:
            dy = spine_yz[1][0] - y
            dz = spine_yz[1][1] - z
        elif i == n - 1:
            dy = y - spine_yz[n - 2][0]
            dz = z - spine_yz[n - 2][1]
        else:
            dy = spine_yz[i + 1][0] - spine_yz[i - 1][0]
            dz = spine_yz[i + 1][1] - spine_yz[i - 1][1]
        seg_len = math.hypot(dy, dz)
        if seg_len < 1e-6:
            ny, nz = 1.0, 0.0
        else:
            # Normal perpendicular to (dy, dz)
            ny, nz = dz / seg_len, -dy / seg_len
        left_pts.append((y + ny * half_t, z + nz * half_t))
        right_pts.append((y - ny * half_t, z - nz * half_t))
    poly = left_pts + list(reversed(right_pts))
    return extrude_yz(poly, x_width, x_center=x_center)


def build_trigger_pad():
    """BOM Item 2a (5153127): Curved finger trigger pad with vertical serrations."""
    width_x = 0.226 * IN          # 5.74 mm
    z_bot = 12.70
    z_top = 27.30
    z_mid = 0.5 * (z_bot + z_top) # 20.00 mm (height 14.6 mm inside guard 12.5..27.5)
    y_back = -18.50
    y_front_tip = -28.00
    r_face = 0.500 * IN           # 12.70 mm concave finger arc

    # Circle center ahead of pad so front face is concave toward -Y
    dz_half = 0.5 * (z_top - z_bot)  # 7.30 mm
    dy_tip = math.sqrt(max(r_face * r_face - dz_half * dz_half, 1.0))
    y_arc_c = y_front_tip - dy_tip
    a_half = math.degrees(math.asin(dz_half / r_face))

    front_arc = sample_arc(y_arc_c, z_mid, r_face, -a_half, a_half, steps=16)

    # Slight rear relief taper at top/bottom to match classic M1911 trigger shoe
    pts_yz = list(front_arc) + [
        (y_back - 0.6, z_top),
        (y_back,       z_top - 1.5),
        (y_back,       z_bot + 1.5),
        (y_back - 0.6, z_bot),
    ]
    pad = extrude_yz(pts_yz, width_x, x_center=0.0)

    # Vertical grip serrations along the curved front face using torus cuts
    for x_off in (-2.0, -1.0, 0.0, 1.0, 2.0):
        try:
            groove = Part.makeTorus(r_face, 0.22, V(x_off, y_arc_c, z_mid), V(1, 0, 0))
            pad = pad.cut(groove)
        except Exception:
            pass

    return try_fillet(pad, 0.35)


def build_trigger_bow():
    """BOM Item 2b (5153126): Rectangular stirrup trigger bow around magwell."""
    w_out = 0.555 * IN            # 14.10 mm
    wall = 0.033 * IN             # 0.84 mm
    h_bow = 0.224 * IN            # 5.69 mm
    z_bot = 18.00
    z_top = z_bot + h_bow         # 23.69 mm
    z_mid = 0.5 * (z_bot + z_top)

    half_w = w_out * 0.5          # 7.05 mm
    half_in = half_w - wall       # 6.21 mm
    half_nose = 0.226 * IN * 0.5  # 2.87 mm (mates cleanly to TriggerPad)

    # Outer XY profile (oversized rearward so we can trim cleanly at 74.5 deg)
    outer_xy = [
        (-half_nose, -20.0),
        (-half_w,    -14.5),
        (-half_w,     25.0),
        ( half_w,     25.0),
        ( half_w,    -14.5),
        ( half_nose, -20.0),
    ]
    bow = extrude_xy(outer_xy, h_bow, z_start=z_bot)

    # 74.5 deg rear slant from horizontal => 15.5 deg from vertical
    slant_rad = math.radians(90.0 - 74.5)
    tan_s = math.tan(slant_rad)
    y_rear_mid = 22.50

    def y_rear_outer(z):
        return y_rear_mid + (z_mid - z) * tan_s

    # Trim outer rear face to 74.5 deg slant
    rear_trim_yz = [
        (y_rear_outer(z_bot - 1.0), z_bot - 1.0),
        (28.0,                      z_bot - 1.0),
        (28.0,                      z_top + 1.0),
        (y_rear_outer(z_top + 1.0), z_top + 1.0),
    ]
    bow = bow.cut(extrude_yz(rear_trim_yz, w_out + 4.0, x_center=0.0))

    # Inner magwell passage cutout with matching 74.5 deg rear face
    rear_wall = 1.00
    y_front_in = -14.00
    inner_yz = [
        (y_front_in,                            z_bot - 1.0),
        (y_rear_outer(z_bot - 1.0) - rear_wall, z_bot - 1.0),
        (y_rear_outer(z_top + 1.0) - rear_wall, z_top + 1.0),
        (y_front_in,                            z_top + 1.0),
    ]
    bow = bow.cut(extrude_yz(inner_yz, 2.0 * half_in, x_center=0.0))

    # Tapered front hollowing inside the bow nose
    nose_cut_xy = [
        (-half_nose + wall, -18.5),
        (-half_in,          -14.0),
        (-half_in,          -13.0),
        ( half_in,          -13.0),
        ( half_in,          -14.0),
        ( half_nose - wall, -18.5),
    ]
    bow = bow.cut(extrude_xy(nose_cut_xy, h_bow + 2.0, z_start=z_bot - 1.0))

    return try_fillet(bow, 0.20)


def build_sear_spring():
    """BOM Item 3 (6008602): 3-leaf flat sear spring along 17.5 deg grip slant."""
    total_w = 0.532 * IN          # 13.51 mm
    thick = 0.031 * IN            # 0.79 mm
    tab_h = 0.078 * IN            # 1.98 mm

    def y_base(z):
        # Sits behind magwell / ahead of MSH along 17.5 deg grip slant
        return y_frame_back(z) + 5.0

    # Solid lower base from Z = -36.5 up to Z = -10.0
    z_bot = -36.5
    z_split = -10.0
    base_spine = [
        (y_base(z_bot),   z_bot),
        (y_base(-24.0),  -24.0),
        (y_base(z_split), z_split),
    ]
    base = _ribbon_yz(base_spine, thick, total_w, x_center=0.0)

    # Bottom 0.078" locking tab bent forward (-Y) into frame slot
    y_b = y_base(z_bot)
    tab_pts = [
        (y_b - 2.6, z_bot),
        (y_b + 0.4, z_bot),
        (y_b + 0.4, z_bot + tab_h),
        (y_b - 2.6, z_bot + tab_h),
    ]
    # Narrower central locking tab (~0.25" wide) seated in frame slot
    tab = extrude_yz(tab_pts, 0.250 * IN, x_center=0.0)

    # Left leaf (+X side): engages sear lower leg (curves forward near top)
    left_spine = [
        (y_base(z_split),        z_split),
        (y_base(4.0),            4.0),
        (y_base(16.0) - 0.5,    16.0),
        (y_base(23.5) - 1.4,    23.5),
        (y_base(28.5) - 1.0,    28.5),
    ]
    left_leaf = _ribbon_yz(left_spine, thick, 4.10, x_center=4.70)

    # Center leaf (middle): engages disconnector spade (gentle forward curve)
    center_spine = [
        (y_base(z_split),        z_split),
        (y_base(4.0),            4.0),
        (y_base(16.0) - 0.8,    16.0),
        (y_base(22.5) - 1.8,    22.5),
        (y_base(26.5) - 1.4,    26.5),
    ]
    center_leaf = _ribbon_yz(center_spine, thick, 3.80, x_center=0.0)

    # Right leaf (-X side): engages grip safety (curves rearward near top)
    right_spine = [
        (y_base(z_split),        z_split),
        (y_base(4.0),            4.0),
        (y_base(16.0) + 0.6,    16.0),
        (y_base(24.0) + 2.0,    24.0),
        (y_base(30.2) + 3.2,    30.2),
    ]
    right_leaf = _ribbon_yz(right_spine, thick, 4.10, x_center=-4.70)

    spring = safe_fuse([base, tab, left_leaf, center_leaf, right_leaf])
    return try_fillet(spring, 0.15)


def build_sear():
    """BOM Item 10 (7268068): Pivoting sear on PIN_SEAR."""
    sy, sz = PIN_SEAR             # (24.59, 29.55)
    width_x = 0.309 * IN          # 7.85 mm
    r_pin = 0.111 * IN * 0.5      # 1.41 mm

    # Contoured YZ profile around PIN_SEAR:
    # - Upper nose rises to (27.6, 36.2) to engage hammer full-cock hooks
    # - Lower leg extends down-rearward to Z = 21.0 to meet trigger bow / sear spring
    pts_yz = [
        (sy - 2.6, sz + 0.4),     # front of pivot boss
        (sy - 1.8, sz + 2.8),     # concave front throat
        (sy + 0.2, sz + 5.2),     # upper front ramp
        (sy + 2.1, sz + 6.7),     # top-front of sear nose (Z ≈ 36.25)
        (sy + 3.4, sz + 6.4),     # sear nose engagement flat
        (sy + 3.5, sz + 4.4),     # rear under-nose
        (sy + 2.7, sz + 1.5),     # rear of pivot boss
        (sy + 3.2, sz - 2.0),     # rear upper leg
        (sy + 3.5, sz - 6.8),     # rear lower spring pad (Y ≈ 28.1, Z ≈ 22.75)
        (sy + 2.4, sz - 8.5),     # bottom rear heel (Z ≈ 21.05)
        (sy + 0.4, sz - 8.4),     # bottom front toe
        (sy - 1.5, sz - 7.0),     # front disconnector contact foot (Y ≈ 23.1)
        (sy - 0.8, sz - 4.2),     # lower front relief
        (sy - 2.2, sz - 1.8),     # under pivot boss
    ]
    sear = extrude_yz(pts_yz, width_x, x_center=0.0)

    # Drill Ø 0.111" sear pin hole
    hole = make_cyl_x(-width_x, sy, sz, r_pin, 2.0 * width_x)
    sear = sear.cut(hole)

    return try_fillet(sear, 0.22)


def build_disconnector():
    """BOM Item 11 (6008603): Disconnector ahead of sear."""
    y_c = 21.50
    w_spade = 0.285 * IN          # 7.24 mm
    w_slot = 0.155 * IN           # 3.94 mm
    r_head = 0.107 * IN * 0.5     # 1.359 mm (Ø 0.107")
    t_body = 2.20                 # Y thickness of flat paddle

    # Flat lower spade + slotted mid-body in XZ, extruded along Y
    # Z = 17.0 .. 36.0
    body_xz = [
        (-w_spade * 0.35, 17.0),
        (-w_spade * 0.50, 18.8),
        (-w_spade * 0.50, 34.5),
        (-r_head,         36.8),
        ( r_head,         36.8),
        ( w_spade * 0.50, 34.5),
        ( w_spade * 0.50, 18.8),
        ( w_spade * 0.35, 17.0),
    ]
    body = extrude_xz(body_xz, t_body, y_start=y_c - t_body * 0.5)

    # Angled rear wedge ramp on bottom spade (for trigger bow / sear spring camming)
    wedge_yz = [
        (y_c - t_body * 0.5, 17.0),
        (y_c + 1.8,          20.2),
        (y_c + 1.8,          23.5),
        (y_c + t_body * 0.5, 25.2),
        (y_c - t_body * 0.5, 25.2),
    ]
    spade_wedge = extrude_yz(wedge_yz, w_spade, x_center=0.0)
    body = safe_fuse([body, spade_wedge])

    # 0.155" wide vertical center slot around sear pin height (Z = 26.2 .. 33.2)
    z_slot_bot = 26.2
    z_slot_top = 33.2
    r_slot = w_slot * 0.5
    slot_box = Part.makeBox(
        w_slot, t_body + 6.0, (z_slot_top - z_slot_bot) - w_slot,
        V(-r_slot, y_c - 3.0, z_slot_bot + r_slot),
    )
    slot_c1 = make_cyl_y(0.0, y_c - 3.0, z_slot_bot + r_slot, r_slot, t_body + 6.0)
    slot_c2 = make_cyl_y(0.0, y_c - 3.0, z_slot_top - r_slot, r_slot, t_body + 6.0)
    slot_cut = safe_fuse([slot_box, slot_c1, slot_c2])
    body = body.cut(slot_cut)

    # Upper cylindrical stem + rounded top head reaching Z = 44.50
    z_sphere_c = 44.50 - r_head   # 43.141 mm
    stem = make_cyl_z(0.0, y_c, 35.5, r_head, z_sphere_c - 35.5)
    head = Part.makeSphere(r_head, V(0.0, y_c, z_sphere_c))

    disc = safe_fuse([body, stem, head])
    return try_fillet(disc, 0.15)


def build_sear_pin():
    """BOM Item 12 (5013211): Sear pin with flanged head on +X side."""
    sy, sz = PIN_SEAR
    r_shaft = 0.110 * IN * 0.5    # 1.397 mm
    length = 0.780 * IN           # 19.81 mm
    r_head = 0.134 * IN * 0.5     # 1.702 mm
    head_t = 1.00

    x_start = -length * 0.5
    shaft = make_cyl_x(x_start, sy, sz, r_shaft, length)
    head = make_cyl_x(x_start + length - head_t, sy, sz, r_head, head_t)
    pin = safe_fuse([shaft, head])
    return try_chamfer(pin, 0.18)


def build_hammer():
    """BOM Item 13 (5503839): GI/Benson hammer in Condition 1 (cocked back)."""
    hy, hz = PIN_HAMMER           # (34.01, 34.10)
    sy_pin, sz_pin = 39.50, 32.00 # Hammer strut pin (0.232" from pivot)
    width_x = 0.309 * IN          # 7.85 mm
    r_pivot = 0.1575 * IN * 0.5   # 2.000 mm
    r_strut = 0.095 * IN * 0.5    # 1.207 mm

    # Sculpted GI/Benson hammer profile in YZ (Condition 1, cocked back):
    # - Pivot hub around (34.01, 34.10) & strut lug around (39.50, 32.00)
    # - Full-cock notch near (27.8, 35.8) and half-cock step near (29.2, 31.8)
    # - Curved neck sweeping back through slide slot to checkered spur (~0.72" reach)
    pts_yz = [
        # Bottom-front hooks (half-cock & full-cock notches)
        (27.8, 36.2),             # full-cock hook tip (engages sear nose)
        (29.3, 35.4),             # full-cock notch recess
        (28.5, 33.4),             # land between full & half cock
        (29.6, 32.4),             # half-cock notch recess
        (29.0, 30.8),             # half-cock safety shelf
        (31.2, 28.6),             # bottom of pivot hub
        (35.8, 28.2),             # lower rear hub
        (40.8, 29.4),             # lower strut lug
        (42.2, 31.5),             # rear of strut lug
        (41.6, 34.4),             # above strut lug
        (40.2, 36.8),             # rear concave throat under spur
        (43.5, 38.6),             # underside of spur sweep
        (48.8, 39.6),             # underside near spur tip
        (51.4, 41.2),             # spur tip bottom
        (51.6, 42.8),             # spur tip top (~18.8 mm / 0.74" reach from pivot)
        (49.2, 44.4),             # top of spur (checkered crest)
        (45.5, 45.6),             # top of spur crest
        (42.2, 46.0),             # crown of hammer head
        (39.4, 44.6),             # striking face upper (rotated back in Cond. 1)
        (36.2, 41.6),             # striking face mid
        (33.5, 39.6),             # front neck above pivot
        (30.4, 38.6),             # front shoulder above hooks
    ]
    hammer = extrude_yz(pts_yz, width_x, x_center=0.0)

    # 5 checkering grooves across the top of the spur
    groove_pts = [
        (43.6, 45.9),
        (45.2, 45.65),
        (46.8, 45.2),
        (48.3, 44.7),
        (49.8, 43.9),
    ]
    for gy, gz in groove_pts:
        try:
            g = make_cyl_x(-width_x, gy, gz + 0.15, 0.36, 2.0 * width_x)
            hammer = hammer.cut(g)
        except Exception:
            pass

    # Drill Ø 0.1575" hammer pivot hole & Ø 0.095" strut pin hole
    pivot_hole = make_cyl_x(-width_x, hy, hz, r_pivot, 2.0 * width_x)
    strut_hole = make_cyl_x(-width_x, sy_pin, sz_pin, r_strut, 2.0 * width_x)
    hammer = hammer.cut(pivot_hole).cut(strut_hole)

    return try_fillet(hammer, 0.30)


def build_hammer_strut():
    """BOM Item 14 (6008600): Curved hammer strut from strut pin to MSH cap."""
    sy_pin, sz_pin = 39.50, 32.00
    thick_x = 0.107 * IN          # 2.72 mm
    r_hole = 0.098 * IN * 0.5     # 1.245 mm clearance for Ø 0.096" pin

    # Curved lever sweeping from strut pin (39.5, 32.0) down into MSH cap (44.0, -2.0)
    # Tapered YZ profile with rounded pivot eye and rounded mainspring cap tip
    eye_arc = sample_arc(sy_pin, sz_pin, 2.40, -10.0, 190.0, steps=10)
    tip_arc = sample_arc(44.0, -2.0, 1.35, 190.0, 350.0, steps=8)

    pts_yz = (
        list(eye_arc)
        + [
            (37.6, 28.0),
            (38.8, 20.0),
            (40.8, 10.0),
            (42.3,  2.0),
        ]
        + list(tip_arc)
        + [
            (45.1,  2.5),
            (43.9, 10.5),
            (42.2, 20.5),
            (41.4, 28.0),
        ]
    )
    strut = extrude_yz(pts_yz, thick_x, x_center=0.0)

    # Drill strut pin hole
    hole = make_cyl_x(-thick_x, sy_pin, sz_pin, r_hole, 2.0 * thick_x)
    strut = strut.cut(hole)

    return try_fillet(strut, 0.25)


def build_hammer_strut_pin():
    """BOM Item 15 (5013207): Hammer strut pin."""
    sy_pin, sz_pin = 39.50, 32.00
    r_pin = 0.096 * IN * 0.5      # 1.219 mm
    length = 0.305 * IN           # 7.75 mm
    pin = make_cyl_x(-length * 0.5, sy_pin, sz_pin, r_pin, length)
    return try_chamfer(pin, 0.15)


def build_hammer_pin():
    """BOM Item 16 (5013206): Hammer pin with flanged head on +X side."""
    hy, hz = PIN_HAMMER
    r_shaft = 0.157 * IN * 0.5    # 1.994 mm
    length = 0.786 * IN           # 19.96 mm
    r_head = 0.182 * IN * 0.5     # 2.311 mm
    head_t = 1.10

    x_start = -length * 0.5
    shaft = make_cyl_x(x_start, hy, hz, r_shaft, length)
    head = make_cyl_x(x_start + length - head_t, hy, hz, r_head, head_t)
    pin = safe_fuse([shaft, head])
    return try_chamfer(pin, 0.20)


def build_ejector():
    """BOM Item 22 (6019024): Top-left rail ejector with front & rear legs."""
    x_c = 5.60
    y_front = 12.00
    body_len = 0.964 * IN         # 24.49 mm (Y = 12.0 .. 36.49)
    y_back = y_front + body_len
    width_x = 0.138 * IN          # 3.51 mm
    height_z = 0.233 * IN         # 5.92 mm (Z = 40.50 .. 46.42)
    z_bot = Z_Y                   # 40.50 mm
    z_top = z_bot + height_z      # 46.42 mm

    # Contoured ejector body in YZ with angled front striking nose
    body_yz = [
        (y_front,        z_top - 1.2),   # front striking tip
        (y_front + 0.6,  z_top),         # top-front edge
        (y_back - 1.0,   z_top),         # top rail flat
        (y_back,         z_top - 1.0),   # rear bevel
        (y_back,         z_bot),         # rear bottom
        (y_front + 3.2,  z_bot),         # seated bottom on frame rail
        (y_front + 2.4,  z_bot + 1.8),   # front underside relief
        (y_front,        z_top - 2.6),   # under nose
    ]
    body = extrude_yz(body_yz, width_x, x_center=x_c)

    # Front long mounting leg: Ø 0.1245", 0.32" deep, centered at PIN_EJECTOR Y
    ey, ez = PIN_EJECTOR          # (17.63, 40.09)
    r_leg_f = 0.1245 * IN * 0.5   # 1.581 mm
    d_leg_f = 0.320 * IN          # 8.13 mm
    front_leg = make_cyl_z(x_c, ey, z_bot - d_leg_f, r_leg_f, d_leg_f + 1.0)

    # Rear short mounting leg: Ø 0.0965", 0.09" deep
    r_leg_r = 0.0965 * IN * 0.5   # 1.226 mm
    d_leg_r = 0.090 * IN          # 2.29 mm
    rear_leg = make_cyl_z(x_c, y_back - 2.2, z_bot - d_leg_r, r_leg_r, d_leg_r + 1.0)

    ejector = safe_fuse([body, front_leg, rear_leg])

    # Cross-pin notch in front leg for EjectorPin (Ø 0.064" clearance)
    pin_notch = make_cyl_x(x_c - width_x, ey, ez, 0.064 * IN * 0.5, 2.0 * width_x)
    ejector = ejector.cut(pin_notch)

    return try_fillet(ejector, 0.18)


def build_ejector_pin():
    """BOM Item 23 (5013203): Ejector retaining cross-pin."""
    ey, ez = PIN_EJECTOR          # (17.63, 40.09)
    r_pin = 0.063 * IN * 0.5      # 0.800 mm
    length = 0.610 * IN           # 15.49 mm
    pin = make_cyl_x(-length * 0.5, ey, ez, r_pin, length)
    return try_chamfer(pin, 0.10)


def build_parts():
    """Build all Fire Control Group parts (BOM Items 2, 3, 10-16, 22, 23)."""
    return [
        {
            "name": "TriggerPad",
            "part_no": "5153127",
            "bom_item": 2,
            "shape": build_trigger_pad(),
            "bone": "trigger",
            "slot": 1,
            "color": (0.30, 0.31, 0.34),
        },
        {
            "name": "TriggerBow",
            "part_no": "5153126",
            "bom_item": 2,
            "shape": build_trigger_bow(),
            "bone": "trigger",
            "slot": 1,
            "color": (0.42, 0.44, 0.48),
        },
        {
            "name": "SearSpring",
            "part_no": "6008602",
            "bom_item": 3,
            "shape": build_sear_spring(),
            "bone": "sear_spring",
            "slot": 3,
            "color": (0.74, 0.60, 0.22),
        },
        {
            "name": "Sear",
            "part_no": "7268068",
            "bom_item": 10,
            "shape": build_sear(),
            "bone": "sear",
            "slot": 4,
            "color": (0.52, 0.54, 0.58),
        },
        {
            "name": "Disconnector",
            "part_no": "6008603",
            "bom_item": 11,
            "shape": build_disconnector(),
            "bone": "disconnector",
            "slot": 4,
            "color": (0.52, 0.54, 0.58),
        },
        {
            "name": "SearPin",
            "part_no": "5013211",
            "bom_item": 12,
            "shape": build_sear_pin(),
            "bone": "frame",
            "slot": 1,
            "color": (0.32, 0.33, 0.36),
        },
        {
            "name": "Hammer",
            "part_no": "5503839",
            "bom_item": 13,
            "shape": build_hammer(),
            "bone": "hammer",
            "slot": 1,
            "color": (0.26, 0.27, 0.30),
        },
        {
            "name": "HammerStrut",
            "part_no": "6008600",
            "bom_item": 14,
            "shape": build_hammer_strut(),
            "bone": "hammer_strut",
            "slot": 4,
            "color": (0.55, 0.57, 0.60),
        },
        {
            "name": "HammerStrutPin",
            "part_no": "5013207",
            "bom_item": 15,
            "shape": build_hammer_strut_pin(),
            "bone": "hammer",
            "slot": 4,
            "color": (0.42, 0.43, 0.46),
        },
        {
            "name": "HammerPin",
            "part_no": "5013206",
            "bom_item": 16,
            "shape": build_hammer_pin(),
            "bone": "frame",
            "slot": 1,
            "color": (0.32, 0.33, 0.36),
        },
        {
            "name": "Ejector",
            "part_no": "6019024",
            "bom_item": 22,
            "shape": build_ejector(),
            "bone": "ejector",
            "slot": 4,
            "color": (0.42, 0.44, 0.48),
        },
        {
            "name": "EjectorPin",
            "part_no": "5013203",
            "bom_item": 23,
            "shape": build_ejector_pin(),
            "bone": "frame",
            "slot": 4,
            "color": (0.38, 0.40, 0.44),
        },
    ]
