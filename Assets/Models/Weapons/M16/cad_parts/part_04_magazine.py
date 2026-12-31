import math
import FreeCAD as App
import Part

from cad_common import (
    V,
    Y_MAG_CTR,
    extrude_yz,
    extrude_xz,
    extrude_xy,
    make_cyl_x,
    make_cyl_y,
    make_cyl_z,
    try_fillet,
    safe_fuse,
    safe_cut,
)

# =====================================================================
# M16 30-ROUND CURVED STANAG 5.56x45mm MAGAZINE
# =====================================================================
# Material slots (matching M16.yml / M16Magazine.yml):
#   0 = aluminum magazine body       (0.18, 0.19, 0.21)
#   1 = dark steel floorplate        (0.08, 0.08, 0.09)
#   2 = polymer anti-tilt follower   (0.22, 0.55, 0.22)
#   4 = brass cartridge case         (0.78, 0.58, 0.22)
#   5 = copper Spitzer bullet        (0.66, 0.36, 0.18)

COL_MAG_BODY   = (0.18, 0.19, 0.21)
COL_FLOORPLATE = (0.08, 0.08, 0.09)
COL_FOLLOWER   = (0.22, 0.55, 0.22)
COL_BRASS      = (0.78, 0.58, 0.22)
COL_COPPER     = (0.66, 0.36, 0.18)

# Shared STANAG spine geometry (mm)
# Straight upper magwell section: Z = +54.0 down to Z = -8.0, centered at Y = -109.0
# Curved lower 30-rd section:     Z = -8.0 down to Z = -136.4, curving forward (-Y) by ~20.1 mm
Z_MAG_TOP      = 54.0
Z_CURVE_START  = -8.0
R_MAG_CURVE    = 420.0
ALPHA_MAX_DEG  = 17.8
ALPHA_MAX_RAD  = math.radians(ALPHA_MAX_DEG)

MAG_DEPTH      = 58.0   # Front-to-back chord (Y = -138 .. -80 in upper section)
MAG_BODY_W     = 21.4   # Flat wall-to-wall width (22.5 mm total across 0.55 mm side ribs)
MAG_RIB_PROUD  = 0.55   # Rib protrusion per side -> 22.5 mm total width
MAG_WALL_T     = 1.4    # Aluminum sheet wall thickness (inner width 18.6..19.7 -> see below)
MAG_INNER_W    = 19.7   # Clear width for 19.5 mm follower (0.85 mm wall on flats, 1.4 mm at ribs)
MAG_INNER_D    = 55.2   # Clear front-to-back cavity depth (1.4 mm front/rear walls)


def _spine_frame(alpha_rad):
    """Return (y_c, z_c, dy_ds, dz_ds) for the curved lower section at angle alpha_rad >= 0.
    Local +s points rearward (+Y at alpha=0).
    """
    ca = math.cos(alpha_rad)
    sa = math.sin(alpha_rad)
    y_c = Y_MAG_CTR - R_MAG_CURVE * (1.0 - ca)
    z_c = Z_CURVE_START - R_MAG_CURVE * sa
    return y_c, z_c, ca, -sa


def _section_wire(y_c, z_c, dy_ds, dz_ds, half_w, half_d, ch):
    """Build an 8-point chamfered-rectangle closed wire in the section plane."""
    ch = min(ch, half_w * 0.45, half_d * 0.45)
    local_pts = [
        (-half_w + ch, -half_d),
        ( half_w - ch, -half_d),
        ( half_w,      -half_d + ch),
        ( half_w,       half_d - ch),
        ( half_w - ch,  half_d),
        (-half_w + ch,  half_d),
        (-half_w,       half_d - ch),
        (-half_w,      -half_d + ch),
    ]
    vecs = [
        V(x, y_c + s * dy_ds, z_c + s * dz_ds)
        for (x, s) in local_pts
    ]
    vecs.append(vecs[0])
    return Part.makePolygon(vecs)


def _rib_wire(y_c, z_c, dy_ds, dz_ds, side_sign, x_inner, x_outer, s_front, s_rear, bevel=0.7):
    """Build a 4-point trapezoidal closed wire for a side stiffening rib."""
    x0 = side_sign * x_inner
    x1 = side_sign * x_outer
    # Keep consistent CCW ordering regardless of side_sign
    if side_sign > 0:
        local_pts = [
            (x0, s_front),
            (x1, s_front + bevel),
            (x1, s_rear - bevel),
            (x0, s_rear),
        ]
    else:
        local_pts = [
            (x0, s_rear),
            (x1, s_rear - bevel),
            (x1, s_front + bevel),
            (x0, s_front),
        ]
    vecs = [
        V(x, y_c + s * dy_ds, z_c + s * dz_ds)
        for (x, s) in local_pts
    ]
    vecs.append(vecs[0])
    return Part.makePolygon(vecs)


def _build_magazine_body():
    half_w = MAG_BODY_W * 0.5
    half_d = MAG_DEPTH * 0.5
    inner_hw = MAG_INNER_W * 0.5
    inner_hd = MAG_INNER_D * 0.5

    # 1. Lofted outer shell: straight upper section + curved lower section
    stations = [
        (Y_MAG_CTR, Z_MAG_TOP,     1.0, 0.0),
        (Y_MAG_CTR, 44.0,          1.0, 0.0),
        (Y_MAG_CTR, 18.0,          1.0, 0.0),
        (Y_MAG_CTR, Z_CURVE_START, 1.0, 0.0),
    ]
    n_curve = 10
    for i in range(1, n_curve + 1):
        a = ALPHA_MAX_RAD * (i / float(n_curve))
        stations.append(_spine_frame(a))

    outer_wires = [
        _section_wire(yc, zc, dy, dz, half_w, half_d, ch=2.0)
        for (yc, zc, dy, dz) in stations
    ]
    outer_solid = Part.makeLoft(outer_wires, True, True)

    # 2. Lofted inner hollow cavity (extended 3 mm past top and bottom for clean boolean cut)
    y_bot, z_bot, dy_bot, dz_bot = _spine_frame(ALPHA_MAX_RAD)
    # Spine downward unit vector at bottom is (-sin(alpha), -cos(alpha))
    ext = 3.0
    y_bot_ext = y_bot - ext * math.sin(ALPHA_MAX_RAD)
    z_bot_ext = z_bot - ext * math.cos(ALPHA_MAX_RAD)

    inner_stations = [(Y_MAG_CTR, Z_MAG_TOP + ext, 1.0, 0.0)] + stations + [
        (y_bot_ext, z_bot_ext, dy_bot, dz_bot)
    ]
    inner_wires = [
        _section_wire(yc, zc, dy, dz, inner_hw, inner_hd, ch=1.4)
        for (yc, zc, dy, dz) in inner_stations
    ]
    inner_solid = Part.makeLoft(inner_wires, True, True)

    body = safe_cut(outer_solid, inner_solid)

    # 3. Side stiffening ribs (2 iconic STANAG vertical ribs per side, following the curve)
    rib_stations = [
        (Y_MAG_CTR, 42.0,          1.0, 0.0),
        (Y_MAG_CTR, 18.0,          1.0, 0.0),
        (Y_MAG_CTR, Z_CURVE_START, 1.0, 0.0),
    ]
    for i in range(1, n_curve + 1):
        a = (ALPHA_MAX_RAD * 0.96) * (i / float(n_curve))
        rib_stations.append(_spine_frame(a))

    rib_specs = [
        (-21.5, -13.5),  # Front guide rib
        (  5.5,  21.5),  # Rear wide stiffening rib
    ]
    ribs = []
    x_in = half_w - 0.5            # Embed 0.5 mm into wall for clean manifold fusion
    x_out = half_w + MAG_RIB_PROUD # 11.25 mm -> 22.5 mm total width
    for side in (-1.0, 1.0):
        for (s_f, s_r) in rib_specs:
            rwires = [
                _rib_wire(yc, zc, dy, dz, side, x_in, x_out, s_f, s_r, bevel=0.8)
                for (yc, zc, dy, dz) in rib_stations
            ]
            ribs.append(Part.makeLoft(rwires, True, True))

    # Rear spine reinforcement strip along the back face
    rear_wires = []
    for (yc, zc, dy, dz) in rib_stations:
        pts_local = [
            (-2.0, half_d - 0.5),
            ( 2.0, half_d - 0.5),
            ( 1.4, half_d + 0.65),
            (-1.4, half_d + 0.65),
        ]
        vecs = [V(x, yc + s * dy, zc + s * dz) for (x, s) in pts_local]
        vecs.append(vecs[0])
        rear_wires.append(Part.makePolygon(vecs))
    ribs.append(Part.makeLoft(rear_wires, True, True))

    body = safe_fuse([body] + ribs)

    # 4. Over-insertion stop bead at the magwell transition (Z = -8.0) on front & rear faces
    stop_front = Part.makeBox(14.0, 1.4, 2.2, V(-7.0, Y_MAG_CTR - half_d - 0.7, Z_CURVE_START - 1.1))
    stop_rear = Part.makeBox(14.0, 1.4, 2.2, V(-7.0, Y_MAG_CTR + half_d - 0.7, Z_CURVE_START - 1.1))
    body = safe_fuse([body, stop_front, stop_rear])

    # 5. Top feed lips curving inward over the top 5.56 round (Z = +50.5 .. +54.6, Y = -114 .. -85)
    # Round is centered at X=0, Z=+49.0, r=4.80 mm (at Z=53.0, round x=2.65 mm; feed lips clear at x=±4.3 mm)
    lip_len = 29.0
    lip_y0 = -114.0
    for side in (-1.0, 1.0):
        # Cross-section in X-Z plane extruded along +Y
        if side > 0:
            pts_xz = [
                (half_w - 1.2, 50.5),
                (half_w,       50.5),
                (half_w,       53.6),
                ( 8.2,         54.6),
                ( 4.3,         54.4),
                ( 4.3,         53.1),
                ( 7.6,         53.1),
                (half_w - 1.2, 51.8),
            ]
        else:
            pts_xz = [
                (-half_w,       50.5),
                (-half_w + 1.2, 50.5),
                (-half_w + 1.2, 51.8),
                (-7.6,          53.1),
                (-4.3,          53.1),
                (-4.3,          54.4),
                (-8.2,          54.6),
                (-half_w,       53.6),
            ]
        lip = extrude_xz(pts_xz, lip_len, y_start=lip_y0)
        body = safe_fuse([body, lip])

    # 6. Front bullet-nose clearance cutout & rear bolt-strip cutout at top of mag
    front_notch = Part.makeBox(16.0, 14.0, 11.0, V(-8.0, Y_MAG_CTR - half_d - 2.0, 46.5))
    rear_notch = Part.makeBox(12.0, 8.0, 8.0, V(-6.0, Y_MAG_CTR + half_d - 5.0, 48.0))
    body = safe_cut(body, front_notch)
    body = safe_cut(body, rear_notch)

    # 7. Magazine catch slot on shooter's left (+X) side (Y = -113 .. -105, Z = +20 .. +27)
    catch_cut = Part.makeBox(2.5, 8.0, 6.5, V(half_w - 1.2, -113.0, 20.5))
    body = safe_cut(body, catch_cut)

    return body


def _build_floorplate():
    """Beveled bottom floorplate (24.5 mm wide x 62.0 mm long x 4.5 mm thick)
    aligned to the angled bottom of MagazineBody around Z = -138.
    """
    fp_w = 24.5
    fp_l = 62.0
    fp_t = 4.5
    hw = fp_w * 0.5
    hl = fp_l * 0.5

    # Build in local coordinates where Z=0 mates with the bottom of MagazineBody,
    # plate extends downward to Z = -fp_t, with a beveled lower perimeter.
    top_wire = _section_wire(0.0, 0.0, 1.0, 0.0, hw, hl, ch=2.2)
    mid_wire = _section_wire(0.0, -fp_t + 1.4, 1.0, 0.0, hw, hl, ch=2.2)
    bot_wire = _section_wire(0.0, -fp_t, 1.0, 0.0, hw - 1.4, hl - 1.4, ch=1.8)
    plate = Part.makeLoft([top_wire, mid_wire, bot_wire], True, True)

    # Retaining wrap-up rails on left, right, and front edges (slide-on STANAG flange look)
    rail_h = 2.0
    rail_t = 1.6
    left_rail  = Part.makeBox(rail_t, fp_l - 4.0, rail_h + 0.5, V( hw - rail_t, -hl + 2.0, -0.5))
    right_rail = Part.makeBox(rail_t, fp_l - 4.0, rail_h + 0.5, V(-hw,          -hl + 2.0, -0.5))
    front_rail = Part.makeBox(fp_w - 4.0, rail_t, rail_h + 0.5, V(-hw + 2.0,    -hl,       -0.5))
    plate = safe_fuse([plate, left_rail, right_rail, front_rail])

    # Small underside floorplate-lock detent hole
    detent = make_cyl_z(0.0, 0.0, -fp_t - 0.5, 2.4, 1.8)
    plate = safe_cut(plate, detent)

    plate = try_fillet(plate, 0.5)

    # Transform to the exact bottom frame of MagazineBody
    y_bot, z_bot, _, _ = _spine_frame(ALPHA_MAX_RAD)
    placement = App.Placement(
        V(0.0, y_bot, z_bot),
        App.Rotation(V(1, 0, 0), -ALPHA_MAX_DEG),
    )
    plate.Placement = placement
    return plate


def _build_follower():
    """Anti-tilt polymer follower seated near top of magazine:
    Z = +34 .. +44, Y = -134 .. -84 (50 mm long), 19.5 mm wide.
    """
    fw = 19.5
    hw = fw * 0.5
    y_front = -134.0
    y_rear = -84.0
    flen = y_rear - y_front

    # Main upper deck block (Z = +39.5 .. +43.0)
    deck = Part.makeBox(fw, flen, 3.5, V(-hw, y_front, 39.5))

    # Front and rear anti-tilt legs/skirts extending down to Z = +34.0
    front_leg = Part.makeBox(fw, 11.0, 6.0, V(-hw, y_front, 34.0))
    rear_leg  = Part.makeBox(fw, 12.0, 6.0, V(-hw, y_rear - 12.0, 34.0))

    # Side anti-tilt guide rails connecting front and rear legs (hollow center for spring)
    left_skirt  = Part.makeBox(2.2, flen, 5.8, V( hw - 2.2, y_front, 34.2))
    right_skirt = Part.makeBox(2.2, flen, 5.8, V(-hw,       y_front, 34.2))

    # Asymmetric double-stack dummy-round step on left (+X) side of top deck (up to Z = +44.0)
    step_pts_xz = [
        ( 1.5, 42.5),
        ( hw - 0.4, 42.5),
        ( hw - 0.4, 43.7),
        ( 7.5, 44.0),
        ( 2.8, 44.0),
        ( 1.5, 43.3),
    ]
    step_rail = extrude_xz(step_pts_xz, flen - 3.0, y_start=y_front + 1.5)

    # Rear bolt-catch engagement tab (pushes up bolt catch on empty mag)
    bc_tab = Part.makeBox(8.5, 5.5, 2.2, V(-4.25, y_rear - 5.5, 41.8))

    follower = safe_fuse([deck, front_leg, rear_leg, left_skirt, right_skirt, step_rail, bc_tab])

    # Chamfered nose clearance at front of follower and subtle cartridge cradle groove
    cradle_cut = make_cyl_y(-2.8, y_front - 1.0, 46.8, 4.4, flen + 2.0)
    follower = safe_cut(follower, cradle_cut)

    # Underside spring-centering boss (Z = +34.5 .. +39.8)
    spring_boss = make_cyl_z(0.0, Y_MAG_CTR, 35.0, 4.0, 4.8)
    follower = safe_fuse([follower, spring_boss])

    follower = try_fillet(follower, 0.5)
    return follower


def _revolve_profile_y(profile_ry, z_axis, x_axis=0.0):
    """Revolve a closed (radius, y) profile around a line parallel to Y at (x_axis, z_axis)."""
    pts = [V(x_axis + r, y, z_axis) for (r, y) in profile_ry]
    if (pts[0] - pts[-1]).Length > 1e-6:
        pts.append(pts[0])
    face = Part.Face(Part.makePolygon(pts))
    return face.revolve(V(x_axis, 0.0, z_axis), V(0.0, 1.0, 0.0), 360.0)


def _build_top_round():
    """Top 5.56x45mm NATO round (57.0 mm OAL) seated in the feed lips at Z = +49.0, Y = -138 .. -81.
    Returns (brass_case_shape, copper_bullet_shape).
    """
    z_round = 49.0
    y_base = -81.0   # Rear case head (+Y)
    # y_tip = -138.0 (-Y, 57.0 mm OAL)

    # 1. Brass bottleneck 5.56x45mm case (44.7 mm length: Y = -81.0 .. -125.7)
    case_profile = [
        (0.0,   y_base),          # Case head center
        (4.65,  y_base),          # Rim bevel start
        (4.80,  y_base - 0.20),   # Rim outer diameter (9.60 mm)
        (4.80,  y_base - 1.15),   # Rim front edge
        (4.15,  y_base - 1.45),   # Extractor groove rear
        (4.15,  y_base - 2.65),   # Extractor groove front
        (4.78,  y_base - 3.20),   # Case web / base (9.56 mm)
        (4.50,  y_base - 36.50),  # Shoulder base (tapered body)
        (3.22,  y_base - 39.80),  # Shoulder top (23 deg)
        (3.22,  y_base - 44.70),  # Case mouth (Y = -125.7)
        (2.82,  y_base - 44.70),  # Inner neck wall
        (2.82,  y_base - 40.50),  # Inner neck base
        (0.0,   y_base - 40.50),  # Close on centerline
    ]
    brass_case = _revolve_profile_y(case_profile, z_round)

    # 2. Copper Spitzer bullet (seated in neck from Y = -124.2 to tip at Y = -138.0)
    y_b_base = y_base - 43.2      # -124.2 (1.5 mm seated inside neck)
    y_ogive0 = y_base - 47.2      # -128.2 (end of cylindrical bearing surface)
    y_tip    = y_base - 57.0      # -138.0 (exact 57.0 mm OAL)
    r_bul    = 2.85               # 5.70 mm (.224 cal)

    bullet_profile = [
        (0.0,   y_b_base),
        (r_bul, y_b_base),
        (r_bul, y_ogive0),
    ]
    # Smooth tangent-ogive Spitzer curve to sharp tip
    n_ogive = 12
    ogive_len = y_ogive0 - y_tip  # +9.8 mm
    for i in range(1, n_ogive + 1):
        t = i / float(n_ogive)
        y_i = y_ogive0 - ogive_len * t
        # Parabolic/tangent ogive approximation: r = r_bul * (1 - t^1.75)
        r_i = max(0.0, r_bul * (1.0 - math.pow(t, 1.75)))
        if i == n_ogive:
            r_i = 0.0
        bullet_profile.append((r_i, y_i))

    copper_bullet = _revolve_profile_y(bullet_profile, z_round)
    return brass_case, copper_bullet


def build_parts():
    mag_body = _build_magazine_body()
    floorplate = _build_floorplate()
    follower = _build_follower()
    brass_case, copper_bullet = _build_top_round()

    return [
        {
            "name": "MagazineBody",
            "shape": mag_body,
            "bone": "magazine",
            "slot": 0,
            "color": COL_MAG_BODY,
        },
        {
            "name": "MagazineFloorplate",
            "shape": floorplate,
            "bone": "magazine",
            "slot": 1,
            "color": COL_FLOORPLATE,
        },
        {
            "name": "MagazineFollower",
            "shape": follower,
            "bone": "mag_follower",
            "slot": 2,
            "color": COL_FOLLOWER,
        },
        {
            "name": "MagRound",
            "shape": brass_case,
            "bone": "magazine.round",
            "slot": 4,
            "color": COL_BRASS,
        },
        {
            "name": "MagRoundBullet",
            "shape": copper_bullet,
            "bone": "magazine.round",
            "slot": 5,
            "color": COL_COPPER,
        },
    ]
