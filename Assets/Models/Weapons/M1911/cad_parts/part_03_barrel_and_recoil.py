import math
import FreeCAD as App
import Part

from cad_common import (
    IN,
    V,
    Y_X,
    Z_Y,
    Z_B,
    Z_R,
    Y_REAR,
    PIN_SLIDE_STOP,
    extrude_yz,
    extrude_xz,
    make_cyl_x,
    make_cyl_y,
    make_cone_y,
    sample_arc,
    make_helix_spring,
    try_chamfer,
    safe_fuse,
)

# =====================================================================
# M1911-A1 REDUX — BARREL & RECOIL ASSEMBLY (Rio Benson ©2012)
# BOM Items 31-37 & Item 47 (Pages 10, 11, 12, 34, 35, 52, 56)
# =====================================================================

Y_FRONT = Y_REAR - 7.80 * IN          # -154.07 mm = Slide muzzle face
Y_MUZZLE = Y_FRONT - 1.50             # -155.57 mm = Barrel muzzle face
BARREL_OAL = 5.031 * IN               #  127.79 mm = Overall barrel length
Y_BARREL_REAR = Y_MUZZLE + BARREL_OAL #  -27.78 mm = Rear tip of barrel hood

# Upper barrel link pin center (0.278" vertically above slide stop pin)
Z_LUG_PIN = PIN_SLIDE_STOP[1] + 0.278 * IN  # 42.61 mm


def _revolve_profile_y(pts_yr, cz):
    """Revolve a closed 2D profile of (y, r) points around axis (0, Y, cz)."""
    vecs = [V(0.0, y, cz + r) for (y, r) in pts_yr]
    if (vecs[0] - vecs[-1]).Length > 1e-6:
        vecs.append(vecs[0])
    wire = Part.makePolygon(vecs)
    face = Part.Face(wire)
    return face.revolve(V(0.0, 0.0, cz), V(0.0, 1.0, 0.0), 360.0)


def _build_barrel():
    """Item 31: Barrel (7791193) — Benson pp. 10-12."""
    r_muzzle = 0.580 * IN * 0.5       # 7.366 mm
    r_chamber = 0.696 * IN * 0.5      # 8.839 mm
    r_bore = 0.450 * IN * 0.5         # 5.715 mm
    r_ch_id = 0.474 * IN * 0.5        # 6.020 mm

    # Rear breech face sits 0.116" forward of the hood rear tip so the
    # cartridge rim seats cleanly under the upper barrel hood.
    hood_protrusion = 0.116 * IN      # 2.946 mm
    y_breech = Y_BARREL_REAR - hood_protrusion  # -30.73 mm

    # 1. Main muzzle tube (Ø 0.580") from muzzle to rear breech face
    tube_len = y_breech - Y_MUZZLE
    tube = make_cyl_y(0.0, Y_MUZZLE, Z_B, r_muzzle, tube_len)

    # 2. Smooth rear chamber body (Ø 0.696") from just ahead of rib 1 to breech
    # Locking ribs are centered at 1.152", 1.476", 1.801" from Y_BARREL_REAR,
    # each 0.176" wide. Smooth chamber ends at 1.000" from rear.
    y_chamber_front = Y_BARREL_REAR - 1.000 * IN
    chamber_cyl = make_cyl_y(
        0.0, y_chamber_front, Z_B, r_chamber, y_breech - y_chamber_front
    )

    # 3. Three radial upper locking ribs (Ø 0.696", 0.176" wide)
    rib_w = 0.176 * IN                # 4.470 mm
    rib_offsets = (1.152 * IN, 1.476 * IN, 1.801 * IN)
    # Intersect each rib cylinder with an upper box so ribs occupy upper arc
    rib_mask = Part.makeBox(
        r_chamber * 2.4,
        2.20 * IN,
        r_chamber * 1.4,
        V(-r_chamber * 1.2, Y_BARREL_REAR - 2.15 * IN, Z_B - 0.5),
    )
    ribs = []
    for off in rib_offsets:
        y_rib_start = Y_BARREL_REAR - off - rib_w * 0.5
        rib_cyl = make_cyl_y(0.0, y_rib_start, Z_B, r_chamber, rib_w)
        ribs.append(rib_cyl.common(rib_mask))

    # 4. Rear chamber hood (0.362" wide x 0.369" long at top of breech)
    hood_w = 0.362 * IN               # 9.195 mm
    hood_len = 0.369 * IN             # 9.373 mm
    hood_box = Part.makeBox(
        hood_w,
        hood_len,
        r_chamber + 1.0,
        V(-hood_w * 0.5, Y_BARREL_REAR - hood_len, Z_B + 0.5),
    )
    hood_od = make_cyl_y(
        0.0, Y_BARREL_REAR - hood_len - 0.5, Z_B, r_chamber, hood_len + 1.0
    )
    hood = hood_box.common(hood_od)

    # 5. Lower standing lugs (Y_X - 10 .. Y_X + 10, Z = Z_B - 0.659*IN .. Z_B)
    lug_w = 0.362 * IN                # 9.195 mm
    z_lug_bot = Z_B - 0.659 * IN      # 36.36 mm
    y_lug_f = Y_X - 10.0              # -51.50 mm
    y_lug_r = Y_X + 10.0              # -31.50 mm
    # Sculpted YZ profile: vertical front/rear with slight cam bevel at front-bottom
    lug_pts_yz = [
        (y_lug_f, Z_B),
        (y_lug_f, z_lug_bot + 3.5),
        (y_lug_f + 3.0, z_lug_bot),
        (y_lug_r - 2.0, z_lug_bot),
        (y_lug_r, z_lug_bot + 2.5),
        (y_lug_r, Z_B),
    ]
    lugs = extrude_yz(lug_pts_yz, lug_w, 0.0)

    barrel = safe_fuse([tube, chamber_cyl, hood, lugs] + ribs)

    # 6. Central barrel-link slot in lower standing lugs (0.154" wide)
    slot_w = 0.154 * IN               # 3.912 mm
    # Top of slot stays cleanly below chamber bore (Z_B - r_ch_id = 47.08 mm)
    # while clearing BarrelLink outer radius (42.61 + 3.96 = 46.57 mm).
    z_slot_top = 46.80
    link_slot = Part.makeBox(
        slot_w,
        24.0,
        z_slot_top - (z_lug_bot - 2.0),
        V(-slot_w * 0.5, Y_X - 12.0, z_lug_bot - 2.0),
    )
    barrel = barrel.cut(link_slot)

    # 7. Cross-hole Ø 0.156" through standing lugs at (Y_X, Z_LUG_PIN)
    lug_pin_hole = make_cyl_x(
        -lug_w * 0.5 - 2.0, Y_X, Z_LUG_PIN, 0.156 * IN * 0.5, lug_w + 4.0
    )
    barrel = barrel.cut(lug_pin_hole)

    # 8. True .45 ACP bore (Ø 0.450") + chamber (Ø 0.474", 0.790" deep)
    bore_cut = make_cyl_y(
        0.0, Y_MUZZLE - 1.0, Z_B, r_bore, BARREL_OAL + 2.0
    )
    chamber_depth = 0.790 * IN        # 20.066 mm
    y_ch_start = y_breech - chamber_depth
    chamber_cut = make_cyl_y(
        0.0, y_ch_start, Z_B, r_ch_id, (Y_BARREL_REAR + 1.5) - y_ch_start
    )
    # 9. Angled feed ramp (R 0.438") scooped at lower breech mouth
    ramp_r = 0.438 * IN               # 11.125 mm
    ramp_axis = V(0.0, math.sin(math.radians(31.5)), -math.cos(math.radians(31.5)))
    ramp_base = V(0.0, y_breech - 2.2, Z_B - r_ch_id + 9.2)
    ramp_cyl = Part.makeCylinder(ramp_r, 14.0, ramp_base, ramp_axis)
    ramp_mask = Part.makeBox(
        10.5,
        8.0,
        8.0,
        V(-5.25, y_breech - 5.5, Z_B - r_ch_id - 4.5),
    )
    feed_ramp_cut = ramp_cyl.common(ramp_mask)

    # Subtle muzzle crown bevel at Y_MUZZLE
    crown_cut = make_cone_y(0.0, Y_MUZZLE - 0.5, Z_B, r_bore + 1.0, r_bore, 1.0)

    barrel = barrel.cut(bore_cut).cut(chamber_cut).cut(feed_ramp_cut).cut(crown_cut)
    return barrel


def _build_barrel_bushing():
    """Item 32: Barrel Bushing (6008596) — Benson p. 11."""
    y_front = Y_FRONT - 1.50          # -155.57 mm
    y_back = Y_FRONT + 0.83 * IN      # -132.99 mm
    sleeve_len = y_back - y_front
    flange_t = 0.091 * IN             # 2.311 mm

    r_od = 0.696 * IN * 0.5           # 8.839 mm
    r_id = 0.581 * IN * 0.5           # 7.379 mm
    r_flange = 9.60                   # Slightly proud front collar around barrel
    r_skirt_cut = 0.197 * IN          # 5.004 mm lower arc over recoil plug nose

    # Main cylindrical sleeve
    sleeve = make_cyl_y(0.0, y_front, Z_B, r_od, sleeve_len)

    # Front flange + downward recoil-plug retaining skirt in XZ plane
    # Upper collar arc around (0, Z_B) transitioning down to skirt at Z_R
    skirt_half_w = 6.75               # Covers Ø 0.4985" (R=6.33 mm) recoil plug
    flange_pts = []
    # Upper arc around barrel center from -20 deg to +200 deg
    flange_pts.extend(sample_arc(0.0, Z_B, r_flange, -15.0, 195.0, steps=24))
    # Left skirt edge down to Z_R
    flange_pts.append((-skirt_half_w, Z_B - 4.0))
    flange_pts.append((-skirt_half_w, Z_R + 0.2))
    # Lower retaining arc (R 0.197") concave over top half of recoil plug nose
    flange_pts.extend(sample_arc(0.0, Z_R, r_skirt_cut, 180.0, 0.0, steps=16))
    # Right skirt edge back up
    flange_pts.append((skirt_half_w, Z_R + 0.2))
    flange_pts.append((skirt_half_w, Z_B - 4.0))

    flange = extrude_xz(flange_pts, flange_t, y_front)
    bushing = safe_fuse([sleeve, flange])

    # Central bore Ø 0.581" for barrel muzzle
    bore = make_cyl_y(0.0, y_front - 1.0, Z_B, r_id, sleeve_len + 2.0)
    bushing = bushing.cut(bore)
    return bushing


def _build_barrel_link():
    """Item 33: Barrel Link (7267771) — Benson p. 12."""
    thick = 0.136 * IN                # 3.454 mm
    x0 = -thick * 0.5

    y_c = PIN_SLIDE_STOP[0]           # -41.50 mm
    z_bot = PIN_SLIDE_STOP[1]         #  35.55 mm
    z_top = Z_LUG_PIN                 #  42.61 mm (0.278" above z_bot)

    r_bot_od = 0.184 * IN             # 4.674 mm
    r_bot_id = 0.2045 * IN * 0.5      # 2.597 mm
    r_top_od = 0.156 * IN             # 3.962 mm
    r_top_id = 0.1565 * IN * 0.5      # 1.988 mm

    c_bot = make_cyl_x(x0, y_c, z_bot, r_bot_od, thick)
    c_top = make_cyl_x(x0, y_c, z_top, r_top_od, thick)
    link = safe_fuse([c_bot, c_top])

    hole_bot = make_cyl_x(x0 - 1.0, y_c, z_bot, r_bot_id, thick + 2.0)
    hole_top = make_cyl_x(x0 - 1.0, y_c, z_top, r_top_id, thick + 2.0)
    link = link.cut(hole_bot).cut(hole_top)
    return link


def _build_barrel_link_pin():
    """Item 34: Barrel Link Pin (5013199) — Benson p. 12."""
    pin_r = 0.1555 * IN * 0.5         # 1.975 mm
    pin_l = 0.358 * IN                # 9.093 mm
    chamfer = 0.01 * IN               # 0.254 mm

    pin = make_cyl_x(-pin_l * 0.5, Y_X, Z_LUG_PIN, pin_r, pin_l)
    pin = try_chamfer(pin, chamfer)
    return pin


def _build_recoil_plug():
    """Item 35: Recoil Spring Plug (5013201) — Benson p. 34."""
    y_front = Y_FRONT - 0.50          # -154.57 mm
    oal = 1.52 * IN                   # 38.608 mm
    y_back = y_front + oal            # -115.96 mm

    r_od = 0.4985 * IN * 0.5          # 6.331 mm
    r_nose = 0.392 * IN * 0.5         # 4.978 mm
    r_id = 0.448 * IN * 0.5           # 5.690 mm
    bore_depth = 1.34 * IN            # 34.036 mm
    nose_len = 0.08 * IN              # 2.032 mm (leaves 0.10" closed front wall)
    y_bore_front = y_back - bore_depth

    # Revolved profile ensures clean manifold wall + stepped nose
    pts_yr = [
        (y_front, 0.0),
        (y_front, r_nose - 0.3),
        (y_front + 0.3, r_nose),
        (y_front + nose_len, r_nose),
        (y_front + nose_len, r_od),
        (y_back - 0.3, r_od),
        (y_back, r_od - 0.3),
        (y_back, r_id),
        (y_bore_front, r_id),
        (y_bore_front, 0.0),
    ]
    return _revolve_profile_y(pts_yr, Z_R)


def _build_recoil_spring():
    """Item 36: Recoil Spring (5013200) — Benson p. 34."""
    p0 = V(0.0, -151.50, Z_R)
    p1 = V(0.0, -57.00, Z_R)
    return make_helix_spring(p0, p1, radius=4.91, wire_r=0.55, turns=24, ccw=True)


def _build_recoil_guide():
    """Item 37: Recoil Spring Guide (6008597) — Benson p. 35."""
    y_flange_front = -55.00
    flange_t = 0.095 * IN             # 2.413 mm
    rod_len = 1.745 * IN              # 44.323 mm
    rod_r = 0.336 * IN * 0.5          # 4.267 mm

    # Guide rod extending forward from Y = -55.0 to Y = -99.32
    y_rod_tip = y_flange_front - rod_len
    rod_pts = [
        (y_rod_tip, 0.0),
        (y_rod_tip, rod_r - 0.6),
        (y_rod_tip + 0.6, rod_r),
        (y_flange_front + 0.5, rod_r),
        (y_flange_front + 0.5, 0.0),
    ]
    rod = _revolve_profile_y(rod_pts, Z_R)

    # Sculpted saddle flange at Y = -55.0 (0.624" wide x 0.655" tall x 0.095" thick)
    flange_w = 0.624 * IN             # 15.850 mm
    flange_h = 0.655 * IN             # 16.637 mm
    half_w = flange_w * 0.5           #  7.925 mm
    z_bot = Z_R - 0.255 * IN          # 30.49 mm
    z_top = z_bot + flange_h          # 47.13 mm

    # Lower rounded bottom + vertical sides up to z_top
    r_bot = 6.0
    flange_pts = []
    flange_pts.extend(sample_arc(0.0, z_bot + r_bot, r_bot, 200.0, 340.0, steps=14))
    flange_pts.append((half_w, z_bot + r_bot + 1.5))
    flange_pts.append((half_w, z_top))
    flange_pts.append((-half_w, z_top))
    flange_pts.append((-half_w, z_bot + r_bot + 1.5))

    flange = extrude_xz(flange_pts, flange_t, y_flange_front)

    # Upper R 0.36" barrel bed cutout centered on barrel bore axis (0, Z_B)
    r_bed = 0.36 * IN                 # 9.144 mm
    bed_cut = make_cyl_y(0.0, y_flange_front - 1.0, Z_B, r_bed, flange_t + 2.0)
    flange = flange.cut(bed_cut)

    return safe_fuse([rod, flange])


def _build_chamber_case():
    """Item 47a: .45 ACP Reference Cartridge Case — Benson p. 52/56."""
    y_mouth = -51.50
    y_base = -28.70                   # 22.80 mm (~0.898" OAL)
    r_od = 0.473 * IN * 0.5           # 6.007 mm
    r_groove = 0.406 * IN * 0.5       # 5.156 mm
    r_mouth_id = 0.451 * IN * 0.5     # 5.728 mm
    r_primer = 2.66

    pts_yr = [
        (y_mouth + 2.0, 0.0),
        (y_mouth + 2.0, r_mouth_id),
        (y_mouth, r_mouth_id),
        (y_mouth, r_od),
        (y_base - 3.60, r_od),
        (y_base - 2.75, r_groove),
        (y_base - 1.25, r_groove),
        (y_base - 1.15, r_od),
        (y_base - 0.15, r_od),
        (y_base, r_od - 0.15),
        (y_base, r_primer),
        (y_base - 0.30, r_primer),
        (y_base - 0.30, 0.0),
    ]
    return _revolve_profile_y(pts_yr, Z_B)


def _build_chamber_bullet():
    """Item 47b: .45 ACP Reference FMJ Round-Nose Bullet — Benson p. 52/56."""
    y_tip = -61.50
    y_base = -51.00
    y_ogive_end = -54.50              # 7.0 mm elliptical round-nose ogive
    r_bullet = 0.451 * IN * 0.5       # 5.728 mm

    ogive_len = y_ogive_end - y_tip   # 7.0 mm
    pts_yr = [(y_tip, 0.0)]
    steps = 16
    for i in range(1, steps + 1):
        theta = (math.pi * 0.5) * (i / float(steps))
        y = y_ogive_end - ogive_len * math.cos(theta)
        r = r_bullet * math.sin(theta)
        pts_yr.append((y, r))
    pts_yr.append((y_base, r_bullet))
    pts_yr.append((y_base, 0.0))

    return _revolve_profile_y(pts_yr, Z_B)


def build_parts():
    """Build BOM Items 31-37 and Item 47 (Barrel, Bushing, Link, Recoil, .45 ACP)."""
    return [
        {
            "name": "Barrel",
            "part_no": "7791193",
            "bom_item": 31,
            "shape": _build_barrel(),
            "bone": "barrel",
            "slot": 1,
            "color": (0.62, 0.64, 0.68),
        },
        {
            "name": "BarrelBushing",
            "part_no": "6008596",
            "bom_item": 32,
            "shape": _build_barrel_bushing(),
            "bone": "barrel",
            "slot": 1,
            "color": (0.30, 0.31, 0.34),
        },
        {
            "name": "BarrelLink",
            "part_no": "7267771",
            "bom_item": 33,
            "shape": _build_barrel_link(),
            "bone": "barrel_link",
            "slot": 4,
            "color": (0.55, 0.57, 0.60),
        },
        {
            "name": "BarrelLinkPin",
            "part_no": "5013199",
            "bom_item": 34,
            "shape": _build_barrel_link_pin(),
            "bone": "barrel_link",
            "slot": 4,
            "color": (0.45, 0.46, 0.49),
        },
        {
            "name": "RecoilPlug",
            "part_no": "5013201",
            "bom_item": 35,
            "shape": _build_recoil_plug(),
            "bone": "recoil_plug",
            "slot": 1,
            "color": (0.26, 0.27, 0.30),
        },
        {
            "name": "RecoilSpring",
            "part_no": "5013200",
            "bom_item": 36,
            "shape": _build_recoil_spring(),
            "bone": "recoil_spring",
            "slot": 3,
            "color": (0.76, 0.62, 0.22),
        },
        {
            "name": "RecoilGuide",
            "part_no": "6008597",
            "bom_item": 37,
            "shape": _build_recoil_guide(),
            "bone": "recoil_guide",
            "slot": 1,
            "color": (0.52, 0.54, 0.58),
        },
        {
            "name": "ChamberCase",
            "part_no": "45ACP-CASE",
            "bom_item": 47,
            "shape": _build_chamber_case(),
            "bone": "round",
            "slot": 3,
            "color": (0.84, 0.68, 0.24),
        },
        {
            "name": "ChamberBullet",
            "part_no": "45ACP-BULLET",
            "bom_item": 47,
            "shape": _build_chamber_bullet(),
            "bone": "round.bullet",
            "slot": 4,
            "color": (0.76, 0.42, 0.20),
        },
    ]
