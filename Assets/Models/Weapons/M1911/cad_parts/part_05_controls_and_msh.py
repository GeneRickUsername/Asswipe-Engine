"""M1911-A1 REDUX Controls, Mainspring Housing & Stocks (Rio Benson ©2012).

Implements BOM Items 4-9, 17-21, 38-46:
  - Item  4: MainspringHousing (5503841)
  - Item  5: MSHPinRetainer (5013213)
  - Item  6: Mainspring (5013208)
  - Item  7: MainspringCap (5013209)
  - Item  8: MainspringCapPin (BC10091602)
  - Item  9: MSHPin (5013212)
  - Item 17: GripSafety (6501828)
  - Item 18: ThumbSafety (5503840)
  - Item 19: MagCatch (6008609)
  - Item 20: MagCatchSpring (5013217)
  - Item 21: MagCatchLock (5013218)
  - Item 38: SlideStop (6008595)
  - Item 39: PlungerTube (6008594)
  - Item 40: SlideStopPlunger (5013193)
  - Item 41: PlungerSpring (5013194)
  - Item 42: SafetyLockPlunger (5013195)
  - Item 43: StockScrewBushings (6019022)
  - Item 44: StockRH (5564062)
  - Item 45: StockScrews (6019023)
  - Item 46: StockLH (BC10090501)
"""

import math
import FreeCAD as App
import Part

from cad_common import (
    IN,
    V,
    Y_X,
    Z_Y,
    Y_REAR,
    PIN_SLIDE_STOP,
    PIN_MAG_CATCH,
    PIN_SAFETY_LOCK,
    PIN_MSH,
    GRIP_DEG,
    GRIP_RAD,
    TAN_G,
    SIN_G,
    COS_G,
    y_front_strap,
    y_frame_back,
    extrude_yz,
    extrude_xz,
    extrude_xy,
    make_cyl_x,
    make_cyl_y,
    make_cyl_z,
    make_cone_x,
    sample_arc,
    make_helix_spring,
    try_fillet,
    try_chamfer,
    safe_fuse,
)

# Shared frame & grip datums
FRAME_HALF_W = 0.762 * IN * 0.5  # 9.6774 mm
HEEL_DEG = 8.4
TAN_HEEL = math.tan(math.radians(HEEL_DEG))

# Unit vectors along the 17.5 deg grip slant
U_DOWN = V(0.0, SIN_G, -COS_G)
U_BACK = V(0.0, COS_G, SIN_G)

# MSH vertical span & spring bore centerline (parallel to grip slant, passing through PIN_MSH)
MSH_Z_TOP = 9.0
MSH_Z_HEEL = -51.7
MSH_BORE_TOP_Y = PIN_MSH[0] - (MSH_Z_TOP - PIN_MSH[1]) * TAN_G
MSH_BORE_TOP = V(0.0, MSH_BORE_TOP_Y, MSH_Z_TOP)
MSH_BORE_DIA = 0.280 * IN
MSH_BORE_DEPTH = 1.672 * IN  # 42.4688 mm

# Plunger tube centerline (+X side of frame)
PT_X = FRAME_HALF_W + 2.4  # +12.0774 mm
PT_Z = 30.6
PT_LEN = 1.28 * IN  # 32.512 mm
PT_Y_START = -14.8
PT_Y_END = PT_Y_START + PT_LEN  # +17.712 mm

# Grip screw centers (spaced exact 3.074" = 78.0796 mm parallel to 17.5 deg grip slant)
SCREW_SPACING = 3.074 * IN
SCREW_UPPER_YZ = (4.8, 24.4)
SCREW_LOWER_YZ = (
    SCREW_UPPER_YZ[0] + SCREW_SPACING * SIN_G,
    SCREW_UPPER_YZ[1] - SCREW_SPACING * COS_G,
)


def _msh_pt(s, offset_back=0.0, x=0.0):
    """Point along the MSH spring bore axis at distance s down from MSH_BORE_TOP."""
    return MSH_BORE_TOP + U_DOWN * s + U_BACK * offset_back + V(x, 0.0, 0.0)


def _make_cyl_axis(p0, axis_dir, radius, length):
    """Cylinder starting at p0 along axis_dir."""
    return Part.makeCylinder(radius, length, p0, axis_dir)


def _make_cone_axis(p0, axis_dir, r1, r2, length):
    """Cone starting at p0 along axis_dir."""
    return Part.makeCone(r1, r2, length, p0, axis_dir)


def _msh_back_y(z):
    """Outer rear Y profile of arched M1911A1 mainspring housing (R 9.00\" palm swell)."""
    z_span = MSH_Z_TOP - MSH_Z_HEEL  # 60.7 mm
    t = max(0.0, min(1.0, (MSH_Z_TOP - z) / z_span))
    # Circular-arc palm swell (R = 9.00" = 228.6 mm) peaking near lower-middle palm (t = 0.60)
    r_swell = 9.00 * IN
    chord_half = 0.5 * z_span / COS_G  # ~31.8 mm
    s_rel = (t - 0.58) * (z_span / COS_G)
    sag_max = r_swell - math.sqrt(max(1.0, r_swell * r_swell - chord_half * chord_half))
    sag = r_swell - math.sqrt(max(1.0, r_swell * r_swell - s_rel * s_rel))
    swell = max(0.0, (sag_max - sag) * 1.85)  # ~4.1 mm arched swell at palm center
    base_depth = 15.8  # Guarantees >= 2.5 mm solid steel behind Ø.280" bore at top & bottom
    return y_frame_back(z) + base_depth + swell


def _build_msh():
    """Item 4: MainspringHousing (5503841)."""
    w_outer = 0.622 * IN  # 15.7988 mm
    w_dovetail = 0.538 * IN  # 13.6652 mm

    # Main outer arched body in YZ
    n_steps = 24
    z_top = MSH_Z_TOP
    z_bot_front = MSH_Z_HEEL
    # Heel rises slightly at 8.4 deg toward rear
    z_bot_rear = z_bot_front + 15.8 * TAN_HEEL

    pts_outer = [(y_frame_back(z_top), z_top)]
    for i in range(n_steps + 1):
        frac = i / float(n_steps)
        z = z_top - frac * (z_top - z_bot_rear)
        pts_outer.append((_msh_back_y(z), z))
    pts_outer.append((y_frame_back(z_bot_front), z_bot_front))

    body = extrude_yz(pts_outer, w_outer, 0.0)

    # Round the rear palm edges gently before adding front dovetail & cutting bores
    rear_edges = [
        e for e in body.Edges
        if e.BoundBox.YMin > y_frame_back(e.BoundBox.ZMax) + 12.0
    ]
    body = try_fillet(body, 2.2, rear_edges)

    # Front dovetail rail seated flush into frame backstrap (0.538" wide)
    pts_rail = [
        (y_frame_back(z_top - 0.5) - 2.6, z_top - 0.5),
        (y_frame_back(z_top - 0.5) + 1.0, z_top - 0.5),
        (y_frame_back(z_bot_front + 0.5) + 1.0, z_bot_front + 0.5),
        (y_frame_back(z_bot_front + 0.5) - 2.6, z_bot_front + 0.5),
    ]
    rail = extrude_yz(pts_rail, w_dovetail, 0.0)
    body = safe_fuse([body, rail])

    # Small lanyard loop at bottom rear heel
    lanyard_y = _msh_back_y(z_bot_rear) - 2.5
    lanyard_z = z_bot_rear + 0.5
    loop_outer = make_cyl_x(-3.2, lanyard_y + 1.8, lanyard_z - 1.6, 3.0, 6.4)
    loop_inner = make_cyl_x(-4.0, lanyard_y + 2.0, lanyard_z - 1.8, 1.6, 8.0)
    try:
        lanyard = loop_outer.cut(loop_inner)
        body = safe_fuse([body, lanyard])
    except Exception:
        pass

    # Cut 7 vertical grip grooves along the arched rear face (lower 80%)
    groove_z_top = z_top - 8.0
    groove_z_bot = z_bot_rear + 3.0
    g_pts = []
    g_steps = 16
    for i in range(g_steps + 1):
        z = groove_z_top - (i / float(g_steps)) * (groove_z_top - groove_z_bot)
        g_pts.append((_msh_back_y(z) + 1.5, z))
    for i in range(g_steps, -1, -1):
        z = groove_z_top - (i / float(g_steps)) * (groove_z_top - groove_z_bot)
        g_pts.append((_msh_back_y(z) - 0.65, z))

    groove_xs = [-4.5, -3.0, -1.5, 0.0, 1.5, 3.0, 4.5]
    grooves = [extrude_yz(g_pts, 0.72, gx) for gx in groove_xs]
    try:
        body = body.cut(Part.makeCompound(grooves))
    except Exception:
        for g in grooves:
            try:
                body = body.cut(g)
            except Exception:
                pass

    # Internal spring bore Ø 0.280" x 1.672" deep (blind bore, does NOT break through back)
    bore = _make_cyl_axis(
        MSH_BORE_TOP - U_DOWN * 1.0,
        U_DOWN,
        MSH_BORE_DIA * 0.5,
        MSH_BORE_DEPTH + 1.0,
    )
    try:
        body = body.cut(bore)
    except Exception:
        pass

    # Cross-hole Ø 0.160" at PIN_MSH
    msh_pin_hole = make_cyl_x(-12.0, PIN_MSH[0], PIN_MSH[1], 0.160 * IN * 0.5, 24.0)
    try:
        body = body.cut(msh_pin_hole)
    except Exception:
        pass

    # Small cross-hole Ø 0.066" for MainspringCapPin near top of MSH
    cap_pin_c = _msh_pt(4.8, offset_back=-2.6)
    cap_pin_hole = make_cyl_x(-10.0, cap_pin_c.y, cap_pin_c.z, 0.066 * IN * 0.5, 20.0)
    try:
        body = body.cut(cap_pin_hole)
    except Exception:
        pass

    return body


def _build_msh_pin_retainer():
    """Item 5: MSHPinRetainer (5013213) — 0.53" long, Ø.270" flanged head, Ø.171" shaft."""
    total_len = 0.53 * IN  # 13.462 mm
    head_r = 0.270 * IN * 0.5  # 3.429 mm
    shaft_r = 0.171 * IN * 0.5  # 2.1717 mm
    head_h = 4.2
    shaft_h = total_len - head_h

    s_bottom = 42.2  # Seated cleanly inside bottom of 42.47 mm bore
    s_head_top = s_bottom - head_h
    s_shaft_top = s_bottom - total_len

    head = _make_cyl_axis(_msh_pt(s_head_top), U_DOWN, head_r, head_h)
    shaft = _make_cyl_axis(_msh_pt(s_shaft_top), U_DOWN, shaft_r, shaft_h + 0.5)
    part = safe_fuse([head, shaft])
    return try_fillet(part, 0.25)


def _build_mainspring():
    """Item 6: Mainspring (5013208) — 0.273" OD (r=2.9 mm), 0.045" wire (r=0.57 mm), 1.312", 14 coils."""
    comp_len = 1.312 * IN  # 33.3248 mm
    s_top = 4.6
    p0 = _msh_pt(s_top)
    p1 = _msh_pt(s_top + comp_len)
    return make_helix_spring(p0, p1, radius=2.9, wire_r=0.57, turns=14)


def _build_mainspring_cap():
    """Item 7: MainspringCap (5013209) — 0.75" long, Ø.279" cupped head, Ø.174" shaft."""
    total_len = 0.75 * IN  # 19.05 mm
    head_r = 0.279 * IN * 0.5  # 3.5433 mm
    shaft_r = 0.174 * IN * 0.5  # 2.2098 mm
    head_h = 4.0
    shaft_h = total_len - head_h

    s_top = 0.5
    head = _make_cyl_axis(_msh_pt(s_top), U_DOWN, head_r, head_h)
    shaft = _make_cyl_axis(_msh_pt(s_top + head_h - 0.5), U_DOWN, shaft_r, shaft_h + 0.5)
    part = safe_fuse([head, shaft])

    # Cupped dimple in top face for hammer strut
    cup_center = _msh_pt(s_top - 1.2)
    cup = Part.makeSphere(2.2, cup_center)
    try:
        part = part.cut(cup)
    except Exception:
        pass
    return try_fillet(part, 0.2)


def _build_mainspring_cap_pin():
    """Item 8: MainspringCapPin (BC10091602) — Ø.063" x 0.41" cross-pin with Ø.10" head."""
    length = 0.41 * IN  # 10.414 mm
    shaft_r = 0.063 * IN * 0.5  # 0.8001 mm
    head_r = 0.10 * IN * 0.5  # 1.27 mm
    head_len = 1.4

    c = _msh_pt(4.8, offset_back=-2.6)
    x_start = -length * 0.5
    shaft = make_cyl_x(x_start, c.y, c.z, shaft_r, length)
    head = make_cyl_x(x_start + length - head_len, c.y, c.z, head_r, head_len)
    return safe_fuse([shaft, head])


def _build_msh_pin():
    """Item 9: MSHPin (5013212) — Ø.156" x 0.785" pin at PIN_MSH with center R.06" groove."""
    r = 0.156 * IN * 0.5  # 1.9812 mm
    length = 0.785 * IN  # 19.939 mm
    cy, cz = PIN_MSH

    pin = make_cyl_x(-length * 0.5, cy, cz, r, length)
    # Center retaining groove (R 0.06" = 1.524 mm toroidal cut)
    groove_r = 0.06 * IN
    torus = Part.makeTorus(r + groove_r - 0.55, groove_r, V(0.0, cy, cz), V(1.0, 0.0, 0.0))
    try:
        pin = pin.cut(torus)
    except Exception:
        pass
    return try_chamfer(pin, 0.25)


def _build_grip_safety():
    """Item 17: GripSafety (6501828) — pivoted on PIN_SAFETY_LOCK, flush on MSH top (Z=9.5)."""
    w_outer = 0.619 * IN  # 15.7226 mm
    w_slot = 0.309 * IN  # 7.8486 mm
    py, pz = PIN_SAFETY_LOCK  # (35.157, 29.070)

    # Contoured YZ profile: flush bottom at Z=9.5, R 2.00" palm pad, swept beavertail tang
    z_bot = 9.5
    y_front_bot = y_frame_back(z_bot) + 0.5  # ~27.8 mm
    y_back_bot = _msh_back_y(MSH_Z_TOP)  # ~43.3 mm

    pts = [
        (y_front_bot, z_bot),
        (y_back_bot, z_bot),
    ]
    # Palm pad convex arc (R 2.00" = 50.8 mm) from Z=9.5 up to Z=30.0
    palm_r = 2.00 * IN
    palm_cy = y_back_bot - 47.0
    palm_cz = 19.5
    for i in range(1, 10):
        frac = i / 9.0
        z = z_bot + frac * (30.5 - z_bot)
        dy = math.sqrt(max(1.0, palm_r * palm_r - (z - palm_cz) ** 2))
        pts.append((palm_cy + dy, z))

    # Swept underside of beavertail tang up to rear tang tip (total height ~1.563" = 39.7 mm)
    pts.extend([
        (48.5, 34.0),
        (53.5, 38.0),
        (56.2, 41.5),
        (55.5, 44.2),
        (51.0, 44.8),
        (45.0, 43.0),
        (40.5, 39.0),
        (36.0, 35.0),
        (py - 4.2, pz + 3.2),
        (py - 4.2, pz - 3.5),
        (32.5, 22.0),
        (y_front_bot + 1.5, 16.0),
    ])

    body = extrude_yz(pts, w_outer, 0.0)

    # Round rear palm & tang edges
    rear_edges = [e for e in body.Edges if e.BoundBox.YMin > 41.0]
    body = try_fillet(body, 2.0, rear_edges)

    # Cut upper tang hammer slot (0.309" wide)
    slot_pts = [
        (30.0, 31.0),
        (58.0, 31.0),
        (58.0, 48.0),
        (30.0, 48.0),
    ]
    tang_slot = extrude_yz(slot_pts, w_slot, 0.0)
    try:
        body = body.cut(tang_slot)
    except Exception:
        pass

    # Internal trigger-blocking nose extending forward 0.527" (13.39 mm) from PIN_SAFETY_LOCK
    nose_len = 0.527 * IN  # 13.3858 mm
    nose_pts = [
        (py - nose_len, pz - 7.0),
        (py + 1.5, pz - 5.5),
        (py + 1.5, pz - 1.0),
        (py - nose_len + 1.2, pz - 2.2),
        (py - nose_len, pz - 4.2),
    ]
    nose = extrude_yz(nose_pts, 4.2, 0.0)
    body = safe_fuse([body, nose])

    # Pivot pin bore Ø 0.160" at PIN_SAFETY_LOCK
    pivot_bore = make_cyl_x(-12.0, py, pz, 0.160 * IN * 0.5, 24.0)
    try:
        body = body.cut(pivot_bore)
    except Exception:
        pass

    return body


def _build_thumb_safety():
    """Item 18: ThumbSafety (5503840) — Ø.1555" x 0.825" shaft + shield & 4-groove thumb shelf."""
    py, pz = PIN_SAFETY_LOCK  # (35.157, 29.070)
    shaft_r = 0.1555 * IN * 0.5  # 1.97485 mm
    shaft_len = 0.825 * IN  # 20.955 mm
    shield_len = 0.904 * IN  # 22.9616 mm

    # Pivot shaft extending from -FRAME_HALF_W through frame into +X shield
    shaft = make_cyl_x(-FRAME_HALF_W, py, pz, shaft_r, shaft_len)

    # Internal sear-blocking cam lug on shaft
    lug_pts = [
        (py - 3.5, pz - 3.2),
        (py + 1.8, pz - 2.6),
        (py + 2.2, pz + 2.4),
        (py - 2.8, pz + 2.2),
    ]
    lug = extrude_yz(lug_pts, 6.2, 0.5)

    # Sculpted shield plate on +X side (X = FRAME_HALF_W to FRAME_HALF_W + 3.0)
    y_front = PT_Y_END + 0.35  # ~18.06 mm (meets SafetyLockPlunger nose)
    y_back = y_front + shield_len  # ~41.02 mm
    shield_pts = [
        (y_front, pz - 2.2),
        (y_front + 4.5, pz - 4.5),
        (y_back - 3.5, pz - 5.2),
        (y_back, pz - 1.5),
        (y_back, pz + 5.8),
        (y_back - 4.0, pz + 8.5),
        (py - 1.5, pz + 11.2),  # Slide-locking upper lip
        (py - 6.5, pz + 10.5),
        (y_front + 5.0, pz + 4.5),
        (y_front, pz + 2.6),
    ]
    shield = extrude_yz(shield_pts, 3.0, FRAME_HALF_W + 1.5)
    shield = try_fillet(shield, 0.6)

    # Serrated thumb shelf projecting outward (+X) from shield
    shelf_pts = [
        (y_front + 6.5, pz + 1.2),
        (y_back - 0.8, pz + 1.8),
        (y_back - 0.5, pz + 5.4),
        (y_front + 7.2, pz + 4.8),
    ]
    shelf = extrude_yz(shelf_pts, 5.2, FRAME_HALF_W + 5.0)
    shelf = try_fillet(shelf, 0.7)

    # Cut 4 serration grooves across top of thumb shelf
    grooves = []
    for i in range(4):
        gy = (y_front + 9.2) + i * 2.8
        g_box = Part.makeBox(6.0, 1.0, 1.0, V(FRAME_HALF_W + 2.2, gy, pz + 4.6))
        grooves.append(g_box)
    try:
        shelf = shelf.cut(Part.makeCompound(grooves))
    except Exception:
        pass

    return safe_fuse([shaft, lug, shield, shelf])


def _build_mag_catch():
    """Item 19: MagCatch (6008609) — 0.861" long, Ø.312" 6-groove button on +X, step & bore."""
    cy, cz = PIN_MAG_CATCH  # (-5.889, 17.030)
    total_len = 0.861 * IN  # 21.8694 mm
    btn_r = 0.312 * IN * 0.5  # 3.9624 mm
    body_r = 0.275 * IN * 0.5  # 3.4925 mm

    x_right = -FRAME_HALF_W  # -9.6774 mm (flush with right frame face)
    x_left = x_right + total_len  # +12.192 mm (protrudes +2.51 mm on +X side)
    btn_len = 4.8

    # Main body through frame
    body = make_cyl_x(x_right, cy, cz, body_r, total_len - btn_len + 0.5)
    # Protruding thumb button on +X
    button = make_cyl_x(x_left - btn_len, cy, cz, btn_r, btn_len)
    # Internal mag-locking step / lug on rear-upper side inside magwell
    step_pts = [
        (cy - 1.5, cz - 1.8),
        (cy + 4.8, cz - 1.8),
        (cy + 4.8, cz + 2.2),
        (cy + 1.0, cz + 3.6),
        (cy - 1.5, cz + 2.0),
    ]
    step = extrude_yz(step_pts, 8.0, 0.0)

    part = safe_fuse([body, button, step])

    # Cut internal spring & lock bore (Ø 0.156") from -X face
    bore = make_cyl_x(x_right - 0.5, cy, cz, 0.156 * IN * 0.5, total_len - 2.6)
    try:
        part = part.cut(bore)
    except Exception:
        pass

    # Cut 6 serration grooves into +X thumb button face
    grooves = []
    for i in range(6):
        gz = cz - 2.75 + i * 1.1
        g = Part.makeBox(1.2, btn_r * 2.2, 0.45, V(x_left - 0.55, cy - btn_r * 1.1, gz - 0.225))
        grooves.append(g)
    try:
        part = part.cut(Part.makeCompound(grooves))
    except Exception:
        pass

    return part


def _build_mag_catch_spring():
    """Item 20: MagCatchSpring (5013217) — 0.145" OD (r=1.5), 0.026" wire (r=0.33), 0.550", 10 coils."""
    cy, cz = PIN_MAG_CATCH
    comp_len = 0.550 * IN  # 13.97 mm
    x0 = -5.5
    p0 = V(x0, cy, cz)
    p1 = V(x0 + comp_len, cy, cz)
    return make_helix_spring(p0, p1, radius=1.5, wire_r=0.33, turns=10)


def _build_mag_catch_lock():
    """Item 21: MagCatchLock (5013218) — 0.66" long, Ø.154" slotted head with tab, Ø.090" stem."""
    cy, cz = PIN_MAG_CATCH
    total_len = 0.66 * IN  # 16.764 mm
    head_r = 0.154 * IN * 0.5  # 1.9558 mm
    stem_r = 0.090 * IN * 0.5  # 1.143 mm
    head_len = 3.2
    x_right = -FRAME_HALF_W

    head = make_cyl_x(x_right, cy, cz, head_r, head_len)
    stem = make_cyl_x(x_right + head_len - 0.4, cy, cz, stem_r, total_len - head_len + 0.4)
    # Small radial locking tab
    tab = Part.makeBox(1.8, 1.4, 1.4, V(x_right + 1.0, cy + head_r - 0.3, cz - 0.7))
    part = safe_fuse([head, stem, tab])

    # Screwdriver slot on -X face
    slot = Part.makeBox(1.4, head_r * 2.4, 0.75, V(x_right - 0.2, cy - head_r * 1.2, cz - 0.375))
    try:
        part = part.cut(slot)
    except Exception:
        pass
    return part


def _build_slide_stop():
    """Item 38: SlideStop (6008595) — Ø.2005" x 0.867" pin + 1.194" lever arm & mag-follower lug."""
    py, pz = PIN_SLIDE_STOP  # (-41.50, 35.547)
    pin_r = 0.2005 * IN * 0.5  # 2.54635 mm
    pin_len = 0.867 * IN  # 22.0218 mm
    arm_len = 1.194 * IN  # 30.3276 mm

    # Cross-pin along X from -FRAME_HALF_W into +X lever arm
    pin = make_cyl_x(-FRAME_HALF_W, py, pz, pin_r, pin_len)

    # Sculpted lever arm on +X side extending rearward from py-4.0 to py-4.0+arm_len (~-15.17 mm)
    y_front = py - 4.0  # -45.50 mm
    y_rear = y_front + arm_len  # -15.1724 mm
    arm_pts = [
        (y_front + 1.2, pz - 3.6),
        (y_front + 6.5, pz - 4.0),
        (y_rear - 10.0, pz - 3.2),
        (y_rear - 6.0, pz - 5.2),
        (y_rear, pz - 4.8),
        (y_rear, pz + 1.5),
        (y_rear - 3.0, pz + 6.0),  # Slide-catch engagement lip
        (y_rear - 9.5, pz + 5.8),
        (y_rear - 12.0, pz + 2.8),
        (y_front + 6.0, pz + 3.4),
        (y_front + 1.2, pz + 3.6),
        (y_front, pz + 1.5),
        (y_front, pz - 1.5),
    ]
    arm = extrude_yz(arm_pts, 3.0, FRAME_HALF_W + 1.5)
    arm = try_fillet(arm, 0.6)

    # Protruding serrated thumb pad on rear of lever arm (+X)
    pad_pts = [
        (y_rear - 7.8, pz - 4.4),
        (y_rear - 0.5, pz - 4.2),
        (y_rear - 0.5, pz + 1.4),
        (y_rear - 7.8, pz + 1.2),
    ]
    pad = extrude_yz(pad_pts, 3.2, FRAME_HALF_W + 4.0)
    pad = try_fillet(pad, 0.5)

    # 5 serration grooves on top/rear of thumb pad
    grooves = []
    for i in range(5):
        gy = (y_rear - 6.8) + i * 1.4
        g = Part.makeBox(4.0, 0.65, 1.0, V(FRAME_HALF_W + 2.2, gy, pz + 0.8))
        grooves.append(g)
    try:
        pad = pad.cut(Part.makeCompound(grooves))
    except Exception:
        pass

    # Internal magazine-follower lug extending inward (-X) into magwell
    lug_pts = [
        (y_rear - 5.8, pz - 2.4),
        (y_rear - 0.8, pz - 2.4),
        (y_rear - 0.8, pz + 0.6),
        (y_rear - 5.8, pz + 0.8),
    ]
    lug = extrude_yz(lug_pts, 8.2, FRAME_HALF_W - 3.8)

    return safe_fuse([pin, arm, pad, lug])


def _build_plunger_tube():
    """Item 39: PlungerTube (6008594) — 1.28" long, R.095" OD, Ø.109" bore, 2 staking legs."""
    r_od = 0.095 * IN  # 2.413 mm
    r_id = 0.109 * IN * 0.5  # 1.3843 mm
    leg_spacing = 0.8016 * IN  # 20.36064 mm

    tube = make_cyl_y(PT_X, PT_Y_START, PT_Z, r_od, PT_LEN)
    # Flat mounting foot bridging tube flush against frame wall (+FRAME_HALF_W)
    foot = Part.makeBox(2.4, PT_LEN, r_od * 1.6, V(FRAME_HALF_W, PT_Y_START, PT_Z - r_od * 0.8))
    part = safe_fuse([tube, foot])

    # 2 staking legs extending inward (-X) into frame
    y_mid = 0.5 * (PT_Y_START + PT_Y_END)
    leg1 = make_cyl_x(FRAME_HALF_W - 2.4, y_mid - 0.5 * leg_spacing, PT_Z, 1.2, 4.0)
    leg2 = make_cyl_x(FRAME_HALF_W - 2.4, y_mid + 0.5 * leg_spacing, PT_Z, 1.2, 4.0)
    part = safe_fuse([part, leg1, leg2])

    # Hollow longitudinal bore Ø 0.109"
    bore = make_cyl_y(PT_X, PT_Y_START - 0.5, PT_Z, r_id, PT_LEN + 1.0)
    try:
        part = part.cut(bore)
    except Exception:
        pass
    return part


def _build_slide_stop_plunger():
    """Item 40: SlideStopPlunger (5013193) — 0.47" long, Ø.107" head (R.045" nose), Ø.0645" tail."""
    total_len = 0.47 * IN  # 11.938 mm
    head_r = 0.107 * IN * 0.5  # 1.3589 mm
    nose_r = 0.045 * IN  # 1.143 mm
    tail_r = 0.0645 * IN * 0.5  # 0.81915 mm

    y_nose = PT_Y_START - 0.7  # -15.5 mm (protrudes slightly to press SlideStop)
    head_len = 5.8
    tail_len = total_len - head_len

    nose = Part.makeSphere(nose_r, V(PT_X, y_nose + nose_r, PT_Z))
    head = make_cyl_y(PT_X, y_nose + nose_r, PT_Z, head_r, head_len - nose_r)
    tail = make_cyl_y(PT_X, y_nose + head_len - 0.3, PT_Z, tail_r, tail_len + 0.3)
    return safe_fuse([nose, head, tail])


def _build_plunger_spring():
    """Item 41: PlungerSpring (5013194) — 0.104" OD (r=1.1), 0.018" wire (r=0.23), 0.400", 10 coils."""
    comp_len = 0.400 * IN  # 10.16 mm
    y_mid = 0.5 * (PT_Y_START + PT_Y_END) - 1.0
    p0 = V(PT_X, y_mid - 0.5 * comp_len, PT_Z)
    p1 = V(PT_X, y_mid + 0.5 * comp_len, PT_Z)
    return make_helix_spring(p0, p1, radius=1.1, wire_r=0.23, turns=10)


def _build_safety_lock_plunger():
    """Item 42: SafetyLockPlunger (5013195) — 0.62" long, Ø.107" head (R.054" nose), Ø.0645" tail."""
    total_len = 0.62 * IN  # 15.748 mm
    head_r = 0.107 * IN * 0.5  # 1.3589 mm
    nose_r = 0.054 * IN  # 1.3716 mm
    tail_r = 0.0645 * IN * 0.5  # 0.81915 mm

    y_nose = PT_Y_END + 0.7  # +18.41 mm (protrudes slightly to press ThumbSafety)
    head_len = 6.8
    tail_len = total_len - head_len

    nose = Part.makeSphere(nose_r, V(PT_X, y_nose - nose_r, PT_Z))
    head = make_cyl_y(PT_X, y_nose - head_len, PT_Z, head_r, head_len - nose_r)
    tail = make_cyl_y(PT_X, y_nose - total_len, PT_Z, tail_r, tail_len + 0.3)
    return safe_fuse([nose, head, tail])


def _build_stock_screw_bushings():
    """Item 43: StockScrewBushings (6019022) — 4x fused compound (Ø.236" x 0.279", Ø.150" bore)."""
    r_od = 0.236 * IN * 0.5  # 2.9972 mm
    r_id = 0.150 * IN * 0.5  # 1.905 mm
    length = 0.279 * IN  # 7.0866 mm

    bushings = []
    for side in (-1.0, 1.0):
        for (sy, sz) in (SCREW_UPPER_YZ, SCREW_LOWER_YZ):
            if side > 0:
                x0 = FRAME_HALF_W - 3.2
            else:
                x0 = -FRAME_HALF_W + 3.2 - length
            outer = make_cyl_x(x0, sy, sz, r_od, length)
            inner = make_cyl_x(x0 - 0.5, sy, sz, r_id, length + 1.0)
            try:
                b = outer.cut(inner)
            except Exception:
                b = outer
            bushings.append(b)
    return Part.makeCompound(bushings)


def _build_stock_panel(side):
    """Build contoured M1911A1 grip panel on side = -1 (RH) or +1 (LH)."""
    max_thick = 0.255 * IN  # 6.477 mm
    crown_r = 1.03 * IN  # 26.162 mm
    cbore_r = 0.295 * IN * 0.5  # 3.7465 mm
    bush_r = 0.242 * IN * 0.5  # 3.0734 mm

    # Grip panel YZ silhouette parallel to 17.5 deg grip & 8.4 deg heel
    z_top_front = 31.8
    z_top_rear = 31.2
    y_tf = y_front_strap(z_top_front) + 5.8
    y_tr = y_frame_back(z_top_rear) - 4.2

    # Bottom edge angled at 8.4 deg heel (descending slightly toward front strap)
    z_br = -52.2
    y_br = y_frame_back(z_br) - 4.2
    # Solve front-bottom intersection of (y_front_strap(z) + 5.8) with heel line through (y_br, z_br)
    # y_bf = y_front_strap(z_bf) + 5.8, z_bf = z_br - (y_br - y_bf) * TAN_HEEL
    # Approximate cleanly in 2 iterations:
    z_bf = z_br - 31.0 * TAN_HEEL
    for _ in range(3):
        y_bf = y_front_strap(z_bf) + 5.8
        z_bf = z_br - (y_br - y_bf) * TAN_HEEL
    y_bf = y_front_strap(z_bf) + 5.8

    pts = [
        (y_tf + 2.0, z_top_front + 1.5),
        (y_tr - 2.0, z_top_rear + 1.5),
        (y_tr, z_top_rear - 1.5),
        (y_br, z_br + 1.5),
        (y_br - 1.5, z_br),
        (y_bf + 1.5, z_bf),
        (y_bf, z_bf + 1.5),
        (y_tf, z_top_front - 1.5),
    ]

    # Extrude raw slab from inner frame face outward past max_thick
    raw_w = max_thick + 2.0
    x_center = side * (FRAME_HALF_W + raw_w * 0.5)
    slab = extrude_yz(pts, raw_w, x_center)

    # Intersect with R 1.03" longitudinal cylinder parallel to 17.5 deg grip centerline
    # Cylinder center lies inside the grip so its outer crown touches |X| = FRAME_HALF_W + max_thick
    cyl_x = side * (FRAME_HALF_W + max_thick - crown_r)
    y_mid_top = 0.5 * (y_tf + y_tr)
    p_cyl0 = V(cyl_x, y_mid_top - 20.0 * SIN_G, z_top_front + 20.0 * COS_G)
    crown_cyl = _make_cyl_axis(p_cyl0, U_DOWN, crown_r, 140.0)
    try:
        panel = slab.common(crown_cyl)
    except Exception:
        panel = slab

    # Cut 2 bushing through-holes and Ø.295" outer counterbores
    for (sy, sz) in (SCREW_UPPER_YZ, SCREW_LOWER_YZ):
        if side > 0:
            thru = make_cyl_x(FRAME_HALF_W - 0.5, sy, sz, bush_r, max_thick + 2.0)
            cbore = make_cyl_x(FRAME_HALF_W + 3.8, sy, sz, cbore_r, max_thick + 2.0)
        else:
            thru = make_cyl_x(-FRAME_HALF_W - max_thick - 1.5, sy, sz, bush_r, max_thick + 2.0)
            cbore = make_cyl_x(-FRAME_HALF_W - max_thick - 1.5, sy, sz, cbore_r, max_thick - 2.3)
        try:
            panel = panel.cut(thru)
            panel = panel.cut(cbore)
        except Exception:
            pass

    # LH (+X) specific reliefs: top notch for PlungerTube & subtle thumb notch near MagCatch
    if side > 0:
        pt_notch = Part.makeBox(
            max_thick + 3.0,
            PT_LEN + 4.0,
            8.0,
            V(FRAME_HALF_W - 0.5, PT_Y_START - 2.0, PT_Z - 2.8),
        )
        mc_notch = make_cyl_x(
            FRAME_HALF_W - 0.5,
            PIN_MAG_CATCH[0],
            PIN_MAG_CATCH[1],
            4.8,
            max_thick + 3.0,
        )
        try:
            panel = panel.cut(pt_notch)
            panel = panel.cut(mc_notch)
        except Exception:
            pass

    return try_fillet(panel, 0.5)


def _build_stock_screws():
    """Item 45: StockScrews (6019023) — 4x slotted countersunk grip screws (Ø.275" head, Ø.150"x.27" shank)."""
    head_r = 0.275 * IN * 0.5  # 3.4925 mm
    shank_r = 0.150 * IN * 0.5  # 1.905 mm
    shank_len = 0.27 * IN  # 6.858 mm
    slot_w = 0.034 * IN  # 0.8636 mm
    head_h = 2.1

    screws = []
    for side in (-1.0, 1.0):
        for (sy, sz) in (SCREW_UPPER_YZ, SCREW_LOWER_YZ):
            if side > 0:
                x_head_in = FRAME_HALF_W + 3.8
                head = make_cyl_x(x_head_in, sy, sz, head_r, head_h)
                shank = make_cyl_x(x_head_in - shank_len + 0.4, sy, sz, shank_r, shank_len)
                slot = Part.makeBox(
                    1.2,
                    head_r * 2.4,
                    slot_w,
                    V(x_head_in + head_h - 1.0, sy - head_r * 1.2, sz - slot_w * 0.5),
                )
            else:
                x_head_out = -FRAME_HALF_W - 3.8 - head_h
                head = make_cyl_x(x_head_out, sy, sz, head_r, head_h)
                shank = make_cyl_x(x_head_out + head_h - 0.4, sy, sz, shank_r, shank_len)
                slot = Part.makeBox(
                    1.2,
                    head_r * 2.4,
                    slot_w,
                    V(x_head_out - 0.2, sy - head_r * 1.2, sz - slot_w * 0.5),
                )
            s = safe_fuse([head, shank])
            try:
                s = s.cut(slot)
            except Exception:
                pass
            screws.append(s)
    return Part.makeCompound(screws)


def build_parts():
    """Build and return all BOM Items 4-9, 17-21, 38-46 as assembly dicts."""
    return [
        {
            "name": "MainspringHousing",
            "part_no": "5503841",
            "bom_item": 4,
            "shape": _build_msh(),
            "bone": "frame",
            "slot": 0,
            "color": (0.20, 0.21, 0.24),
        },
        {
            "name": "MSHPinRetainer",
            "part_no": "5013213",
            "bom_item": 5,
            "shape": _build_msh_pin_retainer(),
            "bone": "frame",
            "slot": 4,
            "color": (0.48, 0.50, 0.54),
        },
        {
            "name": "Mainspring",
            "part_no": "5013208",
            "bom_item": 6,
            "shape": _build_mainspring(),
            "bone": "mainspring",
            "slot": 3,
            "color": (0.76, 0.62, 0.22),
        },
        {
            "name": "MainspringCap",
            "part_no": "5013209",
            "bom_item": 7,
            "shape": _build_mainspring_cap(),
            "bone": "frame",
            "slot": 4,
            "color": (0.48, 0.50, 0.54),
        },
        {
            "name": "MainspringCapPin",
            "part_no": "BC10091602",
            "bom_item": 8,
            "shape": _build_mainspring_cap_pin(),
            "bone": "frame",
            "slot": 4,
            "color": (0.42, 0.44, 0.48),
        },
        {
            "name": "MSHPin",
            "part_no": "5013212",
            "bom_item": 9,
            "shape": _build_msh_pin(),
            "bone": "frame",
            "slot": 1,
            "color": (0.30, 0.31, 0.34),
        },
        {
            "name": "GripSafety",
            "part_no": "6501828",
            "bom_item": 17,
            "shape": _build_grip_safety(),
            "bone": "grip_safety",
            "slot": 1,
            "color": (0.22, 0.23, 0.26),
        },
        {
            "name": "ThumbSafety",
            "part_no": "5503840",
            "bom_item": 18,
            "shape": _build_thumb_safety(),
            "bone": "safety",
            "slot": 1,
            "color": (0.19, 0.20, 0.22),
        },
        {
            "name": "MagCatch",
            "part_no": "6008609",
            "bom_item": 19,
            "shape": _build_mag_catch(),
            "bone": "mag_catch",
            "slot": 1,
            "color": (0.18, 0.19, 0.22),
        },
        {
            "name": "MagCatchSpring",
            "part_no": "5013217",
            "bom_item": 20,
            "shape": _build_mag_catch_spring(),
            "bone": "mag_catch",
            "slot": 3,
            "color": (0.76, 0.62, 0.22),
        },
        {
            "name": "MagCatchLock",
            "part_no": "5013218",
            "bom_item": 21,
            "shape": _build_mag_catch_lock(),
            "bone": "mag_catch",
            "slot": 4,
            "color": (0.42, 0.44, 0.48),
        },
        {
            "name": "SlideStop",
            "part_no": "6008595",
            "bom_item": 38,
            "shape": _build_slide_stop(),
            "bone": "slide_stop",
            "slot": 1,
            "color": (0.19, 0.20, 0.22),
        },
        {
            "name": "PlungerTube",
            "part_no": "6008594",
            "bom_item": 39,
            "shape": _build_plunger_tube(),
            "bone": "frame",
            "slot": 0,
            "color": (0.22, 0.23, 0.25),
        },
        {
            "name": "SlideStopPlunger",
            "part_no": "5013193",
            "bom_item": 40,
            "shape": _build_slide_stop_plunger(),
            "bone": "frame",
            "slot": 4,
            "color": (0.58, 0.60, 0.64),
        },
        {
            "name": "PlungerSpring",
            "part_no": "5013194",
            "bom_item": 41,
            "shape": _build_plunger_spring(),
            "bone": "frame",
            "slot": 3,
            "color": (0.76, 0.62, 0.22),
        },
        {
            "name": "SafetyLockPlunger",
            "part_no": "5013195",
            "bom_item": 42,
            "shape": _build_safety_lock_plunger(),
            "bone": "frame",
            "slot": 4,
            "color": (0.58, 0.60, 0.64),
        },
        {
            "name": "StockScrewBushings",
            "part_no": "6019022",
            "bom_item": 43,
            "shape": _build_stock_screw_bushings(),
            "bone": "frame",
            "slot": 4,
            "color": (0.50, 0.52, 0.55),
        },
        {
            "name": "StockRH",
            "part_no": "5564062",
            "bom_item": 44,
            "shape": _build_stock_panel(-1.0),
            "bone": "frame",
            "slot": 2,
            "color": (0.42, 0.22, 0.10),
        },
        {
            "name": "StockScrews",
            "part_no": "6019023",
            "bom_item": 45,
            "shape": _build_stock_screws(),
            "bone": "frame",
            "slot": 1,
            "color": (0.16, 0.17, 0.19),
        },
        {
            "name": "StockLH",
            "part_no": "BC10090501",
            "bom_item": 46,
            "shape": _build_stock_panel(1.0),
            "bone": "frame",
            "slot": 2,
            "color": (0.42, 0.22, 0.10),
        },
    ]
