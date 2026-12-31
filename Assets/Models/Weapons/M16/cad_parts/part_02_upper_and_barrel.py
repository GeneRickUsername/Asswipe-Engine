import math
import FreeCAD as App
import Part

from cad_common import (
    V,
    Z_BORE,
    Z_SPLIT,
    Y_REAR_REC,
    Y_FRONT_REC,
    Y_FSB,
    Y_MUZZLE,
    extrude_yz,
    extrude_xz,
    extrude_xy,
    make_cyl_x,
    make_cyl_y,
    make_cyl_z,
    make_cone_y,
    sample_arc,
    try_fillet,
    safe_fuse,
    safe_cut,
)

# Material slots & RGB colors matching M16.yml
SLOT_ALUM = 0
SLOT_STEEL = 1
SLOT_POLY = 2
SLOT_STAINLESS = 3

COL_ALUM = (0.16, 0.17, 0.19)
COL_STEEL = (0.08, 0.08, 0.09)
COL_POLY = (0.05, 0.05, 0.06)
COL_STAINLESS = (0.55, 0.57, 0.62)


def _fa_axis():
    """Return (start_vec, dir_vec, length) for the angled forward assist housing."""
    p0 = V(-13.0, -12.0, 68.0)
    p1 = V(-22.5, 38.0, 64.0)
    diff = p1 - p0
    length = diff.Length
    direction = V(diff.x / length, diff.y / length, diff.z / length)
    return p0, direction, length


def build_upper_receiver():
    """Build M16 upper receiver with integral carry handle, brass deflector, and FA housing."""
    rec_len = Y_REAR_REC - Y_FRONT_REC  # 193.0 mm (-148 .. +45)

    # 1. Main upper receiver body: rectangular lower half + rounded R=16 top + upper spine
    lower_body = Part.makeBox(32.0, rec_len, Z_BORE - Z_SPLIT, V(-16.0, Y_FRONT_REC, Z_SPLIT))
    round_top = make_cyl_y(0.0, Y_FRONT_REC, Z_BORE, 16.0, rec_len)
    top_spine = Part.makeBox(22.0, rec_len, 14.0, V(-11.0, Y_FRONT_REC, 80.0))

    # Front barrel-nut collar / threaded boss
    front_boss = make_cyl_y(0.0, Y_FRONT_REC - 4.0, Z_BORE, 15.2, 10.0)

    # 2. Sculpted brass deflector wedge behind ejection port (-X side, Y = -48 .. -26)
    deflector_pts = [
        (-13.5, -48.0),
        (-26.0, -35.0),
        (-26.0, -29.0),
        (-13.5, -26.0),
    ]
    brass_deflector = extrude_xy(deflector_pts, 22.0, 61.0)
    brass_deflector = try_fillet(brass_deflector, 1.4)

    # 3. Forward assist tubular housing angled back on -X (Y = -12 .. +38, Z ~ 66)
    fa_start, fa_dir, fa_len = _fa_axis()
    fa_housing = Part.makeCylinder(7.6, fa_len, fa_start, fa_dir)
    # Forged gusset web blending FA housing into the receiver side
    fa_gusset_pts = [
        (-13.5, -12.0),
        (-21.5, 36.0),
        (-13.5, 36.0),
    ]
    fa_gusset = extrude_xy(fa_gusset_pts, 12.0, 60.0)

    # 4. Iconic M16 Carry Handle arching over the upper (Y = -132 .. +42, top at Z = 128)
    ch_profile_yz = [
        (-132.0, 88.0),
        (-122.0, 128.0),
        (22.0, 128.0),
        (22.0, 134.0),
        (42.0, 134.0),
        (42.0, 88.0),
    ]
    carry_handle = extrude_yz(ch_profile_yz, 20.0, 0.0)

    # Slightly wider rear sight ear block (Y = +22 .. +42, Z = 118 .. 134)
    rear_ears_block = Part.makeBox(22.0, 20.0, 16.0, V(-11.0, 22.0, 118.0))

    # Fuse all solid receiver features
    upper = safe_fuse([
        lower_body,
        round_top,
        top_spine,
        front_boss,
        brass_deflector,
        fa_housing,
        fa_gusset,
        carry_handle,
        rear_ears_block,
    ])

    # 5. Cut open arch through carry handle (Y = -112 .. +14, Z = 94 .. 115)
    # Rounded corners via small chamfered/arced corner transitions
    r_arch = 5.0
    arch_pts = []
    arch_pts += sample_arc(-112.0 + r_arch, 94.0 + r_arch, r_arch, 180.0, 270.0, 5)
    arch_pts += sample_arc(14.0 - r_arch, 94.0 + r_arch, r_arch, 270.0, 360.0, 5)
    arch_pts += sample_arc(14.0 - r_arch, 115.0 - r_arch, r_arch, 0.0, 90.0, 5)
    arch_pts += sample_arc(-112.0 + r_arch, 115.0 - r_arch, r_arch, 90.0, 180.0, 5)
    arch_cut = extrude_yz(arch_pts, 30.0, 0.0)
    upper = safe_cut(upper, arch_cut)

    # 6. Top sight channel along the carry handle top (Y = -124 .. +24)
    sight_channel = Part.makeBox(9.0, 148.0, 8.0, V(-4.5, -124.0, 123.5))
    upper = safe_cut(upper, sight_channel)

    # 7. Rear sight pocket between protective ears (leaving 5 mm ears at X = +-6 .. +-11)
    rear_sight_pocket = Part.makeBox(12.0, 24.0, 18.0, V(-6.0, 20.0, 119.5))
    upper = safe_cut(upper, rear_sight_pocket)

    # Windage shaft hole through right ear (-X)
    windage_hole = make_cyl_x(-14.0, 30.0, 123.0, 2.5, 28.0)
    upper = safe_cut(upper, windage_hole)

    # 8. Hollow BCG tunnel (diameter 25.5 mm, R = 12.75 mm, centered at Z_BORE = 72)
    bcg_tunnel = make_cyl_y(0.0, Y_FRONT_REC - 8.0, Z_BORE, 12.75, rec_len + 16.0)
    upper = safe_cut(upper, bcg_tunnel)

    # Charging handle clearance channel above BCG tunnel
    ch_slot = Part.makeBox(14.0, rec_len + 16.0, 9.0, V(-7.0, Y_FRONT_REC - 8.0, 81.5))
    upper = safe_cut(upper, ch_slot)

    # 9. Right-side (-X) ejection port opening (Y = -125 .. -55, Z = 64 .. 84)
    ej_port = Part.makeBox(22.0, 70.0, 20.0, V(-24.0, -125.0, 64.0))
    upper = safe_cut(upper, ej_port)

    # 10. Forward assist plunger bore at the rear of the FA housing
    fa_bore_start = fa_start + fa_dir * (fa_len - 18.0)
    fa_bore = Part.makeCylinder(5.2, 22.0, fa_bore_start, fa_dir)
    upper = safe_cut(upper, fa_bore)

    return upper


def build_rear_sight():
    """Build flip aperture peep sight + right-side windage drum at (Y = +30, Z = +127.5)."""
    # Sight carrier base nestled between rear ears
    base = Part.makeBox(11.0, 12.0, 7.5, V(-5.5, 24.0, 119.0))

    # Vertical peep aperture leaf centered at Y = +30, Z = +127.5
    vert_leaf = Part.makeBox(9.0, 3.0, 10.5, V(-4.5, 28.5, 122.0))
    # Folded secondary flip leaf (L-shaped)
    horiz_leaf = Part.makeBox(8.5, 6.5, 2.2, V(-4.25, 22.5, 122.0))

    # Windage shaft running through rear ears
    windage_shaft = make_cyl_x(-16.5, 30.0, 123.0, 2.2, 24.0)

    # Right-side (-X) windage adjustment drum
    windage_drum = make_cyl_x(-18.5, 30.0, 123.0, 5.2, 6.0)
    windage_drum = try_fillet(windage_drum, 0.7)

    sight = safe_fuse([base, vert_leaf, horiz_leaf, windage_shaft, windage_drum])

    # Peephole centered at (0, 30.0, 127.5)
    peep_cut = make_cyl_y(0.0, 25.0, 127.5, 1.8, 10.0)
    sight = safe_cut(sight, peep_cut)

    # Subtle radial grip notches on the windage drum
    for k in range(6):
        ang = math.radians(k * 60.0)
        ny = 30.0 + 5.2 * math.cos(ang)
        nz = 123.0 + 5.2 * math.sin(ang)
        notch = make_cyl_x(-19.0, ny, nz, 0.65, 7.0)
        sight = safe_cut(sight, notch)

    return sight


def build_forward_assist():
    """Build round/teardrop thumb plunger button protruding from FA housing at (Y = +40, Z = 64)."""
    fa_start, fa_dir, fa_len = _fa_axis()

    # Plunger stem inside the FA housing bore
    stem_start = fa_start + fa_dir * (fa_len - 14.0)
    stem = Part.makeCylinder(4.6, 15.5, stem_start, fa_dir)

    # Protruding thumb cap centered near (-22.9, 40.0, 63.8)
    cap_start = fa_start + fa_dir * (fa_len - 0.5)
    cap = Part.makeCylinder(7.2, 6.0, cap_start, fa_dir)

    # Slight teardrop cheek lobe toward +X for classic M16 silhouette
    lobe_start = cap_start + V(3.0, 0.0, 0.0)
    lobe = Part.makeCylinder(5.8, 5.6, lobe_start, fa_dir)

    plunger = safe_fuse([stem, cap, lobe])
    plunger = try_fillet(plunger, 0.9)
    return plunger


def build_dust_cover():
    """Build rectangular ejection port cover hinged open downward on -X."""
    # Main plate: Y = -124 .. -56 (68 mm), Z = 52 .. 64 (12 mm), centered at X = -17.5
    plate = Part.makeBox(2.2, 68.0, 12.0, V(-18.6, -124.0, 52.0))
    plate = try_fillet(plate, 0.4)

    # Top hinge rod along Z = 64.0
    hinge_rod = make_cyl_y(-17.5, -126.0, 64.0, 1.5, 72.0)

    # Raised center detent latch boss
    latch_boss = Part.makeBox(2.2, 9.0, 4.5, V(-19.6, -94.5, 53.0))
    latch_boss = try_fillet(latch_boss, 0.5)

    return safe_fuse([plate, hinge_rod, latch_boss])


def build_barrel():
    """Build 20-inch rifle barrel (Y = -510 .. -135) with A2 Birdcage Flash Hider (Y = -546 .. -506)."""
    # Chamber / barrel extension: diameter 25 mm (R = 12.5), Y = -160 .. -135
    chamber = make_cyl_y(0.0, -160.0, Z_BORE, 12.5, 25.0)

    # Taper from chamber to under-handguard profile: Y = -180 .. -160
    taper = make_cone_y(0.0, -180.0, Z_BORE, 9.5, 12.5, 20.0)

    # Under-handguard barrel profile: diameter 19 mm (R = 9.5), Y = -468 .. -180
    mid_barrel = make_cyl_y(0.0, -468.0, Z_BORE, 9.5, 288.0)

    # Forward barrel ahead of FSB: diameter 18 mm (R = 9.0), Y = -510 .. -468
    fwd_barrel = make_cyl_y(0.0, -510.0, Z_BORE, 9.0, 42.0)

    # A2 Birdcage Flash Hider: Y = -546 .. -506, diameter 22 mm (R = 11.0)
    crush_washer = make_cyl_y(0.0, -512.0, Z_BORE, 10.2, 6.0)
    birdcage_body = make_cyl_y(0.0, Y_MUZZLE, Z_BORE, 11.0, 36.0)  # -546 .. -510
    birdcage_body = try_fillet(birdcage_body, 0.8)

    barrel = safe_fuse([
        chamber,
        taper,
        mid_barrel,
        fwd_barrel,
        crush_washer,
        birdcage_body,
    ])

    # Flash hider expanded interior bore (Y = -548 .. -514, R = 7.4 mm)
    fh_cavity = make_cyl_y(0.0, Y_MUZZLE - 2.0, Z_BORE, 7.4, 34.0)
    barrel = safe_cut(barrel, fh_cavity)

    # 5 radial compensator slots on upper half of A2 birdcage (bottom solid to prevent dust kickup)
    slot_angles_deg = [30.0, 60.0, 90.0, 120.0, 150.0]
    for ang_deg in slot_angles_deg:
        # Build a radial cutter box centered in X, extending along +Z from Z_BORE, then rotate around Y
        slot = Part.makeBox(3.4, 18.0, 15.0, V(-1.7, Y_MUZZLE + 6.0, Z_BORE))
        slot.rotate(V(0.0, Y_MUZZLE + 15.0, Z_BORE), V(0.0, 1.0, 0.0), ang_deg - 90.0)
        barrel = safe_cut(barrel, slot)

    # Hollow 5.56 mm bore (R = 2.8 mm) running all the way through
    bore = make_cyl_y(0.0, Y_MUZZLE - 2.0, Z_BORE, 2.8, 416.0)
    barrel = safe_cut(barrel, bore)

    return barrel


def build_gas_tube():
    """Build stainless steel gas tube (diameter 4.6 mm, Z = 91.5, Y = -452 .. -140)."""
    return make_cyl_y(0.0, Y_FSB, 91.5, 2.3, -140.0 - Y_FSB)


def _handguard_section_wire(y_pos, half_w, half_h, inset=0.0):
    """Create a closed triangular-rounded M16A1/A2 handguard cross-section wire in XZ."""
    hw = max(6.0, half_w - inset)
    hh = max(6.0, half_h - inset)
    z0 = Z_BORE

    # 12-point symmetric triangular-oval profile:
    # broader lower flanks tapering gently toward a rounded top ridge
    pts_xz = [
        (0.0, z0 + hh),                 # Top center
        (hw * 0.42, z0 + hh * 0.90),    # Top-left shoulder
        (hw * 0.78, z0 + hh * 0.48),    # Upper-left flank
        (hw * 1.00, z0 - hh * 0.12),    # Widest lower-left belly
        (hw * 0.88, z0 - hh * 0.68),    # Lower-left chine
        (hw * 0.44, z0 - hh * 0.96),    # Bottom-left corner
        (0.0, z0 - hh),                 # Bottom center
        (-hw * 0.44, z0 - hh * 0.96),   # Bottom-right corner
        (-hw * 0.88, z0 - hh * 0.68),   # Lower-right chine
        (-hw * 1.00, z0 - hh * 0.12),   # Widest lower-right belly
        (-hw * 0.78, z0 + hh * 0.48),   # Upper-right flank
        (-hw * 0.42, z0 + hh * 0.90),   # Top-right shoulder
    ]
    vecs = [V(x, y_pos, z) for (x, z) in pts_xz]
    vecs.append(vecs[0])
    return Part.makePolygon(vecs)


def build_handguard():
    """Build iconic M16A1/A2 full-length rifle handguard with delta ring and front cap."""
    y_front = -432.0
    y_rear = -162.0

    # 1. Outer tapered triangular-rounded shell:
    #    Rear: 54 mm wide x 60 mm tall; Front: 42 mm wide x 48 mm tall
    w_front_out = _handguard_section_wire(y_front, 21.0, 24.0, inset=0.0)
    w_rear_out = _handguard_section_wire(y_rear, 27.0, 30.0, inset=0.0)
    shell = Part.makeLoft([w_front_out, w_rear_out], True, True)

    # 2. Tapered delta ring at Y = -165 .. -145
    delta_ring = make_cone_y(0.0, -165.0, Z_BORE, 24.5, 19.5, 20.0)

    # 3. Front handguard retaining cap at Y = -435 .. -428
    cap_front = _handguard_section_wire(-435.0, 21.8, 24.8, inset=0.0)
    cap_rear = _handguard_section_wire(-428.0, 21.8, 24.8, inset=0.0)
    front_cap = Part.makeLoft([cap_front, cap_rear], True, True)

    hg = safe_fuse([shell, delta_ring, front_cap])

    # 4. Hollow interior clearing the barrel (R = 9.5) and gas tube (Z = 91.5)
    w_front_in = _handguard_section_wire(y_front + 1.5, 21.0, 24.0, inset=4.8)
    w_rear_in = _handguard_section_wire(y_rear - 1.5, 27.0, 30.0, inset=4.8)
    cavity = Part.makeLoft([w_front_in, w_rear_in], True, True)
    hg = safe_cut(hg, cavity)

    # Clear barrel & gas-tube passages through the front cap and rear delta ring
    barrel_clear = make_cyl_y(0.0, -440.0, Z_BORE, 14.2, 300.0)
    gas_clear = make_cyl_y(0.0, -440.0, 91.5, 4.5, 300.0)
    hg = safe_cut(hg, barrel_clear)
    hg = safe_cut(hg, gas_clear)

    # 5. Cooling vent slots along the top ridge (9 slots from Y = -408 to -192)
    for i in range(9):
        yc = -408.0 + i * 27.0
        vent = Part.makeBox(7.0, 13.0, 18.0, V(-3.5, yc - 6.5, 88.0))
        hg = safe_cut(hg, vent)

    # 6. Stylized A2 ribbed grip flutes along left & right sides (following taper)
    for i in range(11):
        yc = -406.0 + i * 22.0
        t = (yc - y_front) / (y_rear - y_front)
        hw = 21.0 + (27.0 - 21.0) * t
        rib_l = Part.makeBox(6.0, 4.0, 24.0, V(hw - 1.6, yc - 2.0, 58.0))
        rib_r = Part.makeBox(6.0, 4.0, 24.0, V(-(hw - 1.6) - 6.0, yc - 2.0, 58.0))
        hg = safe_cut(hg, rib_l)
        hg = safe_cut(hg, rib_r)

    return hg


def build_front_sight_base():
    """Build iconic M16 A-Frame Front Sight Tower (Y = -468 .. -432) with post at (0, -452, 130)."""
    # 1. Barrel clamp rings around Z_BORE = 72
    rear_ring = make_cyl_y(0.0, -444.0, Z_BORE, 12.8, 12.0)   # Y = -444 .. -432
    front_ring = make_cyl_y(0.0, -468.0, Z_BORE, 12.8, 12.0)  # Y = -468 .. -456

    # Bridges connecting the two clamp rings (lower & upper gas block)
    lower_bridge = Part.makeBox(15.0, 36.0, 16.0, V(-7.5, -468.0, 56.0))
    upper_bridge = Part.makeBox(13.0, 36.0, 23.0, V(-6.5, -468.0, 72.0))

    # 2. A-Frame triangle tower sweeping up to sight deck at Z = 123
    aframe_yz = [
        (-433.0, 80.0),
        (-446.5, 123.5),
        (-457.5, 123.5),
        (-467.0, 80.0),
    ]
    aframe_tower = extrude_yz(aframe_yz, 10.5, 0.0)

    # 3. Protective front sight ears flanking (0, -452, 130) up to Z = 134
    #    Tapered slightly in YZ and flanking X = +-4.5 .. +-7.5
    ear_yz = [
        (-457.5, 120.0),
        (-455.5, 134.0),
        (-448.5, 134.0),
        (-446.5, 120.0),
    ]
    left_ear = extrude_yz(ear_yz, 3.0, 6.0)
    right_ear = extrude_yz(ear_yz, 3.0, -6.0)

    # 4. Central front sight post with tip at (0, -452, 130.0)
    post_base = make_cyl_z(0.0, Y_FSB, 120.0, 2.2, 5.5)
    post_tip = Part.makeBox(1.8, 1.8, 5.5, V(-0.9, Y_FSB - 0.9, 124.5))  # Top at Z = 130.0

    # 5. Bayonet lug below barrel (Z = 44 .. 59)
    bayo_stem = Part.makeBox(10.0, 16.0, 12.0, V(-5.0, -462.0, 48.0))
    bayo_rail = Part.makeBox(14.0, 20.0, 5.0, V(-7.0, -464.0, 44.0))

    # 6. Front sling swivel loop below rear ring (Z = 37 .. 58)
    swivel_lug = Part.makeBox(7.0, 10.0, 10.0, V(-3.5, -443.0, 49.0))
    swivel_outer = extrude_xz(
        [
            (-9.0, 50.0),
            (-9.0, 37.0),
            (9.0, 37.0),
            (9.0, 50.0),
        ],
        4.0,
        -440.0,
    )
    swivel_inner = extrude_xz(
        [
            (-5.5, 47.0),
            (-5.5, 40.5),
            (5.5, 40.5),
            (5.5, 47.0),
        ],
        8.0,
        -442.0,
    )
    swivel_loop = safe_cut(swivel_outer, swivel_inner)
    swivel_loop = try_fillet(swivel_loop, 0.8)

    fsb = safe_fuse([
        rear_ring,
        front_ring,
        lower_bridge,
        upper_bridge,
        aframe_tower,
        left_ear,
        right_ear,
        post_base,
        post_tip,
        bayo_stem,
        bayo_rail,
        swivel_lug,
        swivel_loop,
    ])

    # 7. Cut iconic open triangle window through A-frame (above gas tube Z = 91.5)
    tri_window_yz = [
        (-458.0, 96.0),
        (-443.0, 96.0),
        (-452.0, 116.5),
    ]
    tri_cut = extrude_yz(tri_window_yz, 18.0, 0.0)
    fsb = safe_cut(fsb, tri_cut)

    # 8. Cut barrel channel cleanly through clamp rings (R = 9.52 mm)
    barrel_hole = make_cyl_y(0.0, -472.0, Z_BORE, 9.52, 44.0)
    fsb = safe_cut(fsb, barrel_hole)

    return fsb


def build_parts():
    """Return list of M16 upper receiver & barrel assembly parts."""
    return [
        {
            "name": "UpperReceiver",
            "shape": build_upper_receiver(),
            "bone": "frame",
            "slot": SLOT_ALUM,
            "color": COL_ALUM,
        },
        {
            "name": "RearSight",
            "shape": build_rear_sight(),
            "bone": "frame",
            "slot": SLOT_STEEL,
            "color": COL_STEEL,
        },
        {
            "name": "ForwardAssist",
            "shape": build_forward_assist(),
            "bone": "frame",
            "slot": SLOT_STEEL,
            "color": COL_STEEL,
        },
        {
            "name": "DustCover",
            "shape": build_dust_cover(),
            "bone": "frame",
            "slot": SLOT_STEEL,
            "color": COL_STEEL,
        },
        {
            "name": "Barrel",
            "shape": build_barrel(),
            "bone": "frame",
            "slot": SLOT_STEEL,
            "color": COL_STEEL,
        },
        {
            "name": "GasTube",
            "shape": build_gas_tube(),
            "bone": "frame",
            "slot": SLOT_STAINLESS,
            "color": COL_STAINLESS,
        },
        {
            "name": "Handguard",
            "shape": build_handguard(),
            "bone": "frame",
            "slot": SLOT_POLY,
            "color": COL_POLY,
        },
        {
            "name": "FrontSightBase",
            "shape": build_front_sight_base(),
            "bone": "frame",
            "slot": SLOT_STEEL,
            "color": COL_STEEL,
        },
    ]
