import math
import FreeCAD as App
import Part

from cad_common import (
    IN, V,
    Y_X, Z_Y, Z_B, Z_R, Y_REAR,
    extrude_yz, extrude_xz, extrude_xy,
    make_cyl_x, make_cyl_y, make_cyl_z,
    make_cone_y, sample_arc, make_helix_spring,
    try_fillet, try_chamfer, safe_fuse,
)

# =====================================================================
# M1911-A1 REDUX — BOM ITEMS 24–30: SLIDE & SIGHTS
# Rio Benson M1911-A1 REDUX (Pages 8, 9, 14, 15, 36, 37, 54, 55)
# =====================================================================

SLIDE_OAL       = 7.80 * IN                      # 198.12 mm
Y_FRONT         = Y_REAR - SLIDE_OAL             # -154.07 mm (muzzle face)
Y_NOSE_STEP     = -109.50                        # Dust cover meet step
Y_BREECH        = Y_REAR - 2.266 * IN            # -13.51 mm (breech face)

SLIDE_W         = 0.916 * IN                     # 23.27 mm
SLIDE_HALF_W    = SLIDE_W * 0.5                  # 11.633 mm
SLIDE_R_TOP     = 0.490 * IN                     # 12.446 mm
Z_ARCH_C        = Z_Y + 0.720 * IN               # 58.788 mm
Z_TOP           = Z_ARCH_C + SLIDE_R_TOP         # 71.234 mm

X_EXTRACTOR     = -0.309 * IN                    # -7.849 mm (shooter's right)
Y_FRONT_SIGHT   = Y_FRONT + 0.45 * IN            # -142.64 mm
Y_REAR_SIGHT    = Y_REAR - 0.50 * IN             # +31.35 mm
Z_DOVETAIL_BOT  = 69.30                          # Bottom of 60-deg rear dovetail


def _safe_cut(base, tool):
    if base is None or tool is None or tool.isNull():
        return base
    try:
        res = base.cut(tool)
        if not res.isNull() and res.Volume > 1e-3:
            return res
    except Exception:
        pass
    return base


def _build_slide():
    """BOM Item 24: Slide (Part No. 7790314)."""
    # 1. Main slab-sided + rounded-arch slide extrusion
    dz_shoulder = math.sqrt(max(SLIDE_R_TOP ** 2 - SLIDE_HALF_W ** 2, 0.0))
    theta_deg = math.degrees(math.acos(SLIDE_HALF_W / SLIDE_R_TOP))  # ~20.82 deg

    arch_pts = sample_arc(0.0, Z_ARCH_C, SLIDE_R_TOP, theta_deg, 180.0 - theta_deg, steps=28)
    profile_xz = [(-SLIDE_HALF_W, Z_Y), (SLIDE_HALF_W, Z_Y)] + arch_pts
    slide = extrude_xz(profile_xz, SLIDE_OAL, y_start=Y_FRONT)

    # 2. Lower front recoil-spring tunnel housing (Y_FRONT .. Y_NOSE_STEP)
    tunnel_len = Y_NOSE_STEP - Y_FRONT
    r_tunnel_out = 0.320 * IN  # 8.128 mm -> bottom at Z = 28.84 mm
    tunnel_cyl = make_cyl_y(0.0, Y_FRONT, Z_R, r_tunnel_out, tunnel_len)
    tunnel_web = Part.makeBox(
        2.0 * r_tunnel_out, tunnel_len, (Z_Y + 2.0) - Z_R,
        V(-r_tunnel_out, Y_FRONT, Z_R)
    )
    slide = safe_fuse([slide, tunnel_cyl, tunnel_web])

    # 3. Classic 1911 front stirrup / ball cuts on both lower front sides
    stirrup_len = 1.65 * IN  # 41.91 mm
    r_ball = 10.0
    cut_depth = 2.15
    z_ball = Z_Y - 1.5
    y_ball_end = Y_FRONT + stirrup_len - r_ball * 0.75
    for sign in (-1.0, 1.0):
        cx = sign * (SLIDE_HALF_W + r_ball - cut_depth)
        c_cyl = make_cyl_y(cx, Y_FRONT - 1.0, z_ball, r_ball, (y_ball_end - (Y_FRONT - 1.0)))
        c_sph = Part.makeSphere(r_ball, V(cx, y_ball_end, z_ball))
        slide = _safe_cut(slide, safe_fuse([c_cyl, c_sph]))

    # 4. Hollow interior: Barrel bore tunnel (Ø 0.699" from Y_FRONT to breech face)
    r_bore = 0.699 * IN * 0.5  # 8.877 mm
    bore_len = (Y_BREECH - Y_FRONT) + 1.0
    bore_cyl = make_cyl_y(0.0, Y_FRONT - 1.0, Z_B, r_bore, bore_len)
    slide = _safe_cut(slide, bore_cyl)

    # 5. Recoil spring plug tunnel (Ø 0.499", 1.56" deep) + rear guide clearance
    r_plug = 0.499 * IN * 0.5  # 6.337 mm
    plug_depth = 1.56 * IN     # 39.624 mm
    plug_cyl = make_cyl_y(0.0, Y_FRONT - 1.0, Z_R, r_plug, plug_depth + 1.0)
    slide = _safe_cut(slide, plug_cyl)
    # Through-bore for recoil spring behind plug seat through nose step
    r_spring_pass = 0.430 * IN * 0.5
    spring_pass = make_cyl_y(
        0.0, Y_FRONT + plug_depth - 1.0, Z_R,
        r_spring_pass, (Y_NOSE_STEP - (Y_FRONT + plug_depth)) + 3.0
    )
    slide = _safe_cut(slide, spring_pass)

    # 6. Lower rail clearance cavity & frame rail grooves
    cav_w = 0.754 * IN          # 19.152 mm
    cav_h = 0.400 * IN          # 10.160 mm
    rail_groove_w = 0.836 * IN  # 21.234 mm
    rail_groove_h = 0.118 * IN  # 2.997 mm
    z_rail_bot = Z_Y + 0.120 * IN

    # Forward cavity (dust cover step to breech face)
    fwd_cav_len = Y_BREECH - Y_NOSE_STEP
    fwd_cav = Part.makeBox(
        cav_w, fwd_cav_len + 1.0, cav_h + 3.5,
        V(-cav_w * 0.5, Y_NOSE_STEP - 0.5, Z_Y - 1.0)
    )
    slide = _safe_cut(slide, fwd_cav)

    # Rear lower clearance below breech block (dust cover step to Y_REAR)
    full_rail_len = (Y_REAR - Y_NOSE_STEP) + 2.0
    lower_rail_slot = Part.makeBox(
        cav_w, full_rail_len, (z_rail_bot - (Z_Y - 1.0)) + 0.05,
        V(-cav_w * 0.5, Y_NOSE_STEP - 0.5, Z_Y - 1.0)
    )
    slide = _safe_cut(slide, lower_rail_slot)

    # Frame rail grooves along both sides (0.118" tall)
    rail_grooves = Part.makeBox(
        rail_groove_w, full_rail_len, rail_groove_h,
        V(-rail_groove_w * 0.5, Y_NOSE_STEP - 0.5, z_rail_bot)
    )
    slide = _safe_cut(slide, rail_grooves)

    # 7. Rear hammer clearance slot (0.344" wide) behind breech block
    hammer_slot_w = 0.344 * IN  # 8.738 mm
    y_ham_start = Y_BREECH + 8.0
    hammer_slot = Part.makeBox(
        hammer_slot_w, (Y_REAR - y_ham_start) + 1.5, (Z_B - 0.16 * IN) - (Z_Y - 1.0),
        V(-hammer_slot_w * 0.5, y_ham_start, Z_Y - 1.0)
    )
    slide = _safe_cut(slide, hammer_slot)

    # 8. Three radial barrel locking lug recesses in top interior of slide
    r_lug = r_bore + 0.055 * IN  # 10.274 mm
    lug_w = 0.110 * IN           # 2.794 mm
    lug_offsets_in = (1.157, 1.303, 1.631)
    lug_cuts = []
    for off_in in lug_offsets_in:
        y_center = Y_BREECH - off_in * IN
        cyl = make_cyl_y(0.0, y_center - lug_w * 0.5, Z_B, r_lug, lug_w)
        clip = Part.makeBox(
            2.0 * r_lug + 2.0, lug_w + 1.0, r_lug + 2.0,
            V(-r_lug - 1.0, y_center - lug_w * 0.5 - 0.5, Z_B + 2.0)
        )
        lug_cuts.append(cyl.common(clip))
    for lc in lug_cuts:
        slide = _safe_cut(slide, lc)

    # 9. Firing pin bore (Ø 0.219" rear, Ø 0.094" front through breech face)
    r_fp_rear = 0.219 * IN * 0.5  # 2.781 mm
    r_fp_front = 0.094 * IN * 0.5  # 1.194 mm
    y_fp_step = Y_BREECH + 0.30 * IN
    fp_rear_cyl = make_cyl_y(0.0, y_fp_step, Z_B, r_fp_rear, (Y_REAR - y_fp_step) + 1.5)
    fp_front_cyl = make_cyl_y(0.0, Y_BREECH - 1.5, Z_B, r_fp_front, (y_fp_step - Y_BREECH) + 2.5)
    slide = _safe_cut(slide, fp_rear_cyl)
    slide = _safe_cut(slide, fp_front_cyl)

    # 10. Extractor bore (Ø 0.2075" front, Ø 0.2725" rear, at X = -7.85, Z = Z_B)
    r_ext_front = 0.2075 * IN * 0.5  # 2.635 mm
    r_ext_rear = 0.2725 * IN * 0.5   # 3.461 mm
    y_ext_step = Y_REAR - 0.60 * IN
    ext_front_cyl = make_cyl_y(
        X_EXTRACTOR, Y_BREECH - 2.0, Z_B,
        r_ext_front, (y_ext_step - (Y_BREECH - 2.0)) + 0.5
    )
    ext_rear_cyl = make_cyl_y(
        X_EXTRACTOR, y_ext_step, Z_B,
        r_ext_rear, (Y_REAR - y_ext_step) + 1.5
    )
    slide = _safe_cut(slide, ext_front_cyl)
    slide = _safe_cut(slide, ext_rear_cyl)

    # 11. Firing pin stop slot at rear (0.468" wide × 0.138" deep)
    fps_w = 0.468 * IN  # 11.887 mm
    fps_d = 0.138 * IN  # 3.505 mm
    fps_top = Z_B + 0.285 * IN
    fps_slot = Part.makeBox(
        fps_w, fps_d + 1.0, fps_top - (Z_Y - 1.0),
        V(-fps_w * 0.5, Y_REAR - fps_d, Z_Y - 1.0)
    )
    slide = _safe_cut(slide, fps_slot)

    # 12. Ejection port on -X side (Y = -64 .. -16 mm, centered cleanly over barrel chamber & hood)
    ep_y0 = -64.0
    ep_y1 = -16.0
    ep_z_low = Z_B - 1.5
    ep_z_mid = Z_B + 1.0
    ep_z_top = Z_TOP + 2.0
    ep_pts_yz = [
        (ep_y0 + 3.0, ep_z_mid),
        (ep_y0 + 9.0, ep_z_low),
        (ep_y1 - 9.0, ep_z_low),
        (ep_y1 - 3.0, ep_z_mid),
        (ep_y1,       ep_z_mid + 5.0),
        (ep_y1,       ep_z_top),
        (ep_y0,       ep_z_top),
        (ep_y0,       ep_z_mid + 5.0),
    ]
    # Extrude from X = +2.5 to X = -SLIDE_HALF_W - 2.5
    ep_x_start = -SLIDE_HALF_W - 2.5
    ep_x_end = 2.5
    ep_cutter = extrude_yz(ep_pts_yz, ep_x_end - ep_x_start, x_center=(ep_x_start + ep_x_end) * 0.5)
    slide = _safe_cut(slide, ep_cutter)

    # 13. 19 rear cocking serrations on both sides (0.0625" pitch, 0.023" deep)
    pitch = 0.0625 * IN   # 1.5875 mm
    depth = 0.023 * IN    # 0.5842 mm
    half_groove = pitch * 0.32
    y_serr_first = Y_REAR - 0.25 * IN
    z_serr_bot = Z_Y - 0.5
    z_serr_h = (Z_ARCH_C + dz_shoulder + 1.0) - z_serr_bot

    for sign in (-1.0, 1.0):
        x_out = sign * (SLIDE_HALF_W + 0.5)
        x_in = sign * (SLIDE_HALF_W - depth)
        grooves = []
        for i in range(19):
            yc = y_serr_first - i * pitch
            pts_xy = [
                (x_out, yc - half_groove),
                (x_in,  yc),
                (x_out, yc + half_groove),
            ]
            grooves.append(extrude_xy(pts_xy, z_serr_h, z_start=z_serr_bot))
        comp = Part.makeCompound(grooves)
        cut_res = _safe_cut(slide, comp)
        if cut_res is not slide:
            slide = cut_res
        else:
            for g in grooves:
                slide = _safe_cut(slide, g)

    # 14. 60-degree rear sight dovetail cut
    dt_bot_w = 0.3465 * IN  # 8.801 mm
    dt_h = (Z_TOP + 1.5) - Z_DOVETAIL_BOT
    dt_inward = dt_h / math.tan(math.radians(60.0))
    dt_half_bot = dt_bot_w * 0.5
    dt_half_top = max(dt_half_bot - dt_inward, 1.5)
    dt_pts_yz = [
        (Y_REAR_SIGHT - dt_half_bot, Z_DOVETAIL_BOT),
        (Y_REAR_SIGHT + dt_half_bot, Z_DOVETAIL_BOT),
        (Y_REAR_SIGHT + dt_half_top, Z_TOP + 1.5),
        (Y_REAR_SIGHT - dt_half_top, Z_TOP + 1.5),
    ]
    dt_cutter = extrude_yz(dt_pts_yz, SLIDE_W + 3.0, x_center=0.0)
    slide = _safe_cut(slide, dt_cutter)

    # 15. Front sight tenon slot (0.126" × 0.058")
    fs_slot_y = 0.126 * IN
    fs_slot_x = 0.058 * IN
    fs_slot = Part.makeBox(
        fs_slot_x, fs_slot_y, (Z_TOP + 1.5) - 67.0,
        V(-fs_slot_x * 0.5, Y_FRONT_SIGHT - fs_slot_y * 0.5, 67.0)
    )
    slide = _safe_cut(slide, fs_slot)

    return slide


def _build_front_sight():
    """BOM Item 25: Front Sight (Part No. 5013197)."""
    length = 0.416 * IN     # 10.566 mm
    width  = 0.080 * IN     # 2.032 mm
    z_base = 70.60
    z_peak = Z_TOP + 0.102 * IN  # ~73.825 mm

    y_front = Y_FRONT_SIGHT - length * 0.5
    y_rear  = Y_FRONT_SIGHT + length * 0.5

    # 18-degree sloped rear ramp
    rear_h = z_peak - z_base
    y_top_rear = y_rear - rear_h * math.tan(math.radians(18.0))

    # Curved front ramp (R 0.35" = 8.89 mm) from (y_front, z_base) up to (y_top_rear, z_peak)
    # Approximate clean circular arc bulging upward/forward
    r_ramp = 0.35 * IN  # 8.89 mm
    y_mid_top = y_top_rear - 0.8
    # Compute arc center below the front ramp chord
    dy = y_mid_top - y_front
    dz = z_peak - z_base
    chord = math.hypot(dy, dz)
    r_eff = max(r_ramp, chord * 0.55)
    h_arc = math.sqrt(max(r_eff ** 2 - (chord * 0.5) ** 2, 0.0))
    # Midpoint + normal pointing down-rearward (+dy, -dz -> rotate chord CW: (dz, -dy))
    my = 0.5 * (y_front + y_mid_top)
    mz = 0.5 * (z_base + z_peak)
    cy = my + (dz / chord) * h_arc
    cz = mz - (dy / chord) * h_arc
    a0 = math.degrees(math.atan2(z_base - cz, y_front - cy))
    a1 = math.degrees(math.atan2(z_peak - cz, y_mid_top - cy))
    ramp_pts = sample_arc(cy, cz, r_eff, a0, a1, steps=14)

    pts_yz = ramp_pts + [
        (y_top_rear, z_peak),
        (y_rear, z_base),
    ]
    blade = extrude_yz(pts_yz, width, x_center=0.0)

    # Tenon post (0.124" long × 0.056" wide) extending down into slide
    tenon_y = 0.124 * IN  # 3.150 mm
    tenon_x = 0.056 * IN  # 1.422 mm
    tenon = Part.makeBox(
        tenon_x, tenon_y, (z_base + 0.4) - 67.2,
        V(-tenon_x * 0.5, Y_FRONT_SIGHT - tenon_y * 0.5, 67.2)
    )
    sight = safe_fuse([blade, tenon])
    return sight


def _build_rear_sight():
    """BOM Item 26: Rear Sight (Part No. 5013196)."""
    width    = 0.626 * IN   # 15.900 mm
    base_len = 0.3465 * IN  # 8.801 mm
    total_h  = 0.205 * IN   # 5.207 mm (above dovetail bottom)

    z0 = Z_DOVETAIL_BOT
    z_dt_top = Z_TOP + 0.10        # ~71.33 mm (top of dovetail engagement)
    z_top = z0 + total_h           # ~74.51 mm

    dt_h = z_dt_top - z0
    dt_inward = dt_h / math.tan(math.radians(60.0))
    half_bot = base_len * 0.5
    half_dt_top = half_bot - dt_inward

    # 10-degree sloped rear face above dovetail
    blade_h = z_top - z_dt_top
    y_rear_bot = Y_REAR_SIGHT + half_dt_top
    y_rear_top = y_rear_bot - blade_h * math.tan(math.radians(10.0))
    y_front_bot = Y_REAR_SIGHT - half_dt_top
    y_front_top = y_rear_top - 2.4

    pts_yz = [
        (Y_REAR_SIGHT - half_bot, z0),
        (Y_REAR_SIGHT + half_bot, z0),
        (y_rear_bot,              z_dt_top),
        (y_rear_top,              z_top),
        (y_front_top,             z_top),
        (y_front_bot,             z_dt_top),
    ]
    sight = extrude_yz(pts_yz, width, x_center=0.0)

    # 0.080" wide U/square sighting notch
    notch_w = 0.080 * IN  # 2.032 mm
    notch_r = notch_w * 0.5
    z_notch_c = z_top - 2.2
    notch_cyl = make_cyl_y(0.0, Y_REAR_SIGHT - 8.0, z_notch_c, notch_r, 16.0)
    notch_box = Part.makeBox(
        notch_w, 16.0, (z_top + 2.0) - z_notch_c,
        V(-notch_r, Y_REAR_SIGHT - 8.0, z_notch_c)
    )
    sight = _safe_cut(sight, safe_fuse([notch_cyl, notch_box]))
    return sight


def _build_firing_pin_spring():
    """BOM Item 27: Firing Pin Spring (Part No. 5013204)."""
    mean_r = 2.30             # 0.207" OD, 0.026" wire -> mean r = 2.30 mm
    wire_r = 0.33             # 0.026" wire diameter
    comp_len = 1.36 * IN      # 34.544 mm
    turns = 22

    y_start = Y_BREECH + 0.32 * IN  # Front seat inside firing pin tunnel
    y_end = y_start + comp_len
    return make_helix_spring(V(0.0, y_start, Z_B), V(0.0, y_end, Z_B), mean_r, wire_r, turns)


def _build_firing_pin():
    """BOM Item 28: Firing Pin (Part No. 6008599)."""
    oal = 2.296 * IN          # 58.318 mm
    y0 = -14.0                # Front tip at breech face
    y_end = y0 + oal          # +44.318 mm

    r_tip    = 0.091 * IN * 0.5   # 1.156 mm (R 0.0455" nose)
    r_mid    = 0.072 * IN         # 1.829 mm (fits inside spring ID)
    r_collar = 0.216 * IN * 0.5   # 2.743 mm
    r_tail   = 0.152 * IN * 0.5   # 1.930 mm
    tail_len = 0.165 * IN         # 4.191 mm

    y_tip_end    = y0 + 0.38 * IN       # -4.35 mm
    y_taper_end  = y0 + 1.68 * IN       # +28.67 mm
    y_collar_s   = y_taper_end + 1.0    # +29.67 mm
    y_tail_start = y_end - tail_len     # +40.13 mm

    nose   = Part.makeSphere(r_tip, V(0.0, y0 + r_tip, Z_B))
    tip    = make_cyl_y(0.0, y0 + r_tip, Z_B, r_tip, y_tip_end - (y0 + r_tip))
    taper  = make_cone_y(0.0, y_tip_end, Z_B, r_tip, r_mid, y_taper_end - y_tip_end)
    step   = make_cone_y(0.0, y_taper_end, Z_B, r_mid, r_collar, y_collar_s - y_taper_end)
    collar = make_cyl_y(0.0, y_collar_s, Z_B, r_collar, y_tail_start - y_collar_s)
    tail   = make_cyl_y(0.0, y_tail_start, Z_B, r_tail, tail_len)

    return safe_fuse([nose, tip, taper, step, collar, tail])


def _build_extractor():
    """BOM Item 29: Extractor (Part No. 6008598)."""
    oal = 2.320 * IN          # 58.928 mm
    y0 = -15.0                # Front tip
    y_end = y0 + oal          # +43.928 mm

    r_body = 0.207 * IN * 0.5   # 2.629 mm
    r_rear = 0.272 * IN * 0.5   # 3.454 mm
    y_rear_boss = Y_REAR - 0.58 * IN  # +29.32 mm

    # Cylindrical body and rear boss
    body = make_cyl_y(X_EXTRACTOR, y0 + 3.0, Z_B, r_body, y_rear_boss - (y0 + 3.0))
    boss = make_cyl_y(X_EXTRACTOR, y_rear_boss, Z_B, r_rear, y_end - y_rear_boss)

    # Front hook claw reaching inward (+X) toward breech face
    claw_h = 4.4
    claw_pts_xy = [
        (X_EXTRACTOR - r_body,       y0 + 3.2),
        (X_EXTRACTOR - r_body,       y0 + 0.5),
        (X_EXTRACTOR + 0.8,          y0),
        (X_EXTRACTOR + 4.0,          y0 + 0.4),
        (X_EXTRACTOR + 4.0,          y0 + 1.5),
        (X_EXTRACTOR + 2.2,          y0 + 1.7),
        (X_EXTRACTOR + 2.2,          y0 + 3.2),
    ]
    claw = extrude_xy(claw_pts_xy, claw_h, z_start=Z_B - claw_h * 0.5)
    ext = safe_fuse([body, boss, claw])

    # Firing pin stop locking notch (0.101" wide along Y, on +X side)
    notch_w = 0.101 * IN  # 2.565 mm
    y_notch_c = Y_REAR - 0.068 * IN
    notch = Part.makeBox(
        3.2, notch_w, 2.0 * r_rear + 2.0,
        V(X_EXTRACTOR + 1.0, y_notch_c - notch_w * 0.5, Z_B - r_rear - 1.0)
    )
    ext = _safe_cut(ext, notch)
    return ext


def _build_firing_pin_stop():
    """BOM Item 30: Firing Pin Stop (Part No. 5013205)."""
    width  = 0.467 * IN   # 11.862 mm
    height = 0.658 * IN   # 16.713 mm
    thick  = 0.136 * IN   # 3.454 mm

    z_bot = Z_B - 0.38 * IN       # 43.446 mm
    z_top = z_bot + height        # 60.159 mm
    y_start = Y_REAR - thick      # 40.593 mm
    half_w = width * 0.5          # 5.931 mm

    # Bottom R 0.22" (5.588 mm) radiused profile in XZ plane
    r_bot = 0.22 * IN
    z_arc_c = z_bot + r_bot
    bot_arc = sample_arc(0.0, z_arc_c, r_bot, 195.0, 345.0, steps=16)
    pts_xz = [(-half_w, z_top), (-half_w, z_arc_c)] + bot_arc + [(half_w, z_arc_c), (half_w, z_top)]
    stop = extrude_xz(pts_xz, thick, y_start=y_start)

    # Ø 0.155" firing pin tail hole
    r_fp_hole = 0.155 * IN * 0.5  # 1.969 mm
    fp_hole = make_cyl_y(0.0, y_start - 1.0, Z_B, r_fp_hole, thick + 2.0)
    stop = _safe_cut(stop, fp_hole)

    # Right-side (-X) extractor locking notch
    ext_notch = Part.makeBox(
        1.6, thick + 2.0, 5.6,
        V(-half_w - 0.5, y_start - 1.0, Z_B - 2.8)
    )
    stop = _safe_cut(stop, ext_notch)
    return stop


def build_parts():
    """Build BOM Items 24–30: Slide, Sights, Firing Pin assembly, Extractor."""
    return [
        {
            "name": "Slide",
            "part_no": "7790314",
            "bom_item": 24,
            "shape": _build_slide(),
            "bone": "slide",
            "slot": 0,
            "color": (0.26, 0.27, 0.30),
        },
        {
            "name": "FrontSight",
            "part_no": "5013197",
            "bom_item": 25,
            "shape": _build_front_sight(),
            "bone": "slide",
            "slot": 1,
            "color": (0.18, 0.19, 0.21),
        },
        {
            "name": "RearSight",
            "part_no": "5013196",
            "bom_item": 26,
            "shape": _build_rear_sight(),
            "bone": "slide",
            "slot": 1,
            "color": (0.18, 0.19, 0.21),
        },
        {
            "name": "FiringPinSpring",
            "part_no": "5013204",
            "bom_item": 27,
            "shape": _build_firing_pin_spring(),
            "bone": "firing_pin_spring",
            "slot": 3,
            "color": (0.75, 0.62, 0.24),
        },
        {
            "name": "FiringPin",
            "part_no": "6008599",
            "bom_item": 28,
            "shape": _build_firing_pin(),
            "bone": "firing_pin",
            "slot": 4,
            "color": (0.60, 0.62, 0.66),
        },
        {
            "name": "Extractor",
            "part_no": "6008598",
            "bom_item": 29,
            "shape": _build_extractor(),
            "bone": "extractor",
            "slot": 4,
            "color": (0.35, 0.36, 0.40),
        },
        {
            "name": "FiringPinStop",
            "part_no": "5013205",
            "bom_item": 30,
            "shape": _build_firing_pin_stop(),
            "bone": "slide",
            "slot": 1,
            "color": (0.22, 0.23, 0.26),
        },
    ]
