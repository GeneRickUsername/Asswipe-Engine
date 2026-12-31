import math
import FreeCAD as App
import Part

from cad_common import (
    IN,
    V,
    Y_X,
    Z_Y,
    Z_R,
    Y_REAR,
    PIN_SLIDE_STOP,
    PIN_MAG_CATCH,
    PIN_SEAR,
    PIN_HAMMER,
    PIN_SAFETY_LOCK,
    PIN_MSH,
    PIN_EJECTOR,
    GRIP_DEG,
    TAN_G,
    SIN_G,
    COS_G,
    y_front_strap,
    y_frame_back,
    extrude_yz,
    extrude_xz,
    make_cyl_x,
    make_cyl_y,
    sample_arc,
    try_fillet,
    safe_fuse,
)


def _safe_cut(base, tool):
    """Subtract tool from base with fallback so a single OCCT edge case never aborts."""
    if base is None or tool is None or tool.isNull():
        return base
    try:
        res = base.cut(tool)
        if res is not None and not res.isNull():
            return res
    except Exception:
        pass
    return base


def _y_msh_back(z):
    """Rear outer face of the mainspring housing rail cheeks at height Z."""
    return y_frame_back(z) + 13.50


def _build_dust_cover():
    """U-trough dust cover extending 2.66\" forward of Datum X (Y_X)."""
    y_front = Y_X - 2.66 * IN          # -109.064 mm
    y_back = -12.0                      # Overlap solidly into main receiver body
    r_outer = 0.3755 * IN              # 9.5377 mm (width 0.751" = 19.0754 mm)
    z_bot = Z_Y - 0.450 * IN           # 29.07 mm
    z_arc_c = z_bot + r_outer          # 38.6077 mm

    # XZ cross-section: flat top at Z_Y, vertical sides down to z_arc_c, semicircle bottom
    pts_xz = [(-r_outer, Z_Y), (r_outer, Z_Y)]
    # Arc from 0 deg (+X) through -90 deg (bottom) to -180 deg (-X)
    pts_xz.extend(sample_arc(0.0, z_arc_c, r_outer, 0.0, -180.0, steps=20))
    return extrude_xz(pts_xz, y_back - y_front, y_start=y_front)


def _build_top_slide_rails():
    """Top slide rail block (width 0.751\", top at Z_Y + 0.089\")."""
    w_rail = 0.751 * IN                # 19.0754 mm
    z_top = Z_Y + 0.089 * IN           # 42.7606 mm
    z_bot = Z_Y - 0.20 * IN            # Overlap cleanly into upper frame body
    y_front = Y_X - 1.16 * IN          # -70.964 mm
    y_back = Y_REAR                    # +44.0472 mm

    pts_yz = [
        (y_front, z_bot),
        (y_back, z_bot),
        (y_back, z_top),
        (y_front, z_top),
    ]
    return extrude_yz(pts_yz, w_rail)


def _build_main_body_and_grip():
    """Main receiver body, 17.5 deg grip frame with 8.4 deg heel, and swept rear tang."""
    w_grip = 0.762 * IN                # 19.3548 mm
    z_toe = -57.50
    y_toe = y_front_strap(z_toe)       # +7.413 mm
    tan_heel = math.tan(math.radians(8.4))

    # Intersect heel line z = z_toe + (y - y_toe)*tan_heel with y = _y_msh_back(z)
    # _y_msh_back(z) = 40.0 + (12.0 - z)*TAN_G
    c_msh = 40.0 + 12.0 * TAN_G
    y_heel = (c_msh - TAN_G * (z_toe - y_toe * tan_heel)) / (1.0 + TAN_G * tan_heel)
    z_heel = z_toe + (y_heel - y_toe) * tan_heel

    # Rear tang geometry: tip at (Y = +59.5, Z = 32.0) with R 0.27" (6.858 mm)
    r_tang_tip = 0.27 * IN             # 6.858 mm
    y_tip_c = 59.5 - r_tang_tip        # 52.642 mm
    z_tip_c = 32.0

    # Underside concave curve (R 0.75" = 19.05 mm) blending tang tip into MSH rear line
    r_tang_under = 0.75 * IN           # 19.05 mm
    y_under_c = 59.5
    z_under_c = 6.5

    pts_yz = [
        (-45.0, Z_Y),
        (Y_REAR, Z_Y),
        (Y_REAR, z_tip_c + r_tang_tip),
    ]
    # Tang tip arc from top (+90 deg) around rear (0 deg) to underside (-70 deg)
    pts_yz.extend(sample_arc(y_tip_c, z_tip_c, r_tang_tip, 90.0, -72.0, steps=16))
    # Concave underside sweep from tang tip down to rear MSH rail edge (~Z=9.8)
    pts_yz.extend(sample_arc(y_under_c, z_under_c, r_tang_under, 112.0, 170.0, steps=14))
    # Rear MSH line down to heel, heel forward to front toe, front strap up to trigger root
    pts_yz.extend([
        (y_heel, z_heel),
        (y_toe, z_toe),
        (y_front_strap(14.0), 14.0),
        (y_front_strap(24.0), 24.0),
        (-24.0, 29.07),
        (-45.0, 29.07),
    ])
    return extrude_yz(pts_yz, w_grip)


def _build_front_strap_round_cutter():
    """Slanted cutter that rounds the grip front strap to true R 0.41\" (10.414 mm)."""
    r_front = 0.41 * IN                # 10.414 mm
    half_w = 0.5 * 0.762 * IN          # 9.6774 mm
    z_top = 13.5
    z_bot = -62.0
    dz = z_top - z_bot                 # 75.5 mm

    y_f = y_front_strap(z_top)
    y_c = y_f + r_front
    # Half-angle spanned by the frame width on the R 0.41" circle
    half_ang = math.degrees(math.asin(min(0.999, half_w / r_front)))
    # Arc on the -Y side of the circle: angles from -(90 - half_ang) to -(90 + half_ang)
    # Wait: in XY plane, -Y is angle -90 deg.
    arc_pts = sample_arc(0.0, y_c, r_front, -90.0 - half_ang, -90.0 + half_ang, steps=18)

    # Build a closed XY mask outside the arc on the -Y side so subtracting it rounds the front strap
    x_pad = half_w + 5.0
    y_pad = y_f - 6.0
    poly_xy = [(-x_pad, arc_pts[0][1])]
    poly_xy.extend(arc_pts)
    poly_xy.extend([
        (x_pad, arc_pts[-1][1]),
        (x_pad, y_pad),
        (-x_pad, y_pad),
    ])

    vecs = [V(x, y, z_top) for (x, y) in poly_xy]
    vecs.append(vecs[0])
    face = Part.Face(Part.makePolygon(vecs))
    # Extrude downward along the exact 17.5 deg grip slant vector
    return face.extrude(V(0.0, dz * TAN_G, -dz))


def _build_trigger_guard_outer():
    """Solid continuous trigger guard loop fused cleanly to dust cover & front strap."""
    w_tg = 0.367 * IN                  # 9.3218 mm
    z_dust_bot = Z_Y - 0.450 * IN      # 29.07 mm

    r_out = 0.59 * IN                  # 14.986 mm
    r_neck = 0.44 * IN                 # 11.176 mm
    y_tg_c = -36.0
    z_tg_c = 17.3

    # Concave R 0.44" neck center tangent to dust cover bottom (z_dust_bot) and outer R 0.59" arc
    z_neck_c = z_dust_bot - r_neck     # 17.894 mm
    dy_centers = math.sqrt(max(1.0, (r_out + r_neck) ** 2 - (z_neck_c - z_tg_c) ** 2))
    y_neck_c = y_tg_c - dy_centers     # -62.155 mm
    # Angle from neck center to tangency point
    ang_neck_tan = math.degrees(math.atan2(z_tg_c - z_neck_c, y_tg_c - y_neck_c))
    # Angle from tg center to tangency point
    ang_tg_tan = ang_neck_tan + 180.0

    pts_yz = [
        (y_neck_c, z_dust_bot + 3.0),  # Overlap up into dust cover
    ]
    # Concave neck sweep from dust cover bottom (90 deg) down to tangency point
    pts_yz.extend(sample_arc(y_neck_c, z_neck_c, r_neck, 90.0, ang_neck_tan, steps=14))
    # Convex front-bottom trigger guard arc down to bottom (270 deg); skip duplicate tangency pt
    pts_yz.extend(sample_arc(y_tg_c, z_tg_c, r_out, ang_tg_tan, 270.0, steps=16)[1:])
    # Straight bottom rearward into grip frame (overlap to Y = -4.0 for clean fuse)
    z_tg_bot = z_tg_c - r_out          # 2.314 mm
    pts_yz.extend([
        (-4.0, z_tg_bot),
        (-4.0, z_dust_bot + 3.0),
    ])
    return extrude_yz(pts_yz, w_tg)


def _build_trigger_guard_inner_cutter():
    """Inner trigger guard opening (R 0.462\"), cut AFTER fusing trigger guard to frame."""
    r_in = 0.462 * IN                  # 11.7348 mm
    y_tg_c = -36.0
    z_tg_c = 17.3
    z_in_bot = z_tg_c - r_in           # 5.565 mm
    z_in_top = 28.6                    # Leaves clean wall below barrel bed

    r_rear_corner = 3.2
    pts_yz = []
    # Front inner arc from top (90 deg) around front (180 deg) to bottom (270 deg)
    pts_yz.extend(sample_arc(y_tg_c, z_tg_c, r_in, 90.0, 270.0, steps=20))
    # Rear-bottom corner rounding before grip front strap
    pts_yz.extend(sample_arc(-18.2, z_in_bot + r_rear_corner, r_rear_corner, 270.0, 350.0, steps=8))
    # Slanted rear edge parallel to front strap up to rear-top corner
    pts_yz.extend(sample_arc(-22.2, z_in_top - r_rear_corner, r_rear_corner, 10.0, 90.0, steps=8))
    return extrude_yz(pts_yz, 28.0)


def _build_finger_relief_cutters():
    """M1911A1 half-moon finger-relief scallops on both sides behind the trigger guard."""
    half_w = 0.5 * 0.762 * IN          # 9.6774 mm
    r_sph = 11.0
    depth = 1.8
    y_c = -16.2
    z_c = 17.5
    s_left = Part.makeSphere(r_sph, V(+(half_w + r_sph - depth), y_c, z_c))
    s_right = Part.makeSphere(r_sph, V(-(half_w + r_sph - depth), y_c, z_c))
    return [s_left, s_right]


def _build_rail_undercut_cutters():
    """Side slide rail undercut grooves (0.119\" tall, inset to 0.628\" width)."""
    w_inset = 0.628 * IN               # 15.9512 mm
    h_groove = 0.119 * IN              # 3.0226 mm
    y_front = Y_X - 1.16 * IN          # -70.964 mm
    y_back = Y_REAR + 2.0              # Extend past rear face
    z_bot = Z_Y - h_groove             # 37.4774 mm
    z_top = Z_Y                        # 40.50 mm

    cutters = []
    for sign in (-1.0, 1.0):
        x_in = sign * (w_inset * 0.5)
        x_out = sign * 15.0
        x_min, x_max = min(x_in, x_out), max(x_in, x_out)
        box = Part.makeBox(
            x_max - x_min,
            y_back - y_front,
            z_top - z_bot,
            V(x_min, y_front, z_bot),
        )
        cutters.append(box)
    return cutters


def _build_barrel_bed_and_feed_ramp_cutters():
    """Dust cover recoil spring tunnel (R 0.250\"), top channel (0.56\" wide), and 32 deg feed ramp."""
    y_dust_front = Y_X - 2.66 * IN - 2.0
    y_bed_end = -36.5
    r_bed = 0.250 * IN                 # 6.35 mm
    w_chan = 0.56 * IN                 # 14.224 mm
    z_top_cut = Z_Y + 0.089 * IN + 4.0

    # 1. Recoil spring tunnel along dust cover centered at Z_R
    tunnel = make_cyl_y(0.0, y_dust_front, Z_R, r_bed, y_bed_end - y_dust_front)

    # 2. Top open channel along dust cover above recoil spring tunnel
    pts_dust_chan = [
        (y_dust_front, Z_R),
        (y_bed_end, Z_R),
        (y_bed_end, z_top_cut),
        (y_dust_front, z_top_cut),
    ]
    dust_chan = extrude_yz(pts_dust_chan, w_chan)

    # 3. Upper receiver barrel seat / slide clearance channel behind abutment to magwell
    pts_mid_chan = [
        (y_bed_end - 1.0, 34.0),
        (16.0, 34.0),
        (16.0, z_top_cut),
        (y_bed_end - 1.0, z_top_cut),
    ]
    mid_chan = extrude_yz(pts_mid_chan, w_chan)

    # 4. Angled feed ramp (32 deg to Datum Y / vertical plane) at front of magwell
    # Slopes forward (-Y) as Z rises from magwell front up to barrel bed
    w_ramp = 0.45 * IN                 # 11.43 mm
    z_r0 = 25.5
    z_r1 = Z_Y + 1.5
    y_r0 = y_front_strap(z_r0) + 3.4   # Meets front wall of magwell
    y_r1 = y_r0 - (z_r1 - z_r0) * math.tan(math.radians(32.0))
    pts_ramp = [
        (y_r0, z_r0),
        (y_r0 + 8.0, z_r0),
        (y_r0 + 8.0, z_r1),
        (y_r1, z_r1),
    ]
    feed_ramp = extrude_yz(pts_ramp, w_ramp)

    return [tunnel, dust_chan, mid_chan, feed_ramp]


def _build_magwell_cutter():
    """Hollow 17.5 deg magwell (0.567\" wide x 1.35\" deep)."""
    w_mag = 0.567 * IN                 # 14.4018 mm
    d_mag = 1.35 * IN                  # 34.29 mm
    front_wall = 3.2                   # Solid front strap thickness

    z_bot = -63.0
    z_top = Z_Y + 0.089 * IN + 3.0
    pts_yz = [
        (y_front_strap(z_bot) + front_wall, z_bot),
        (y_front_strap(z_bot) + front_wall + d_mag, z_bot),
        (y_front_strap(z_top) + front_wall + d_mag, z_top),
        (y_front_strap(z_top) + front_wall, z_top),
    ]
    return extrude_yz(pts_yz, w_mag)


def _build_grip_lightening_window_cutter():
    """Blueprint 4X R 0.25\" side-frame grip lightening window through both sides."""
    r_win = 0.25 * IN                  # 6.35 mm
    z_top = 10.0
    z_bot = -40.0
    y_off_front = 10.5
    y_off_rear = 30.5

    # Corner arc centers inset from the 4 edges of the slanted parallelogram
    # Perpendicular inset along Y for a 17.5 deg slanted edge is r / cos(17.5 deg)
    dy_in = r_win / COS_G
    z_c_top = z_top - r_win
    z_c_bot = z_bot + r_win

    # Top-front, top-rear, bottom-rear, bottom-front centers
    c_tf = (y_front_strap(z_c_top) + y_off_front + dy_in, z_c_top)
    c_tr = (y_front_strap(z_c_top) + y_off_rear - dy_in, z_c_top)
    c_br = (y_front_strap(z_c_bot) + y_off_rear - dy_in, z_c_bot)
    c_bf = (y_front_strap(z_c_bot) + y_off_front + dy_in, z_c_bot)

    pts_yz = []
    # Front-top arc: from slanted front normal (180 + GRIP_DEG) to top (90 deg)
    pts_yz.extend(sample_arc(c_tf[0], c_tf[1], r_win, 180.0 + GRIP_DEG, 90.0, steps=8))
    # Rear-top arc: from top (90 deg) to slanted rear normal (GRIP_DEG)
    pts_yz.extend(sample_arc(c_tr[0], c_tr[1], r_win, 90.0, GRIP_DEG, steps=8))
    # Rear-bottom arc: from slanted rear normal (GRIP_DEG) to bottom (-90 deg)
    pts_yz.extend(sample_arc(c_br[0], c_br[1], r_win, GRIP_DEG, -90.0, steps=8))
    # Front-bottom arc: from bottom (-90 deg) to slanted front normal (-180 + GRIP_DEG)
    pts_yz.extend(sample_arc(c_bf[0], c_bf[1], r_win, -90.0, -180.0 + GRIP_DEG, steps=8))

    return extrude_yz(pts_yz, 26.0)


def _build_trigger_track_cutters():
    """Trigger shoe slot & internal trigger bow track (0.623\" wide x 0.26\" tall)."""
    # 1. Trigger shoe slot through front strap into trigger guard
    w_shoe = 0.255 * IN                # 6.477 mm
    pts_shoe = [
        (-22.0, 9.2),
        (-9.0, 9.2),
        (-9.0, 28.4),
        (-22.0, 28.4),
    ]
    shoe_slot = extrude_yz(pts_shoe, w_shoe)

    # 2. Internal trigger bow track passing around magwell
    w_bow = 0.623 * IN                 # 15.8242 mm
    h_bow = 0.26 * IN                  # 6.604 mm
    z_bow_c = 20.8
    pts_bow = [
        (-18.5, z_bow_c - h_bow * 0.5),
        (27.0, z_bow_c - h_bow * 0.5),
        (27.0, z_bow_c + h_bow * 0.5),
        (-18.5, z_bow_c + h_bow * 0.5),
    ]
    bow_track = extrude_yz(pts_bow, w_bow)

    return [shoe_slot, bow_track]


def _build_rear_pocket_and_msh_dovetail_cutters():
    """Rear hammer/grip-safety pocket (0.365\" wide) and MSH rear dovetail rails."""
    w_pocket = 0.365 * IN              # 9.271 mm
    z_top_cut = Z_Y + 0.089 * IN + 4.0

    # Rear hammer, sear & grip-safety pocket open out top and rear tang
    pts_pocket = [
        (12.0, 14.0),
        (63.0, 14.0),
        (63.0, z_top_cut),
        (12.0, z_top_cut),
    ]
    pocket = extrude_yz(pts_pocket, w_pocket)

    # Mainspring housing (MSH) rear channel + dovetail rail grooves slanted at 17.5 deg
    z_msh_top = 16.5
    z_msh_bot = -59.0
    dz = z_msh_top - z_msh_bot
    y_seat = y_frame_back(z_msh_top)

    half_chan = 0.5 * 0.500 * IN       # 6.35 mm (main MSH slot width 0.500")
    half_dt = 0.5 * 0.580 * IN         # 7.366 mm (dovetail wider groove)
    y_dt_front = y_seat
    y_dt_mid = y_seat + 3.0
    y_dt_back = y_seat + 4.8
    y_rear_out = y_seat + 22.0

    poly_xy = [
        (-half_dt, y_dt_front),
        (half_dt, y_dt_front),
        (half_dt, y_dt_mid),
        (half_chan, y_dt_back),
        (half_chan, y_rear_out),
        (-half_chan, y_rear_out),
        (-half_chan, y_dt_back),
        (-half_dt, y_dt_mid),
    ]
    vecs = [V(x, y, z_msh_top) for (x, y) in poly_xy]
    vecs.append(vecs[0])
    msh_face = Part.Face(Part.makePolygon(vecs))
    msh_cut = msh_face.extrude(V(0.0, dz * TAN_G, -dz))

    return [pocket, msh_cut]


def _build_pin_and_bushing_hole_cutters():
    """Exact Rio Benson 6535359 cross-pin holes, grip bushings, and plunger tube holes."""
    cutters = []
    x_thru = -15.0
    l_thru = 30.0

    # Primary cross-pin through-holes
    pins = [
        (PIN_SLIDE_STOP,  0.201  * IN * 0.5),
        (PIN_MAG_CATCH,   0.313  * IN * 0.5),
        (PIN_SEAR,        0.110  * IN * 0.5),
        (PIN_HAMMER,      0.1575 * IN * 0.5),
        (PIN_SAFETY_LOCK, 0.1558 * IN * 0.5),
        (PIN_MSH,         0.157  * IN * 0.5),
        (PIN_EJECTOR,     0.0625 * IN * 0.5),
    ]
    for (py, pz), r in pins:
        cutters.append(make_cyl_x(x_thru, py, pz, r, l_thru))

    # Mag catch circular lock slot on -X (right) side wall
    mc_y, mc_z = PIN_MAG_CATCH
    cutters.append(make_cyl_x(-15.0, mc_y - 2.8, mc_z, 0.140 * IN * 0.5, 10.5))

    # 4x Grip bushing holes (Ø 0.236", 2 per side spaced 3.074" along 17.5 deg grip slant)
    r_bush = 0.236 * IN * 0.5          # 2.9972 mm
    bush_spacing = 3.074 * IN          # 78.0796 mm
    z_bush_hi = 26.50
    y_bush_hi = y_front_strap(z_bush_hi) + 27.50
    y_bush_lo = y_bush_hi + bush_spacing * SIN_G
    z_bush_lo = z_bush_hi - bush_spacing * COS_G

    cutters.append(make_cyl_x(x_thru, y_bush_hi, z_bush_hi, r_bush, l_thru))
    cutters.append(make_cyl_x(x_thru, y_bush_lo, z_bush_lo, r_bush, l_thru))

    # 2x Plunger tube staking holes on +X (left) side (Ø 0.0988", spaced 0.8016" at Z_Y - 0.39")
    r_pt = 0.0988 * IN * 0.5           # 1.25476 mm
    z_pt = Z_Y - 0.39 * IN             # 30.594 mm
    y_pt_front = -1.50
    y_pt_rear = y_pt_front + 0.8016 * IN   # +18.8606 mm (clears PIN_SEAR at 24.59)
    cutters.append(make_cyl_x(5.0, y_pt_front, z_pt, r_pt, 10.0))
    cutters.append(make_cyl_x(5.0, y_pt_rear, z_pt, r_pt, 10.0))

    return cutters


def build_receiver():
    """Build BOM Item 1: M1911-A1 Receiver (Part No. 6535359)."""
    dust_cover = _build_dust_cover()
    top_rails = _build_top_slide_rails()
    body_grip = _build_main_body_and_grip()
    tg_outer = _build_trigger_guard_outer()

    # Round the grip front strap BEFORE fusing trigger guard so it never clips the trigger guard bar
    body_grip = _safe_cut(body_grip, _build_front_strap_round_cutter())

    # Fuse all primary external solids cleanly
    shape = safe_fuse([dust_cover, top_rails, body_grip, tg_outer])

    # Cut trigger guard inner opening AFTER fusing trigger guard to frame
    shape = _safe_cut(shape, _build_trigger_guard_inner_cutter())

    # Cut M1911A1 finger-relief half-moon scallops on both sides
    for scallop in _build_finger_relief_cutters():
        shape = _safe_cut(shape, scallop)

    # Cut side slide rail undercut grooves
    for groove in _build_rail_undercut_cutters():
        shape = _safe_cut(shape, groove)

    # Cut barrel bed / recoil spring tunnel, top channel, and 32 deg feed ramp
    for c in _build_barrel_bed_and_feed_ramp_cutters():
        shape = _safe_cut(shape, c)

    # Cut hollow 17.5 deg magwell
    shape = _safe_cut(shape, _build_magwell_cutter())

    # Cut 4X R 0.25" side-frame grip lightening window
    shape = _safe_cut(shape, _build_grip_lightening_window_cutter())

    # Cut trigger shoe slot & internal trigger bow track
    for c in _build_trigger_track_cutters():
        shape = _safe_cut(shape, c)

    # Cut rear hammer/grip-safety pocket and MSH rear dovetail channel
    for c in _build_rear_pocket_and_msh_dovetail_cutters():
        shape = _safe_cut(shape, c)

    # Cut all blueprint cross-pin, grip bushing, and plunger tube staking holes
    for hole in _build_pin_and_bushing_hole_cutters():
        shape = _safe_cut(shape, hole)

    # Optional light edge break on dust cover front perimeter if OCCT permits
    front_edges = [
        e for e in shape.Edges
        if abs(e.CenterOfMass.y - (Y_X - 2.66 * IN)) < 0.2
    ]
    if front_edges:
        shape = try_fillet(shape, 0.4, front_edges)

    return shape


def build_parts():
    shape = build_receiver()
    return [
        {
            "name": "Frame",
            "part_no": "6535359",
            "bom_item": 1,
            "shape": shape,
            "bone": "frame",
            "slot": 0,
            "color": (0.24, 0.25, 0.28),
        }
    ]
