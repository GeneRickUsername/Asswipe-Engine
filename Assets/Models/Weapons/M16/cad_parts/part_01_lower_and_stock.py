import math
import Part

from cad_common import (
    V,
    Z_BORE,
    Z_SPLIT,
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

# Material palette matching M16.yml
COL_REC_ALU = (0.16, 0.17, 0.19)    # slot 0: outer receiver aluminum
COL_STEEL_BLK = (0.08, 0.08, 0.09)  # slot 1: dark steel controls / barrel
COL_POLYMER = (0.05, 0.05, 0.06)    # slot 2: matte polymer furniture
COL_INT_STEEL = (0.45, 0.47, 0.52)  # slot 3: internal steel


def _rounded_rect_xy(cx, cy, hx, hy, r, z, steps_per_corner=4):
    """Return a closed Part.Wire for a rounded rectangle in an XY plane at height z."""
    r = min(r, hx * 0.95, hy * 0.95)
    pts = []
    corners = [
        (cx + hx - r, cy + hy - r, 0.0, 90.0),
        (cx - hx + r, cy + hy - r, 90.0, 180.0),
        (cx - hx + r, cy - hy + r, 180.0, 270.0),
        (cx + hx - r, cy - hy + r, 270.0, 360.0),
    ]
    for ccx, ccy, a0, a1 in corners:
        for i in range(steps_per_corner):
            a = math.radians(a0 + (a1 - a0) * (i / float(steps_per_corner)))
            pts.append(V(ccx + r * math.cos(a), ccy + r * math.sin(a), z))
    pts.append(pts[0])
    return Part.makePolygon(pts)


def _stadium_xz_wire(y_pos, z_bot, z_top, half_w_top, half_w_bot, steps=24):
    """Return a closed smooth rounded-stadium Part.Wire in an XZ plane at y_pos."""
    height = max(2.0, z_top - z_bot)
    r_top = min(half_w_top, height * 0.48)
    r_bot = min(half_w_bot, height * 0.48)
    cz_top = z_top - r_top
    cz_bot = z_bot + r_bot

    half_steps = steps // 2
    pts = []
    # Top semicircle: angle 0..180 deg (+X -> +Z -> -X)
    for i in range(half_steps + 1):
        a = math.pi * (i / float(half_steps))
        x = r_top * math.cos(a)
        z = cz_top + r_top * math.sin(a)
        pts.append(V(x, y_pos, z))
    # Bottom semicircle: angle 180..360 deg (-X -> -Z -> +X)
    for i in range(half_steps + 1):
        a = math.pi + math.pi * (i / float(half_steps))
        x = r_bot * math.cos(a)
        z = cz_bot + r_bot * math.sin(a)
        pts.append(V(x, y_pos, z))
    pts.append(pts[0])
    return Part.makePolygon(pts)


def _grip_section_wire(z_pos, y_front, y_back, half_w, steps=24):
    """Return a closed ergonomic oval/stadium wire in an XY plane at z_pos."""
    depth = max(4.0, y_back - y_front)
    r_front = min(half_w * 0.85, depth * 0.38)
    r_back = min(half_w, depth * 0.42)
    cy_front = y_front + r_front
    cy_back = y_back - r_back

    half_steps = steps // 2
    pts = []
    # Rear arc: angle -90..+90 deg around +Y (from -X -> +Y -> +X)
    for i in range(half_steps + 1):
        a = -math.pi * 0.5 + math.pi * (i / float(half_steps))
        x = r_back * math.sin(a)
        y = cy_back + r_back * math.cos(a)
        pts.append(V(x, y, z_pos))
    # Front arc: angle +90..+270 deg around -Y (from +X -> -Y -> -X)
    for i in range(half_steps + 1):
        a = math.pi * 0.5 + math.pi * (i / float(half_steps))
        x = r_front * math.sin(a)
        y = cy_front + r_front * math.cos(a)
        pts.append(V(x, y, z_pos))
    pts.append(pts[0])
    return Part.makePolygon(pts)


def _build_lower_receiver():
    # 1. Main lower receiver body: Y = -148..+45, Z = +12..+50, width = 32 mm
    main_pts = [
        (Y_FRONT_REC, 30.0),
        (Y_FRONT_REC + 4.0, 12.0),
        (Y_REAR_REC - 2.0, 12.0),
        (Y_REAR_REC, 15.0),
        (Y_REAR_REC, Z_SPLIT),
        (Y_FRONT_REC, Z_SPLIT),
    ]
    body = extrude_yz(main_pts, 32.0)

    # 2. Flared magwell housing: Y = -145..-72, width = 34 mm, extending down to Z = -8
    magwell_upper_pts = [
        (-145.0, -2.0),
        (-72.0, 2.0),
        (-72.0, Z_SPLIT),
        (-145.0, Z_SPLIT),
    ]
    magwell_upper = extrude_yz(magwell_upper_pts, 34.0)

    # Flared bottom magwell lip lofted from Z = +2 down to Z = -8
    w_top = _rounded_rect_xy(0.0, Y_MAG_CTR, 17.0, 36.5, 3.0, 2.0)
    w_mid = _rounded_rect_xy(0.0, Y_MAG_CTR, 17.2, 36.8, 3.0, -4.0)
    w_bot = _rounded_rect_xy(0.0, Y_MAG_CTR, 18.6, 38.2, 3.5, -8.0)
    magwell_flare = Part.makeLoft([w_top, w_mid, w_bot], True, True)

    # Subtle right-side (-X) mag-release fence ribs (iconic M16A2 detail)
    fence_pts = [
        (-102.0, 19.0),
        (-74.0, 19.0),
        (-74.0, 33.0),
        (-102.0, 33.0),
    ]
    mag_fence_outer = extrude_yz(fence_pts, 3.2, x_center=-17.6)
    mag_fence_cut = extrude_yz(
        [(-97.5, 21.5), (-78.5, 21.5), (-78.5, 30.5), (-97.5, 30.5)],
        6.0,
        x_center=-18.0,
    )
    mag_fence = safe_cut(mag_fence_outer, mag_fence_cut)

    # 3. Trigger guard loop: Y = -68..+6, Z = -16..+12, open finger hole at (Y=-30.5, Z=-1.0)
    tg_outer_pts = [
        (-68.0, 14.0),
        (-68.0, -10.0),
        (-62.0, -16.0),
        (1.0, -16.0),
        (6.0, -10.0),
        (6.0, 14.0),
    ]
    tg_outer = extrude_yz(tg_outer_pts, 14.0)

    # Rounded finger hole centered at (Y_TRIG = -30.5, Z = -1.0)
    hole_pts = (
        sample_arc(Y_TRIG - 22.0, -1.0, 9.5, 90.0, 270.0, steps=8)
        + sample_arc(Y_TRIG + 22.0, -1.0, 9.5, -90.0, 90.0, steps=8)
    )
    tg_hole = extrude_yz(hole_pts, 24.0)
    trigger_guard = safe_cut(tg_outer, tg_hole)

    # 4. Rear buffer-tube boss ring (OD 36 mm at Z_BORE=72, Y=+35..+50) & support tower
    buf_ring = make_cyl_y(0.0, 35.0, Z_BORE, 18.0, 15.0)
    tower_pts = [
        (33.0, 44.0),
        (48.0, 44.0),
        (48.0, Z_BORE),
        (35.0, Z_BORE),
    ]
    buf_tower = extrude_yz(tower_pts, 32.0)

    # 5. Front pivot lug & rear takedown lug bosses + FCG pin bosses
    front_pivot_boss = make_cyl_x(-17.0, -139.0, 44.0, 5.8, 34.0)
    front_pivot_pin = make_cyl_x(-17.8, -139.0, 44.0, 3.2, 35.6)

    rear_td_boss = make_cyl_x(-17.0, 35.0, 44.0, 5.8, 34.0)
    rear_td_pin = make_cyl_x(-17.8, 35.0, 44.0, 3.2, 35.6)

    hammer_pin_boss = make_cyl_x(-16.6, -44.0, 27.0, 2.4, 33.2)
    trigger_pin_boss = make_cyl_x(-16.6, -22.0, 20.0, 2.4, 33.2)

    lower = safe_fuse([
        body,
        magwell_upper,
        magwell_flare,
        mag_fence,
        trigger_guard,
        buf_ring,
        buf_tower,
        front_pivot_boss,
        front_pivot_pin,
        rear_td_boss,
        rear_td_pin,
        hammer_pin_boss,
        trigger_pin_boss,
    ])

    # 6. Hollow cutouts
    # 6a. Fire-control group pocket: 18 mm wide x 70 mm long (Y = -62..+8, Z = +17..+55)
    fcg_pocket = Part.makeBox(18.0, 70.0, 40.0, V(-9.0, -62.0, 17.0))

    # 6b. Trigger shoe pass-through slot in bottom of FCG pocket
    trig_slot = Part.makeBox(8.0, 24.0, 14.0, V(-4.0, Y_TRIG - 12.0, 8.0))

    # 6c. Hollow rectangular magwell: 24.5 mm wide x 62 mm long centered at Y_MAG_CTR = -109
    mag_cav = Part.makeBox(24.5, 62.0, 70.0, V(-12.25, Y_MAG_CTR - 31.0, -12.0))

    # Subtle flared entry bevel at bottom of magwell cavity
    mw_c1 = _rounded_rect_xy(0.0, Y_MAG_CTR, 12.25, 31.0, 1.2, -3.5)
    mw_c2 = _rounded_rect_xy(0.0, Y_MAG_CTR, 14.2, 33.0, 1.6, -9.5)
    mag_bevel_cut = Part.makeLoft([mw_c1, mw_c2], True, True)

    # 6d. Rear buffer-tube bore through boss ring (OD 28 mm -> R 14 mm)
    buf_bore = make_cyl_y(0.0, 31.0, Z_BORE, 14.0, 23.0)

    lower = safe_cut(lower, fcg_pocket)
    lower = safe_cut(lower, trig_slot)
    lower = safe_cut(lower, mag_cav)
    lower = safe_cut(lower, mag_bevel_cut)
    lower = safe_cut(lower, buf_bore)

    lower = try_fillet(lower, 0.8)
    return lower


def _build_pistol_grip():
    # Classic M16A1/A2 angled polymer pistol grip (~25 deg rearward slant)
    # From (Y = +12..+55, Z = +12) down to (Y = +52..+92, Z = -82), ~28 mm wide
    # Subtle A2 finger-groove ridge around Z = -18 and ergonomic backstrap swell
    slices = [
        (13.0, 13.0, 54.0, 13.2),   # slight overlap into receiver floor at Z=12
        (12.0, 12.0, 55.0, 13.6),   # top interface
        (2.0, 17.5, 56.5, 13.0),    # upper web pinch
        (-10.0, 22.5, 61.5, 13.8),  # upper finger rest
        (-18.0, 23.5, 65.0, 14.0),  # A2 finger-groove nub
        (-28.0, 29.0, 69.5, 14.2),  # middle finger recess
        (-44.0, 36.5, 76.5, 14.5),  # palm swell (29 mm)
        (-64.0, 45.0, 84.5, 14.0),  # lower grip
        (-80.0, 51.5, 91.2, 13.6),  # bottom flare
        (-82.0, 52.0, 92.0, 13.2),  # base edge
        (-84.0, 54.0, 90.0, 11.4),  # beveled base cap
    ]
    wires = [_grip_section_wire(z, yf, yb, hw) for (z, yf, yb, hw) in slices]
    grip = Part.makeLoft(wires, True, True)
    grip = try_fillet(grip, 0.8)
    return grip


def _build_buttstock():
    # Classic M16 fixed triangular/trapezoidal polymer buttstock:
    # Y = +48..+275, top comb straight along Z = +88,
    # bottom toe sloping smoothly from (Y=+48, Z=+54) to (Y=+275, Z=-32),
    # width 34 mm at front flaring to 42 mm at buttplate.
    y_start = 48.0
    y_body_end = 270.0
    y_end = 275.0

    y_stations = [48.0, 62.0, 95.0, 145.0, 200.0, 245.0, 270.0]
    wires = []
    for y in y_stations:
        t = (y - y_start) / (y_end - y_start)
        z_top = 88.0
        z_bot = 54.0 + t * (-32.0 - 54.0)
        half_w = (34.0 + t * (42.0 - 34.0)) * 0.5
        # Subtle cheek-to-toe taper on the lower half
        half_w_bot = half_w * (0.96 - 0.14 * t)
        wires.append(_stadium_xz_wire(y, z_bot, z_top, half_w, half_w_bot))

    stock_body = Part.makeLoft(wires, True, True)

    # Rubberized buttplate pad at Y = +270..+278
    t_bp0 = (270.0 - y_start) / (y_end - y_start)
    t_bp1 = 1.0
    z_bot_bp0 = 54.0 + t_bp0 * (-32.0 - 54.0)
    z_bot_bp1 = -32.0
    hw_bp0 = (34.0 + t_bp0 * 8.0) * 0.5 + 0.5
    hw_bp1 = 21.5
    bp_wires = [
        _stadium_xz_wire(270.0, z_bot_bp0 - 0.5, 88.5, hw_bp0, hw_bp0 * 0.84),
        _stadium_xz_wire(276.0, z_bot_bp1 - 0.5, 88.5, hw_bp1, hw_bp1 * 0.84),
        _stadium_xz_wire(278.0, z_bot_bp1 + 2.0, 86.2, hw_bp1 - 2.2, hw_bp1 * 0.84 - 2.2),
    ]
    buttplate = Part.makeLoft(bp_wires, True, True)

    # Bottom sling swivel mount & loop at Y = +240, Z = -28
    # Stock bottom at Y = 240 is Z ~= -18.7 mm
    swivel_base = Part.makeBox(12.0, 18.0, 10.0, V(-6.0, 231.0, -24.0))
    swivel_loop_outer = Part.makeBox(22.0, 10.0, 12.0, V(-11.0, 235.0, -34.0))
    swivel_loop_hole = Part.makeBox(14.0, 14.0, 6.0, V(-7.0, 233.0, -31.0))
    swivel_loop = safe_cut(swivel_loop_outer, swivel_loop_hole)
    swivel = safe_fuse([swivel_base, swivel_loop])

    stock = safe_fuse([stock_body, buttplate, swivel])

    # Hollow internal cylindrical cavity for the buffer tube along Z_BORE = 72.0
    # R = 15.5 mm gives 1.5 mm radial clearance around OD 28 mm BufferTube while
    # preserving clean manifold wall thickness under the Z = +88 top comb.
    buf_cavity = make_cyl_y(0.0, 44.0, Z_BORE, 15.5, 224.0)
    stock = safe_cut(stock, buf_cavity)

    stock = try_fillet(stock, 0.8)
    return stock


def _build_buffer_tube():
    # Cylindrical rifle receiver extension: OD 28 mm, ID 24 mm, Z_BORE = 72, Y = +45..+265
    outer = make_cyl_y(0.0, 45.0, Z_BORE, 14.0, 220.0)
    rear_boss = make_cyl_y(0.0, 265.0, Z_BORE, 6.5, 5.0)
    tube = safe_fuse([outer, rear_boss])

    # Hollow interior from Y = +44 to Y = +261 (leaving 4 mm solid rear end wall)
    inner = make_cyl_y(0.0, 44.0, Z_BORE, 12.0, 217.0)
    tube = safe_cut(tube, inner)
    tube = try_fillet(tube, 0.5)
    return tube


def _build_selector():
    # Left-side (+X) fire selector lever pivoted at (Y = +14, Z = +28)
    cy, cz = 14.0, 28.0
    # Cross-receiver barrel shaft (OD 9 mm)
    shaft = make_cyl_x(-17.0, cy, cz, 4.5, 34.5)
    # Right-side indicator cap
    right_cap = make_cyl_x(-17.8, cy, cz, 5.2, 2.0)
    # Left-side hub flange
    left_hub = make_cyl_x(16.0, cy, cz, 6.5, 5.0)

    # Beveled thumb pointer lever extending forward (-Y) from hub
    lever_pts = [
        (cy + 7.5, cz - 3.0),
        (cy + 7.5, cz + 3.0),
        (cy + 1.0, cz + 5.2),
        (cy - 17.0, cz + 2.2),
        (cy - 18.5, cz + 0.0),
        (cy - 17.0, cz - 2.2),
        (cy + 1.0, cz - 5.2),
    ]
    lever = extrude_yz(lever_pts, 5.2, x_center=19.2)

    # Raised thumb ridge on outer face of lever
    ridge_pts = [
        (cy + 4.0, cz - 1.8),
        (cy + 4.0, cz + 1.8),
        (cy - 14.0, cz + 1.2),
        (cy - 14.0, cz - 1.2),
    ]
    ridge = extrude_yz(ridge_pts, 1.8, x_center=22.2)

    sel = safe_fuse([shaft, right_cap, left_hub, lever, ridge])
    sel = try_fillet(sel, 0.6)
    return sel


def _build_bolt_catch():
    # Left-side (+X) ping-pong paddle bolt catch at (Y = -74, Z = +42)
    cy, cz = -74.0, 42.0

    # Pivot lug & neck
    pivot_ear = make_cyl_x(15.0, cy, cz, 3.2, 4.5)
    neck = Part.makeBox(3.5, 5.0, 14.0, V(16.2, cy - 2.5, cz - 6.0))

    # Upper ping-pong paddle (Y = -79.5..-68.5, Z = +44..+54)
    upper_paddle_pts = [
        (cy - 5.2, cz + 2.0),
        (cy + 5.2, cz + 2.0),
        (cy + 5.8, cz + 9.5),
        (cy + 3.5, cz + 12.0),
        (cy - 3.5, cz + 12.0),
        (cy - 5.8, cz + 9.5),
    ]
    upper_paddle = extrude_yz(upper_paddle_pts, 4.2, x_center=18.8)

    # Tactile horizontal ribs on upper paddle outer face
    ribs = []
    for dz in (4.5, 7.0, 9.5):
        ribs.append(Part.makeBox(1.2, 8.0, 1.1, V(20.5, cy - 4.0, cz + dz)))

    # Lower release pad
    lower_pad_pts = [
        (cy - 3.2, cz - 8.5),
        (cy + 3.2, cz - 8.5),
        (cy + 3.6, cz - 3.0),
        (cy - 3.6, cz - 3.0),
    ]
    lower_pad = extrude_yz(lower_pad_pts, 3.8, x_center=18.4)

    # Internal catch finger reaching into receiver toward BCG
    catch_finger = Part.makeBox(8.5, 5.0, 4.5, V(8.0, cy - 2.5, cz + 2.5))

    bc = safe_fuse([pivot_ear, neck, upper_paddle, lower_pad, catch_finger] + ribs)
    bc = try_fillet(bc, 0.4)
    return bc


def _build_mag_catch():
    # Right-side (-X) oval ribbed magazine release button at (Y = -88, Z = +26)
    # and left-side (+X) magazine catch bar
    cy, cz = -88.0, 26.0

    # Oval button profile in YZ plane (15 mm long x 9.5 mm tall)
    btn_pts = (
        sample_arc(cy - 2.8, cz, 4.6, 90.0, 270.0, steps=6)
        + sample_arc(cy + 2.8, cz, 4.6, -90.0, 90.0, steps=6)
    )
    button = extrude_yz(btn_pts, 5.5, x_center=-18.5)

    # Cut shallow vertical grip grooves on outer (-X) face of button
    for dy in (-4.0, -1.3, 1.3, 4.0):
        groove = Part.makeBox(1.2, 1.0, 10.0, V(-21.6, cy + dy - 0.5, cz - 5.0))
        button = safe_cut(button, groove)

    # Cross-shaft spanning receiver to left-side catch bar
    shaft = make_cyl_x(-18.5, cy, cz, 2.6, 36.0)

    # Left-side (+X) catch bar extending forward to engage magazine notch
    bar_pts = [
        (cy + 4.5, cz - 3.6),
        (cy + 4.5, cz + 3.6),
        (cy - 17.0, cz + 3.6),
        (cy - 17.0, cz - 3.6),
    ]
    left_bar = extrude_yz(bar_pts, 3.4, x_center=16.8)

    # Inward magazine latch tooth protruding slightly into magwell
    latch_tooth = Part.makeBox(4.5, 4.5, 5.5, V(11.8, cy - 16.0, cz - 2.75))

    mc = safe_fuse([button, shaft, left_bar, latch_tooth])
    mc = try_fillet(mc, 0.35)
    return mc


def build_parts():
    """Build and return the M16 lower receiver, furniture, buffer tube, and lower controls."""
    return [
        {
            "name": "LowerReceiver",
            "shape": _build_lower_receiver(),
            "bone": "frame",
            "slot": 0,
            "color": COL_REC_ALU,
        },
        {
            "name": "PistolGrip",
            "shape": _build_pistol_grip(),
            "bone": "frame",
            "slot": 2,
            "color": COL_POLYMER,
        },
        {
            "name": "Buttstock",
            "shape": _build_buttstock(),
            "bone": "frame",
            "slot": 2,
            "color": COL_POLYMER,
        },
        {
            "name": "BufferTube",
            "shape": _build_buffer_tube(),
            "bone": "frame",
            "slot": 3,
            "color": COL_INT_STEEL,
        },
        {
            "name": "Selector",
            "shape": _build_selector(),
            "bone": "selector",
            "slot": 1,
            "color": COL_STEEL_BLK,
        },
        {
            "name": "BoltCatch",
            "shape": _build_bolt_catch(),
            "bone": "bolt_catch",
            "slot": 1,
            "color": COL_STEEL_BLK,
        },
        {
            "name": "MagCatch",
            "shape": _build_mag_catch(),
            "bone": "mag_catch",
            "slot": 1,
            "color": COL_STEEL_BLK,
        },
    ]
