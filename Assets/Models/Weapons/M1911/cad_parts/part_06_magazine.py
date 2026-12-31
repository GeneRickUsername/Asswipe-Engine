import math
import FreeCAD as App
import Part

from cad_common import (
    IN, V,
    GRIP_DEG, PIN_MAG_CATCH,
    y_front_strap,
    extrude_xy, extrude_yz,
    make_cyl_x,
    sample_arc,
    safe_fuse,
)

# =====================================================================
# BOM ITEM 48: MAGAZINE ASSEMBLY (BC10091603) + ITEM 47b: TOP .45 ACP
# Rio Benson M1911-A1 Redux Drawings (Pages 30, 41, 42, 43, 57, 59)
# =====================================================================
# Built in local magazine coordinates:
#   -Y = forward (rounded front nose / muzzle side)
#   +Y = rearward (flat spine)
#   +Z = upward along magazine tube axis (base center at Z=0, top at Z=113.69)
#   +X = shooter's left (mag catch notch & follower slide-stop shelf)
# Then transformed by a single shared Placement into receiver/world space.

TUBE_LEN   = 4.476 * IN    # 113.690 mm overall tube height
TUBE_DEPTH = 1.372 * IN    # 34.849 mm front-to-back
TUBE_W     = 0.541 * IN    # 13.741 mm overall width
TUBE_WALL  = 0.90          # mm (0.026" nominal; 0.90 mm for crisp manifold mesh)
R_FRONT    = 0.270 * IN    # 6.858 mm front nose radius
LIP_OPEN_W = 0.360 * IN    # 9.144 mm feed-lip opening width

BASE_LEN   = 1.510 * IN    # 38.354 mm baseplate length
BASE_W     = 0.560 * IN    # 14.224 mm baseplate width (flush with tube)
BASE_THK   = 0.063 * IN    # 1.600 mm baseplate thickness
BASE_R_TOE = 0.243 * IN    # 6.172 mm rounded front toe radius
PIN_SPAN   = 0.854 * IN    # 21.692 mm rivet pin spacing
PIN_DIA    = 0.063 * IN    # 1.600 mm baseplate pin diameter
PIN_LEN    = 0.600 * IN    # 15.240 mm baseplate pin length

# Grip heel rises at 8.4 deg in world space while tube leans back at 17.5 deg.
# Therefore, in local tube coords the baseplate tilts by -(17.5 - 8.4) = -9.1 deg.
HEEL_WORLD_DEG = 8.4
BASE_TILT_DEG  = -(GRIP_DEG - HEEL_WORLD_DEG)
BASE_TILT_RAD  = math.radians(BASE_TILT_DEG)
BASE_TILT_PL   = App.Placement(V(0.0, 0.0, 0.0), App.Rotation(V(1, 0, 0), BASE_TILT_DEG))

# Shared world placement for all magazine sub-components
MAG_ORIGIN    = V(0.0, y_front_strap(-57.5) + 19.0, -56.5)
MAG_PLACEMENT = App.Placement(MAG_ORIGIN, App.Rotation(V(1, 0, 0), GRIP_DEG))


def _to_world(shape):
    """Apply the shared magazine assembly placement to a local-space shape."""
    s = shape.copy()
    s.Placement = MAG_PLACEMENT.multiply(s.Placement)
    return s


def _safe_cut(base, cutter):
    if base is None or cutter is None:
        return base
    try:
        return base.cut(cutter)
    except Exception:
        return base


def _tube_section_pts(half_w, y_front, y_rear, r_front, r_rear, arc_steps=12):
    """Build closed XY polygon for the M1911 D-shaped magazine tube cross-section."""
    rf = min(r_front, half_w - 0.05)
    rr = min(r_rear, half_w - 0.05)
    cy_front = y_front + rf
    cy_rear  = y_rear - rr

    pts = []
    # Front rounded nose (semicircle from +X side around -Y to -X side)
    pts.extend(sample_arc(0.0, cy_front, rf, 0.0, -180.0, steps=arc_steps))
    # Rear-right corner (-X, +Y)
    pts.extend(sample_arc(-half_w + rr, cy_rear, rr, 180.0, 90.0, steps=6))
    # Rear-left corner (+X, +Y)
    pts.extend(sample_arc(half_w - rr, cy_rear, rr, 90.0, 0.0, steps=6))
    return pts


def _rounded_rect_xy(half_w, y_front, y_rear, r_front, r_rear):
    """Build closed XY polygon for a plate with rounded front toe and rear corners."""
    rf = min(r_front, half_w - 0.05)
    rr = min(r_rear, half_w - 0.05)
    pts = []
    # Front-left (+X, -Y) to front-right (-X, -Y)
    pts.extend(sample_arc(half_w - rf, y_front + rf, rf, 0.0, -90.0, steps=8))
    pts.extend(sample_arc(-half_w + rf, y_front + rf, rf, -90.0, -180.0, steps=8))
    # Rear-right (-X, +Y) to rear-left (+X, +Y)
    pts.extend(sample_arc(-half_w + rr, y_rear - rr, rr, 180.0, 90.0, steps=6))
    pts.extend(sample_arc(half_w - rr, y_rear - rr, rr, 90.0, 0.0, steps=6))
    return pts


def _build_magazine_tube():
    """Item 48a: Magazine Tube (5508695)."""
    hw_out = TUBE_W * 0.5
    yf_out = -TUBE_DEPTH * 0.5
    yr_out =  TUBE_DEPTH * 0.5

    hw_in = hw_out - TUBE_WALL
    yf_in = yf_out + TUBE_WALL
    yr_in = yr_out - TUBE_WALL

    # Outer and inner tube shells (oversized at bottom for angled heel trim)
    outer_pts = _tube_section_pts(hw_out, yf_out, yr_out, R_FRONT, 1.2)
    inner_pts = _tube_section_pts(hw_in, yf_in, yr_in, max(R_FRONT - TUBE_WALL, 1.0), 0.7)

    outer = extrude_xy(outer_pts, TUBE_LEN + 8.0, z_start=-8.0)
    inner = extrude_xy(inner_pts, TUBE_LEN + 14.0, z_start=-10.0)

    # Add inward-curling top feed lips before hollowing the upper 3.5 mm region:
    # Inner cavity narrows from hw_in to LIP_OPEN_W/2 at the top feed-lip zone.
    lip_hw = LIP_OPEN_W * 0.5
    lip_z0 = TUBE_LEN - 3.6
    # Build main hollow body
    tube = _safe_cut(outer, inner)

    # Feed lip bridges along both +X and -X walls at the top rear section
    lip_y_front = -5.5
    lip_y_rear  = yr_out - 0.1
    lip_thk     = 1.15
    lip_left = Part.makeBox(
        hw_in - lip_hw + 0.5,
        lip_y_rear - lip_y_front,
        lip_thk,
        V(lip_hw, lip_y_front, TUBE_LEN - lip_thk),
    )
    lip_right = Part.makeBox(
        hw_in - lip_hw + 0.5,
        lip_y_rear - lip_y_front,
        lip_thk,
        V(-hw_in - 0.5, lip_y_front, TUBE_LEN - lip_thk),
    )
    # Tapered underside transition on feed lips for smooth cartridge guidance
    lip_blend_l = extrude_xy(
        [
            (lip_hw, lip_y_front),
            (hw_in + 0.4, lip_y_front),
            (hw_in + 0.4, lip_y_rear),
            (lip_hw + 0.4, lip_y_rear),
        ],
        2.0,
        z_start=lip_z0,
    )
    lip_blend_r = extrude_xy(
        [
            (-hw_in - 0.4, lip_y_front),
            (-lip_hw, lip_y_front),
            (-lip_hw - 0.4, lip_y_rear),
            (-hw_in - 0.4, lip_y_rear),
        ],
        2.0,
        z_start=lip_z0,
    )
    # Trim the blend to match outer envelope
    lip_solids = safe_fuse([lip_left, lip_right, lip_blend_l, lip_blend_r])
    if lip_solids is not None:
        try:
            lip_solids = lip_solids.common(outer)
        except Exception:
            pass
        tube = safe_fuse([tube, lip_solids])

    # 1) Trim bottom flush with top face of angled MagazineBase (z_bp = BASE_THK)
    bottom_trim = Part.makeBox(
        TUBE_W + 20.0,
        TUBE_DEPTH + 20.0,
        25.0,
        V(-(TUBE_W * 0.5 + 10.0), -(TUBE_DEPTH * 0.5 + 10.0), BASE_THK - 25.0),
    )
    bottom_trim.Placement = BASE_TILT_PL
    tube = _safe_cut(tube, bottom_trim)

    # 2) Top feed-lip 15-degree front taper & bullet-nose relief cutout
    taper_tan = math.tan(math.radians(15.0))
    y_taper_start = -4.0
    z_at_front = TUBE_LEN - (y_taper_start - yf_out) * taper_tan
    top_taper_pts = [
        (yf_out - 5.0, z_at_front - 1.5),
        (y_taper_start, TUBE_LEN + 0.05),
        (y_taper_start, TUBE_LEN + 10.0),
        (yf_out - 5.0, TUBE_LEN + 10.0),
    ]
    tube = _safe_cut(tube, extrude_yz(top_taper_pts, TUBE_W + 6.0))

    # Front nose relief notch (for bullet nose clearance on feed)
    front_notch = Part.makeBox(
        TUBE_W + 4.0,
        7.0,
        11.0,
        V(-(TUBE_W * 0.5 + 2.0), yf_out - 2.0, TUBE_LEN - 10.5),
    )
    tube = _safe_cut(tube, front_notch)

    # Rear breechface stripping-rail notch at top spine
    rear_notch = Part.makeBox(
        7.8,
        5.0,
        4.2,
        V(-3.9, yr_out - 3.5, TUBE_LEN - 3.8),
    )
    tube = _safe_cut(tube, rear_notch)

    # 3) Magazine catch rectangular lock notch on +X side (aligned with PIN_MAG_CATCH)
    mc_world = V(0.0, PIN_MAG_CATCH[0], PIN_MAG_CATCH[1])
    mc_local = MAG_PLACEMENT.inverse().multVec(mc_world)
    mc_w_y = 6.6   # front-to-back slot length
    mc_h_z = 4.8   # vertical slot height
    mc_cut = Part.makeBox(
        hw_out + 2.0,
        mc_w_y,
        mc_h_z,
        V(1.0, mc_local.y - mc_w_y * 0.5, mc_local.z - mc_h_z * 0.5),
    )
    tube = _safe_cut(tube, mc_cut)

    # 4) 5 round witness holes (Ø 0.156") along both sides
    wit_r = 0.156 * IN * 0.5
    wit_y = 2.0
    for i in range(5):
        wit_z = 24.0 + i * 15.0
        hole = make_cyl_x(-(hw_out + 2.0), wit_y, wit_z, wit_r, TUBE_W + 4.0)
        tube = _safe_cut(tube, hole)

    # 5) 2x Baseplate rivet pin cross-holes near bottom
    pin_r = PIN_DIA * 0.5
    for py in (-PIN_SPAN * 0.5, PIN_SPAN * 0.5):
        phole = make_cyl_x(-(hw_out + 2.0), py, BASE_THK + 2.3, pin_r, TUBE_W + 4.0)
        phole.Placement = BASE_TILT_PL
        tube = _safe_cut(tube, phole)

    return _to_world(tube)


def _build_magazine_base():
    """Item 48b: Magazine Base (6008606) with rounded front toe and 2 rivet bosses."""
    hw = BASE_W * 0.5
    # Protrude front toe ~3.0 mm forward of tube front (-17.42 mm)
    y_front = -20.40
    y_rear  = y_front + BASE_LEN  # +17.95 mm (flush with tube rear +17.42 mm)

    plate_pts = _rounded_rect_xy(hw, y_front, y_rear, BASE_R_TOE, 1.5)
    plate = extrude_xy(plate_pts, BASE_THK, z_start=0.0)

    # 2 internal rivet bosses (0.854" apart) fitting cleanly inside tube cavity
    boss_w = TUBE_W - 2.0 * TUBE_WALL - 0.25
    boss_y_len = 5.4
    boss_h = 4.6
    bosses = []
    for py in (-PIN_SPAN * 0.5, PIN_SPAN * 0.5):
        b = Part.makeBox(
            boss_w,
            boss_y_len,
            boss_h,
            V(-boss_w * 0.5, py - boss_y_len * 0.5, BASE_THK - 0.1),
        )
        bosses.append(b)

    # Thin central spring-retention pad between bosses
    pad = Part.makeBox(
        boss_w - 1.0,
        PIN_SPAN - boss_y_len + 0.4,
        1.2,
        V(-(boss_w - 1.0) * 0.5, -(PIN_SPAN - boss_y_len + 0.4) * 0.5, BASE_THK - 0.1),
    )

    base = safe_fuse([plate, pad] + bosses)

    # Drill cross-pin holes through the 2 rivet bosses
    pin_r = PIN_DIA * 0.5
    for py in (-PIN_SPAN * 0.5, PIN_SPAN * 0.5):
        hole = make_cyl_x(-(hw + 2.0), py, BASE_THK + 2.3, pin_r, BASE_W + 4.0)
        base = _safe_cut(base, hole)

    base.Placement = BASE_TILT_PL
    return _to_world(base)


def _build_magazine_base_pins():
    """Item 48c: 2x Magazine Base Rivet Pins (BC10091601)."""
    pin_r = PIN_DIA * 0.5
    pins = []
    for py in (-PIN_SPAN * 0.5, PIN_SPAN * 0.5):
        p = make_cyl_x(-PIN_LEN * 0.5, py, BASE_THK + 2.3, pin_r, PIN_LEN)
        p.Placement = BASE_TILT_PL
        pins.append(p)
    comp = Part.makeCompound(pins)
    return _to_world(comp)


def _build_magazine_spring():
    """Item 48d: Magazine Spring (6008607) — oval-helix compression spring."""
    wire_r = 0.047 * IN * 0.5  # 0.597 mm
    # 1.18" front-to-back x 0.33" wide (centerline radii inset by wire_r)
    rx = (0.330 * IN) * 0.5 - wire_r   # 3.594 mm
    ry = (1.180 * IN) * 0.5 - wire_r   # 14.389 mm

    z_start = 6.5    # above baseplate bosses
    z_end   = 97.5   # seated under follower deck
    turns   = 10
    pts_per_turn = 18
    total_steps = turns * pts_per_turn

    # Smooth oval-helix spine (slight superellipse factor keeps end radius > wire_r)
    pts = []
    for i in range(total_steps + 1):
        u = i / float(total_steps)
        theta = 2.0 * math.pi * turns * u
        cx = math.cos(theta)
        sy = math.sin(theta)
        # Slightly fuller oval in X so minimum bend radius > 1.2 mm > wire_r
        x = rx * math.copysign(abs(cx) ** 0.82, cx)
        y = ry * sy
        z = z_start + (z_end - z_start) * u
        pts.append(V(x, y, z))

    spring = None
    try:
        bsp = Part.BSplineCurve()
        bsp.interpolate(pts)
        spine = Part.Wire([bsp.toShape()])
        e0 = spine.Edges[0]
        t0 = e0.tangentAt(e0.FirstParameter)
        c0 = e0.valueAt(e0.FirstParameter)
        profile = Part.Wire([Part.makeCircle(wire_r, c0, t0)])
        spring = spine.makePipeShell([profile], True, True)
    except Exception:
        # Clean fallback: stacked oval coil rings built from swept closed loops
        coils = []
        pitch = (z_end - z_start) / float(turns)
        for k in range(turns):
            zk = z_start + (k + 0.5) * pitch
            ring_pts = []
            for j in range(pts_per_turn):
                th = 2.0 * math.pi * (j / float(pts_per_turn))
                cx = math.cos(th)
                sy = math.sin(th)
                ring_pts.append(V(rx * math.copysign(abs(cx) ** 0.82, cx), ry * sy, zk))
            ring_pts.append(ring_pts[0])
            try:
                rbsp = Part.BSplineCurve()
                rbsp.interpolate(ring_pts, PeriodicFlag=True)
                rw = Part.Wire([rbsp.toShape()])
                re0 = rw.Edges[0]
                prof = Part.Wire([Part.makeCircle(wire_r, re0.valueAt(re0.FirstParameter), re0.tangentAt(re0.FirstParameter))])
                coils.append(rw.makePipeShell([prof], True, True))
            except Exception:
                # Ultimate fallback: simple box-coil frame
                coils.append(Part.makeTorus(rx, wire_r, V(0.0, 0.0, zk), V(0, 0, 1)))
        spring = safe_fuse(coils)

    return _to_world(spring)


def _build_magazine_follower():
    """Item 48e: Magazine Follower (6008608) — folded sheet steel with 111.5° skirt,
    cartridge dimple, and +X slide-stop lifting shelf."""
    thk = 0.042 * IN  # 1.067 mm
    inner_w = TUBE_W - 2.0 * TUBE_WALL
    fol_w = min(0.478 * IN, inner_w - 0.30)  # fits cleanly inside 0.9 mm tube walls

    # Top deck slopes upward at 8 deg toward -Y to cradle the top .45 ACP round
    deck_ang = math.radians(8.0)
    y_rear  =  14.8
    y_front = -14.5
    z_rear  =  99.4
    z_front = z_rear + (y_rear - y_front) * math.tan(deck_ang)  # ~103.52 mm

    # Front skirt bends down inside the front inner wall (111.5 deg M1911 bend)
    skirt_len = 19.0
    skirt_dy =  1.2
    skirt_dz = -skirt_len
    y_sk_bot = y_front + skirt_dy
    z_sk_bot = z_front + skirt_dz

    # Rear stabilizer tab (folded down ~11 mm inside rear spine)
    rear_tab_len = 11.0
    z_rear_bot = z_rear - rear_tab_len

    # Build folded sheet-metal YZ profile (outer & inner offset by thk)
    yz_pts = [
        (y_sk_bot,          z_sk_bot),
        (y_front,           z_front),
        (y_rear,            z_rear),
        (y_rear,            z_rear_bot),
        (y_rear - thk,      z_rear_bot),
        (y_rear - thk,      z_rear - thk),
        (y_front + thk,     z_front - thk),
        (y_sk_bot + thk,    z_sk_bot),
    ]
    body = extrude_yz(yz_pts, fol_w, x_center=0.0)

    # Top cartridge-retention dimple (hemispherical bump on upper deck)
    y_dimp = -4.5
    z_dimp = z_rear + (y_rear - y_dimp) * math.tan(deck_ang)
    dimple = Part.makeSphere(1.55, V(0.0, y_dimp, z_dimp - 0.45))

    # +X slide-stop lifting shelf (stepped ledge on shooter's left front side)
    shelf_w = 2.6
    shelf_y_len = 7.5
    shelf_z_h = 2.4
    shelf = Part.makeBox(
        shelf_w,
        shelf_y_len,
        shelf_z_h,
        V(fol_w * 0.5 - shelf_w, y_front + 0.8, z_front - 8.2),
    )

    follower = safe_fuse([body, dimple, shelf])
    return _to_world(follower)


def _build_mag_round():
    """Item 47b: Top .45 ACP FMJ round seated in feed lips, angled 8° upward."""
    r_case   = 0.473 * IN * 0.5   # 6.007 mm
    r_mouth  = 0.470 * IN * 0.5   # 5.969 mm
    r_groove = 0.412 * IN * 0.5   # 5.232 mm
    r_bullet = 0.451 * IN * 0.5   # 5.728 mm

    case_len   = 0.898 * IN       # 22.809 mm
    oal        = 1.275 * IN       # 32.385 mm
    bullet_exp = oal - case_len   # 9.576 mm

    # Build half-silhouette in YZ plane (Y=0 at case head, Y=-oal at bullet tip)
    # and revolve 360° around the -Y axis.
    pts = [
        (0.0, 0.0),
        (0.0, r_case),
        (-1.25, r_case),          # rim thickness
        (-1.55, r_groove),        # extractor groove rear bevel
        (-3.20, r_groove),        # extractor groove floor
        (-3.80, r_case),          # extractor groove front bevel
        (-case_len, r_mouth),     # case mouth
        (-case_len, r_bullet),    # bullet seating step
    ]

    # Smooth round-nose FMJ ogive from y = -case_len to y = -oal
    ogive_steps = 14
    for i in range(1, ogive_steps):
        t = i / float(ogive_steps)
        # Quarter-ellipse / tangent ogive nose profile
        ang = t * (math.pi * 0.5)
        y_p = -case_len - bullet_exp * math.sin(ang)
        r_p = r_bullet * math.cos(ang)
        pts.append((y_p, r_p))

    pts.append((-oal, 0.0))

    vecs = [V(0.0, y, r) for (y, r) in pts]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    wire = Part.makePolygon(vecs)
    face = Part.Face(wire)
    cartridge = face.revolve(V(0.0, 0.0, 0.0), V(0.0, -1.0, 0.0), 360.0)

    # Position in local magazine space: rear case head at (0, +15.6, 106.0),
    # tilted nose-up by 8° (rotation -8° about +X).
    round_pl = App.Placement(
        V(0.0, 15.6, 106.0),
        App.Rotation(V(1, 0, 0), -8.0),
    )
    cartridge.Placement = round_pl
    return _to_world(cartridge)


def build_parts():
    return [
        {
            "name": "MagazineTube",
            "part_no": "5508695",
            "bom_item": 48,
            "shape": _build_magazine_tube(),
            "bone": "magazine",
            "slot": 1,
            "color": (0.30, 0.32, 0.36),
        },
        {
            "name": "MagazineBase",
            "part_no": "6008606",
            "bom_item": 48,
            "shape": _build_magazine_base(),
            "bone": "magazine",
            "slot": 1,
            "color": (0.26, 0.28, 0.32),
        },
        {
            "name": "MagazineBasePins",
            "part_no": "BC10091601",
            "bom_item": 48,
            "shape": _build_magazine_base_pins(),
            "bone": "magazine",
            "slot": 4,
            "color": (0.48, 0.50, 0.54),
        },
        {
            "name": "MagazineSpring",
            "part_no": "6008607",
            "bom_item": 48,
            "shape": _build_magazine_spring(),
            "bone": "mag_spring",
            "slot": 3,
            "color": (0.76, 0.62, 0.22),
        },
        {
            "name": "MagazineFollower",
            "part_no": "6008608",
            "bom_item": 48,
            "shape": _build_magazine_follower(),
            "bone": "mag_follower",
            "slot": 4,
            "color": (0.55, 0.57, 0.60),
        },
        {
            "name": "MagRound",
            "part_no": "45ACP",
            "bom_item": 47,
            "shape": _build_mag_round(),
            "bone": "magazine.round",
            "slot": 3,
            "color": (0.84, 0.68, 0.24),
        },
    ]
