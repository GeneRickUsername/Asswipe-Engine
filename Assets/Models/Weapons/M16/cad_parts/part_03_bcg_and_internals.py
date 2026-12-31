import math
import Part
from cad_common import (
    V,
    Z_BORE,
    Y_REAR_REC,
    Y_FRONT_REC,
    Y_MAG_CTR,
    Y_TRIG,
    extrude_yz,
    extrude_xz,
    extrude_xy,
    make_cyl_x,
    make_cyl_y,
    make_cyl_z,
    sample_arc,
    try_fillet,
    safe_fuse,
    safe_cut,
)

# Material slots & RGB colors matching M16.yml
SLOT_DARK_STEEL = 1
COL_DARK_STEEL = (0.10, 0.11, 0.12)

SLOT_BRIGHT_STEEL = 3
COL_BRIGHT_STEEL = (0.48, 0.50, 0.55)

SLOT_BRASS = 4
COL_BRASS = (0.78, 0.58, 0.22)

SLOT_COPPER = 5
COL_COPPER = (0.66, 0.36, 0.18)


def _revolve_bore(pts_yr):
    """Revolve a closed (y, radius) profile 360 deg around the bore axis (X=0, Z=Z_BORE)."""
    vecs = [V(0.0, y, Z_BORE + r) for (y, r) in pts_yr]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    face = Part.Face(Part.makePolygon(vecs))
    return face.revolve(V(0.0, 0.0, Z_BORE), V(0.0, 1.0, 0.0), 360.0)


def _build_bolt_carrier():
    # 1. Main cylindrical carrier body: dia 24 mm (r=12), Y = -125 .. +42, centered at Z_BORE
    body = make_cyl_y(0.0, -125.0, Z_BORE, 12.0, 167.0)

    # 2. Flat bottom rail (M16 full-auto lower skirt) overlapping cylinder underside
    bottom_rail = Part.makeBox(13.0, 163.0, 7.0, V(-6.5, -123.0, 57.0))

    # 3. Top gas key block: 12 mm wide x 40 mm long at Z = 84 .. 92, Y = -115 .. -75
    gas_key = Part.makeBox(12.0, 40.0, 10.0, V(-6.0, -115.0, 82.0))
    # Forward gas key nozzle engaging the gas tube
    gas_snout = make_cyl_y(0.0, -128.0, 88.5, 3.0, 15.0)

    # 4. Cam pin boss protruding just ahead of the gas key
    cam_boss = Part.makeBox(8.0, 6.5, 6.0, V(-4.0, -122.0, 81.5))

    # 5. 7-lug rotating bolt head protruding forward: Y = -145 .. -125, dia 16 mm (r=8)
    bolt_body = make_cyl_y(0.0, -145.0, Z_BORE, 8.0, 22.0)

    lugs = []
    # 8 radial slots around XZ bore: 7 locking lugs + 1 extractor at 180 deg (-X right side)
    half_ang = math.radians(12.0)
    r_in = 7.2
    r_out = 10.6
    for i in range(8):
        if i == 4:
            # 180 deg (-X) reserved for the extractor claw
            continue
        ang = math.radians(i * 45.0)
        a0 = ang - half_ang
        a1 = ang + half_ang
        pts_xz = [
            (r_in * math.cos(a0), Z_BORE + r_in * math.sin(a0)),
            (r_out * math.cos(a0), Z_BORE + r_out * math.sin(a0)),
            (r_out * math.cos(a1), Z_BORE + r_out * math.sin(a1)),
            (r_in * math.cos(a1), Z_BORE + r_in * math.sin(a1)),
        ]
        lugs.append(extrude_xz(pts_xz, 7.5, y_start=-144.5))

    # Extractor claw along -X (right) side of bolt head
    extractor = Part.makeBox(3.4, 17.0, 4.2, V(-10.4, -144.5, Z_BORE - 2.1))

    shape = safe_fuse([body, bottom_rail, gas_key, gas_snout, cam_boss, bolt_body, extractor] + lugs)

    # --- Subtractive mechanical details ---
    cutters = []

    # Internal carrier bore (dia 10 mm) so the nested firing pin is visible in X-ray
    cutters.append(make_cyl_y(0.0, -124.0, Z_BORE, 5.0, 167.0))
    # Firing pin channel through bolt head
    cutters.append(make_cyl_y(0.0, -143.0, Z_BORE, 2.0, 21.0))
    # Recessed bolt face at Y = -145 .. -142.5 to seat the 5.56 case head (dia 9.6 mm)
    cutters.append(make_cyl_y(0.0, -145.5, Z_BORE, 5.0, 3.0))

    # Gas key nozzle bore + two staked socket-head screw recesses
    cutters.append(make_cyl_y(0.0, -129.0, 88.5, 1.7, 13.0))
    cutters.append(make_cyl_z(0.0, -105.0, 90.0, 2.2, 3.0))
    cutters.append(make_cyl_z(0.0, -85.0, 90.0, 2.2, 3.0))

    # Bottom feed-lip / hammer-clearance channel along underside rail
    cutters.append(Part.makeBox(7.2, 146.0, 5.0, V(-3.6, -124.0, 56.5)))

    # Right-side (-X) ejection-port relief flat + 2 gas vent ports
    cutters.append(Part.makeBox(2.0, 34.0, 10.0, V(-13.2, -114.0, Z_BORE - 5.0)))
    cutters.append(make_cyl_x(-13.5, -106.0, Z_BORE, 1.8, 9.5))
    cutters.append(make_cyl_x(-13.5, -98.0, Z_BORE, 1.8, 9.5))

    # Right-side (-X) forward-assist serration notches (7 ratchet teeth)
    for idx in range(7):
        y_notch = -74.0 + idx * 5.5
        cutters.append(Part.makeBox(2.5, 2.6, 9.0, V(-12.7, y_notch, Z_BORE - 4.5)))

    for c in cutters:
        shape = safe_cut(shape, c)

    return try_fillet(shape, 0.4)


def _build_firing_pin():
    # Slender internal firing pin: dia 3.2 mm shaft (r=1.6), dia 7.5 mm rear flange (r=3.75),
    # Y = -140 .. -10, centered on Z_BORE
    pts_yr = [
        (-140.0, 0.0),
        (-140.0, 0.5),
        (-137.0, 1.6),
        (-23.0, 1.6),
        (-18.0, 3.75),
        (-15.2, 3.75),
        (-15.0, 2.2),
        (-13.0, 2.2),
        (-12.8, 3.75),
        (-10.0, 3.75),
        (-10.0, 0.0),
    ]
    shape = _revolve_bore(pts_yr)
    return try_fillet(shape, 0.15)


def _build_charging_handle():
    # 1. Slender channel shaft: 13 mm wide x 7 mm tall, Y = -120 .. +46, Z = 89 (Z = 85.5 .. 92.5)
    shaft = Part.makeBox(13.0, 166.0, 7.0, V(-6.5, -120.0, 85.5))

    # 2. Rear T-handle cross-bar: 52 mm wide x 16 mm tall at Y = +46 .. +60, Z = 90.5 (Z = 82.5 .. 98.5)
    t_bar_xy = [
        (-6.5, 45.0),
        (-8.0, 48.0),
        (-22.0, 49.5),
        (-26.0, 52.5),
        (-26.0, 57.5),
        (-23.0, 60.0),
        (23.0, 60.0),
        (26.0, 57.5),
        (26.0, 52.5),
        (22.0, 49.5),
        (8.0, 48.0),
        (6.5, 45.0),
    ]
    t_bar = extrude_xy(t_bar_xy, 16.0, z_start=82.5)

    # 3. Left-side (+X) latch lever with receiver catch hook & thumb paddle
    latch_xy = [
        (7.0, 43.5),
        (11.5, 43.5),
        (12.0, 47.0),
        (29.5, 48.5),
        (30.5, 51.0),
        (29.0, 54.5),
        (21.0, 53.5),
        (9.5, 51.0),
        (7.0, 49.0),
    ]
    latch = extrude_xy(latch_xy, 12.0, z_start=84.5)

    shape = safe_fuse([shaft, t_bar, latch])

    # Hollow underside channel in shaft that straddles the gas key (leaving front catch lip)
    channel_cut = Part.makeBox(8.4, 160.0, 4.5, V(-4.2, -116.5, 85.0))
    shape = safe_cut(shape, channel_cut)

    return try_fillet(shape, 0.6)


def _build_trigger():
    # Fire-control pocket body: Y = -44 .. -6, Z = +12 .. +28, width 11 mm
    body_yz = [
        (-44.0, 23.0),
        (-44.0, 28.0),
        (-36.0, 28.0),
        (-34.0, 25.5),
        (-24.0, 25.5),
        (-20.0, 24.0),
        (-6.0, 23.0),
        (-6.0, 15.0),
        (-24.0, 12.5),
        (-38.0, 12.5),
        (-42.0, 17.5),
    ]
    body = extrude_yz(body_yz, 11.0, x_center=0.0)

    # Curved finger shoe centered at (0, -30.5, -1.0), extending down to Z = -12
    # Front face curves through Y = -33.8 at Z = -1.0; rear face through Y = -27.2 at Z = -1.0
    front_arc = sample_arc(-45.8, -1.0, 12.0, -48.0, 45.0, steps=8)
    # sample_arc goes from bottom (-48 deg) to top (+45 deg)
    shoe_yz = [
        (-36.5, 14.0),
        (-25.5, 14.0),
        (-26.5, 6.0),
        (-27.2, -1.0),
        (-27.0, -7.0),
        (-28.0, -11.5),
        (-32.0, -12.0),
        (-36.0, -11.4),
    ]
    # Add concave front curve from bottom to top
    for (y, z) in front_arc:
        if -10.5 <= z <= 10.5:
            shoe_yz.append((y, z))
    shoe = extrude_yz(shoe_yz, 7.2, x_center=0.0)

    shape = safe_fuse([body, shoe])

    # Trigger pivot pin hole & top disconnector pocket slot
    pin_hole = make_cyl_x(-7.0, Y_TRIG, 20.0, 2.0, 14.0)
    disc_slot = Part.makeBox(4.4, 26.0, 10.0, V(-2.2, -36.0, 19.5))
    shape = safe_cut(shape, pin_hole)
    shape = safe_cut(shape, disc_slot)

    return try_fillet(shape, 0.5)


def _build_hammer():
    # Pivoted at (Y = -56, Z = +28), cocked/angled rearward (Y = -60 .. -12, Z = +22 .. +56)
    # with striker face oriented to swing up into the firing pin tail
    arm_yz = [
        (-60.0, 28.0),
        (-59.0, 32.5),
        (-53.0, 35.0),
        (-34.0, 46.5),
        (-24.0, 56.0),
        (-13.5, 56.0),
        (-12.0, 53.0),
        (-12.0, 46.5),
        (-17.5, 43.0),
        (-27.0, 37.5),
        (-42.0, 26.0),
        (-44.5, 22.0),
        (-54.0, 22.0),
        (-58.5, 24.0),
    ]
    arm = extrude_yz(arm_yz, 7.6, x_center=0.0)

    # Wider pivot boss at (-56, +28)
    boss = make_cyl_x(-6.0, -56.0, 28.0, 5.0, 12.0)

    shape = safe_fuse([arm, boss])

    # Hammer pivot pin through-hole & lightening hole in hammer neck
    pin_hole = make_cyl_x(-7.0, -56.0, 28.0, 2.0, 14.0)
    light_hole = make_cyl_x(-5.0, -33.0, 40.5, 2.2, 10.0)
    shape = safe_cut(shape, pin_hole)
    shape = safe_cut(shape, light_hole)

    return try_fillet(shape, 0.5)


def _build_buffer():
    # Rifle buffer weight seated behind bolt carrier:
    # dia 23 mm body (r=11.5), Y = +45 .. +175, rubber bumper tip at rear Y = +175 .. +195, Z = 72
    pts_yr = [
        (45.0, 0.0),
        (45.0, 11.0),
        (46.0, 11.5),
        (53.0, 11.5),
        (54.0, 8.6),
        (64.0, 8.6),
        (69.0, 11.2),
        # Main weighted cylinder with two subtle relief grooves
        (104.0, 11.2),
        (104.5, 10.2),
        (107.5, 10.2),
        (108.0, 11.2),
        (139.0, 11.2),
        (139.5, 10.2),
        (142.5, 10.2),
        (143.0, 11.2),
        (175.0, 11.2),
        # Rear rubber bumper tip (Y = +175 .. +195)
        (175.0, 9.2),
        (185.0, 9.2),
        (195.0, 5.6),
        (195.0, 0.0),
    ]
    shape = _revolve_bore(pts_yr)

    # Bumper retaining roll-pin hole
    pin_hole = make_cyl_x(-10.0, 179.0, Z_BORE, 1.3, 20.0)
    shape = safe_cut(shape, pin_hole)

    return try_fillet(shape, 0.3)


def _build_chamber_case():
    # 5.56x45mm bottleneck brass case:
    # dia 9.6 mm base (r=4.8) at Y = -143 tapering to dia 6.4 mm neck (r=3.2) at Y = -188, Z = 72
    pts_yr = [
        (-186.5, 0.0),
        (-186.5, 2.85),
        (-188.0, 2.85),
        (-188.0, 3.20),   # Case mouth (neck dia 6.4 mm)
        (-182.5, 3.20),   # Base of neck
        (-178.0, 4.50),   # Shoulder
        (-147.0, 4.80),   # Tapered case wall to base (dia 9.6 mm)
        (-146.0, 4.05),   # Extractor groove front bevel
        (-144.4, 4.05),   # Extractor groove floor
        (-144.0, 4.80),   # Rim bevel
        (-143.0, 4.80),   # Case head / rim
        (-143.0, 0.0),
    ]
    return _revolve_bore(pts_yr)


def _build_chamber_bullet():
    # Pointed Spitzer copper FMJ projectile: dia 5.7 mm (r=2.85), Y = -202 .. -187, Z = 72
    pts_yr = [(-202.0, 0.0)]
    steps = 8
    y_tip = -202.0
    y_ogive_end = -191.5
    r_tip = 0.22
    r_full = 2.85
    for i in range(steps + 1):
        t = i / float(steps)
        y = y_tip + (y_ogive_end - y_tip) * t
        r = r_tip + (r_full - r_tip) * math.sin(t * math.pi * 0.5)
        pts_yr.append((y, r))
    # Bearing surface & slight boat-tail base inside case neck
    pts_yr.append((-188.2, r_full))
    pts_yr.append((-187.0, 2.45))
    pts_yr.append((-187.0, 0.0))
    return _revolve_bore(pts_yr)


def build_parts():
    return [
        {
            "name": "BoltCarrier",
            "shape": _build_bolt_carrier(),
            "bone": "bolt",
            "slot": SLOT_BRIGHT_STEEL,
            "color": COL_BRIGHT_STEEL,
        },
        {
            "name": "FiringPin",
            "shape": _build_firing_pin(),
            "bone": "bolt",
            "slot": SLOT_COPPER,
            "color": COL_COPPER,
        },
        {
            "name": "ChargingHandle",
            "shape": _build_charging_handle(),
            "bone": "handle",
            "slot": SLOT_DARK_STEEL,
            "color": COL_DARK_STEEL,
        },
        {
            "name": "Trigger",
            "shape": _build_trigger(),
            "bone": "trigger",
            "slot": SLOT_DARK_STEEL,
            "color": COL_DARK_STEEL,
        },
        {
            "name": "Hammer",
            "shape": _build_hammer(),
            "bone": "hammer",
            "slot": SLOT_BRIGHT_STEEL,
            "color": COL_BRIGHT_STEEL,
        },
        {
            "name": "Buffer",
            "shape": _build_buffer(),
            "bone": "bolt",
            "slot": SLOT_BRIGHT_STEEL,
            "color": COL_BRIGHT_STEEL,
        },
        {
            "name": "ChamberCase",
            "shape": _build_chamber_case(),
            "bone": "round",
            "slot": SLOT_BRASS,
            "color": COL_BRASS,
        },
        {
            "name": "ChamberBullet",
            "shape": _build_chamber_bullet(),
            "bone": "round.bullet",
            "slot": SLOT_COPPER,
            "color": COL_COPPER,
        },
    ]
