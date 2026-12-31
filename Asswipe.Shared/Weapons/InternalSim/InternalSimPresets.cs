using System.Numerics;

namespace Asswipe.Shared.Weapons.InternalSim;

/// <summary>
/// Physically modeled multi-plane 2D internal rigid-body blueprints for the Arms Workshop &amp; runtime solver.
/// Every gun is built from real convex shapes / particles, Pin/Rail/Rod joints, Hooke springs,
/// conditional Blocker/Lock constraints (Slide Lock, Bolt Catch, Sear, Safety), and real Gas Ports.
/// </summary>
public static class InternalSimPresets
{
    public static InternalSimBlueprint BuildFor(string weaponId)
    {
        if (weaponId.Contains("1911", StringComparison.OrdinalIgnoreCase) ||
            weaponId.Contains("Pistol", StringComparison.OrdinalIgnoreCase))
            return BuildM1911();

        if (weaponId.Contains("Python", StringComparison.OrdinalIgnoreCase) ||
            weaponId.Contains("Revolver", StringComparison.OrdinalIgnoreCase))
            return BuildColtPython();

        return BuildM16(weaponId);
    }

    private static ConvexPoly2D Box(float cx, float cy, float w, float h)
    {
        float hw = w * 0.5f, hh = h * 0.5f;
        return new ConvexPoly2D
        {
            Vertices =
            [
                new Vector2(cx - hw, cy - hh),
                new Vector2(cx + hw, cy - hh),
                new Vector2(cx + hw, cy + hh),
                new Vector2(cx - hw, cy + hh)
            ]
        };
    }

    // =========================================================================
    // 1. M1911 — Short-Recoil Tilting Barrel (Rod Link) + Slide Lock + Safety
    // =========================================================================
    public static InternalSimBlueprint BuildM1911()
    {
        var plane = new SimPlaneBlueprint
        {
            Name = "SideYZ (Action)",
            Kind = SimPlaneKind.SideYZ,
            PlaneOffset = 0f,
            BoltBody = "Slide",
            EjectTravelM = 0.034f,
            FeedTravelM = 0.044f,
            Primer = new PrimerSensor2D
            {
                StrikerBody = "FiringPin",
                Position = new Vector2(0.014f, 0.055f),
                Radius = 0.0045f,
                MinImpactSpeed = 1.2f,
                PeakPressurePa = 145_000_000f, // .45 ACP ~145 MPa
                BarrelLengthM = 0.127f,
                BulletMassKg = 0.0149f,
                BoreAreaM2 = 0.000102f
            }
        };

        // 0. Slide — only tracks its 2 interaction nodes: CockingCam (pushes Hammer) & BarrelLug (pulls Barrel)!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Slide",
            Bone = "slide",
            Mass = 0.34f,
            LayerMask = 0x2u | 0x4u,
            StartPos = new Vector2(0.042f, 0.060f),
            LinearDamping = 2.2f,
            Friction = 0.12f,
            Color = new Vector4(0.68f, 0.78f, 0.90f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "CockCam", LocalPos = new Vector2(-0.060f, -0.004f), Radius = 0.0052f, LayerMask = 0x2u },
                new ContactNode2D { Label = "SlideLug", LocalPos = new Vector2(0.015f, 0.0072f), Radius = 0.0020f, LayerMask = 0x4u }
            ],
            Shapes = [Box(0.005f, 0.000f, 0.145f, 0.020f)]
        });

        // 1. Barrel — only tracks its LockingLug node + BarrelLink swinging rod!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Barrel",
            Bone = "barrel",
            Mass = 0.14f,
            Inertia = 0.00018f,
            LayerMask = 0x4u,
            StartPos = new Vector2(0.072f, 0.056f),
            LinearDamping = 3.5f,
            AngularDamping = 5.0f,
            Friction = 0.12f,
            Color = new Vector4(0.88f, 0.76f, 0.45f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "BarrelLug", LocalPos = new Vector2(-0.026f, 0.0090f), Radius = 0.0020f, LayerMask = 0x4u }
            ],
            Shapes = [Box(0.000f, 0.000f, 0.118f, 0.012f)]
        });

        // 2. Hammer — only tracks its StrikerFace node (Layer 0x1 -> FiringPin) & CockFace node (Layer 0x2 -> Slide)!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Hammer",
            Bone = "hammer",
            Mass = 0.035f,
            Inertia = 0.000014f,
            LayerMask = 0x1u | 0x2u,
            StartPos = new Vector2(-0.036f, 0.030f),
            StartAngle = 1.15f, // Starts cocked rearward (~66 deg, cleanly clears slide bottom rail on return!)
            AngularDamping = 3.0f,
            Friction = 0.10f,
            Color = new Vector4(0.98f, 0.62f, 0.24f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "Striker", LocalPos = new Vector2(0.004f, 0.027f), Radius = 0.0052f, LayerMask = 0x1u | 0x2u }
            ],
            Shapes = [Box(0.000f, 0.015f, 0.010f, 0.030f)]
        });

        // 3. FiringPin — only tracks its Tail node (struck by Hammer) + tip drives into Primer!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "FiringPin",
            Bone = "firing_pin",
            Mass = 0.010f,
            LayerMask = 0x1u,
            StartPos = new Vector2(0.006f, 0.055f),
            LinearDamping = 4.0f,
            Color = new Vector4(1.0f, 0.35f, 0.28f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "PinTail", LocalPos = new Vector2(-0.031f, 0.0f), Radius = 0.005f, LayerMask = 0x1u }
            ],
            Shapes = [Box(-0.016f, 0.0f, 0.038f, 0.004f)]
        });

        // 4. Trigger (Sliding straight-pull 1911 trigger on Rail)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Trigger",
            Bone = "trigger",
            Mass = 0.022f,
            LayerMask = 0x8u,
            StartPos = new Vector2(0.014f, 0.016f),
            LinearDamping = 8.0f,
            IsTrigger = true,
            TriggerPullForce = new Vector2(-28f, 0f),
            Color = new Vector4(0.38f, 0.92f, 0.58f, 1f),
            Shapes = [Box(0.0f, 0.0f, 0.014f, 0.022f)]
        });

        // 5. SlideStop (Vertical latch — lift UP to lock Slide open; drops Slide forward when pushed DOWN!)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "SlideStop",
            Bone = "slide_stop",
            Mass = 0.015f,
            LayerMask = 0x10u,
            StartPos = new Vector2(0.010f, 0.038f),
            LinearDamping = 14.0f,
            Color = new Vector4(1.0f, 0.85f, 0.25f, 1f),
            Shapes = [Box(0.0f, 0.0f, 0.018f, 0.007f)]
        });

        // 6. ThumbSafety (Pivoting lever — rotate UP to block Trigger!)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Safety",
            Bone = "safety",
            Mass = 0.014f,
            Inertia = 0.000008f,
            LayerMask = 0x20u,
            StartPos = new Vector2(-0.038f, 0.038f),
            AngularDamping = 18.0f,
            Color = new Vector4(0.95f, 0.30f, 0.35f, 1f),
            Shapes = [Box(-0.008f, 0.0f, 0.018f, 0.006f)]
        });

        // --- KINEMATIC JOINTS (Rails, Pins, Swinging Barrel Link Rod) ---
        plane.Joints.Add(new Joint2D
        {
            Name = "SlideRail",
            Kind = Joint2DKind.Rail,
            BodyA = "Slide",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.042f, 0.060f),
            Axis = new Vector2(-1f, 0f),
            MinLimit = 0f,
            MaxLimit = 0.058f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "BarrelLink",
            Kind = Joint2DKind.Rod,
            BodyA = "Barrel",
            AnchorA = new Vector2(-0.036f, -0.007f),
            AnchorB = new Vector2(0.036f, 0.033f), // Swinging 16mm link pinned to frame!
            RodLength = 0.016f
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "BarrelMuzzleGuide",
            Kind = Joint2DKind.Rod,
            BodyA = "Barrel",
            AnchorA = new Vector2(0.055f, 0.0f),
            AnchorB = new Vector2(0.127f, 0.056f + 0.035f), // Loose 35mm vertical pendulum at muzzle bushing so breech tilts cleanly
            RodLength = 0.035f
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "HammerPin",
            Kind = Joint2DKind.Pin,
            BodyA = "Hammer",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.036f, 0.030f),
            MinLimit = -0.02f,
            MaxLimit = 1.55f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "FiringPinChannel",
            Kind = Joint2DKind.Rail,
            BodyA = "FiringPin",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.006f, 0.055f),
            Axis = new Vector2(1f, 0f),
            MinLimit = -0.002f,
            MaxLimit = 0.0095f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "TriggerTrack",
            Kind = Joint2DKind.Rail,
            BodyA = "Trigger",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.014f, 0.016f),
            Axis = new Vector2(-1f, 0f),
            MinLimit = 0f,
            MaxLimit = 0.0065f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "SlideStopSlot",
            Kind = Joint2DKind.Rail,
            BodyA = "SlideStop",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.010f, 0.038f),
            Axis = new Vector2(0f, 1f),
            MinLimit = 0f,
            MaxLimit = 0.008f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "SafetyPin",
            Kind = Joint2DKind.Pin,
            BodyA = "Safety",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.038f, 0.038f),
            MinLimit = 0f,
            MaxLimit = 0.60f,
            UseLimits = true
        });

        // --- PHYSICAL HOOKE SPRINGS (also rendered live via GPU SpringRenderPass!) ---
        plane.Springs.Add(new Spring2D
        {
            Name = "RecoilSpring",
            BodyA = "Slide",
            AnchorA = new Vector2(0.068f, -0.016f), // Front plug inside Slide
            AnchorB = new Vector2(0.028f, 0.044f),  // Frame recoil spring guide rod base
            Stiffness = 520f,
            Damping = 2.4f,
            FreeLength = 0.115f, // Preloaded when in battery (dist=0.082 -> ~17 N forward preload)
            Diameter = 0.0095f,
            WireDiameter = 0.0012f,
            Coils = 15f,
            Color = new Vector3(0.84f, 0.68f, 0.26f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "Mainspring",
            BodyA = "Hammer",
            AnchorA = new Vector2(0.002f, 0.022f),
            AnchorB = new Vector2(0.012f, 0.052f), // Pulls hammer forward sharply!
            Stiffness = 560f,
            Damping = 0.35f,
            FreeLength = 0.004f,
            Diameter = 0.006f,
            WireDiameter = 0.0009f,
            Coils = 11f,
            Color = new Vector3(0.92f, 0.54f, 0.24f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "FiringPinSpring",
            BodyA = "FiringPin",
            AnchorA = new Vector2(0.002f, 0f),
            AnchorB = new Vector2(-0.018f, 0.055f),
            Stiffness = 180f,
            Damping = 0.8f,
            FreeLength = 0.024f,
            Diameter = 0.004f,
            WireDiameter = 0.0006f,
            Coils = 8f,
            Color = new Vector3(0.75f, 0.82f, 0.90f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "TriggerSpring",
            BodyA = "Trigger",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.036f, 0.016f),
            Stiffness = 1400f,
            Damping = 4.0f,
            FreeLength = 0.020f,
            Diameter = 0.0045f,
            WireDiameter = 0.0007f,
            Coils = 6f,
            Color = new Vector3(0.45f, 0.90f, 0.55f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "BarrelReturn",
            BodyA = "Barrel",
            AnchorA = new Vector2(-0.020f, 0f),
            AnchorB = new Vector2(0.080f, 0.058f),
            Stiffness = 220f,
            Damping = 2.0f,
            FreeLength = 0.026f,
            Diameter = 0.004f,
            WireDiameter = 0.0005f,
            Coils = 5f,
            Color = new Vector3(0.65f, 0.65f, 0.70f)
        });

        // --- CONDITIONAL BLOCKER / LOCK CONSTRAINTS ---
        // 1. Hammer Sear: While Trigger is NOT pulled back past -3.2mm, Hammer stays cocked!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "HammerSear",
            BlockerBody = "Trigger",
            BlockerMetric = MotionMetric2D.DeltaU,
            ActiveMin = -0.0032f,
            ActiveMax = 0.010f,
            TargetBody = "Hammer",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = -0.02f,
            OneWayCatch = true,
            VisualPos = new Vector2(-0.032f, 0.034f)
        });
        // 1b. Semi-Auto Disconnector: While Trigger IS still held down, catches Hammer when Slide over-cocks it past +0.06 rad!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "Disconnector",
            BlockerBody = "Trigger",
            BlockerMetric = MotionMetric2D.DeltaU,
            ActiveMin = -0.015f,
            ActiveMax = -0.0032f,
            TargetBody = "Hammer",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = 0.06f,
            OneWayCatch = true,
            VisualPos = new Vector2(-0.030f, 0.029f)
        });
        // 2. Slide Lock (Hold-Open): If SlideStop is pushed UP, Slide physically CANNOT move forward past -42mm!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "SlideLock",
            BlockerBody = "SlideStop",
            BlockerMetric = MotionMetric2D.DeltaV,
            ActiveMin = 0.003f,
            ActiveMax = 0.012f,
            TargetBody = "Slide",
            TargetMetric = MotionMetric2D.DeltaU,
            BlockUpper = true,
            LimitValue = -0.042f,
            OneWayCatch = true,
            AutoEngageOnEmptyMag = true,
            VisualPos = new Vector2(0.010f, 0.049f)
        });
        // 3. Thumb Safety: If Safety lever is rotated UP, Trigger physically loses ability to move rearward!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "ThumbSafety",
            BlockerBody = "Safety",
            BlockerMetric = MotionMetric2D.DeltaAngle,
            ActiveMin = 0.25f,
            ActiveMax = 0.75f,
            TargetBody = "Trigger",
            TargetMetric = MotionMetric2D.DeltaU,
            BlockUpper = false,
            LimitValue = -0.0004f,
            OneWayCatch = false,
            VisualPos = new Vector2(-0.036f, 0.032f)
        });
        // 4. Barrel Bed Frame Stop: prevents tilting barrel from dropping past -4.5mm into frame bed!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "BarrelBedStop",
            BlockerBody = "Barrel",
            BlockerMetric = MotionMetric2D.DeltaV,
            ActiveMin = -1.0f,
            ActiveMax = 1.0f,
            TargetBody = "Barrel",
            TargetMetric = MotionMetric2D.DeltaV,
            BlockUpper = false,
            LimitValue = -0.0045f,
            OneWayCatch = false,
            VisualPos = new Vector2(0.038f, 0.049f)
        });

        // --- GAS / BREECH RECOIL PORT (Direct short-recoil impulse at breech, TriggerBulletZ = 0) ---
        plane.GasPorts.Add(new GasPort2D
        {
            Name = "BreechRecoil",
            TriggerBulletZ = 0f,
            TargetBody = "Slide",
            LocalPoint = Vector2.Zero,
            ForceDir = new Vector2(-1f, 0f),
            EffectiveArea = 0.000092f,
            VisualPos = new Vector2(0.018f, 0.056f)
        });

        return new InternalSimBlueprint
        {
            WeaponId = "M1911",
            Planes = [plane]
        };
    }

    // =========================================================================
    // 2. M16 / Rifle — Direct-Impingement Gas Port (TriggerBulletZ = 220mm!) + Bolt Catch + Safety
    // =========================================================================
    public static InternalSimBlueprint BuildM16(string weaponId = "M16")
    {
        var plane = new SimPlaneBlueprint
        {
            Name = "SideYZ (Gas & FCG)",
            Kind = SimPlaneKind.SideYZ,
            PlaneOffset = 0f,
            BoltBody = "BoltCarrier",
            EjectTravelM = 0.052f,
            FeedTravelM = 0.068f,
            Primer = new PrimerSensor2D
            {
                StrikerBody = "FiringPin",
                Position = new Vector2(0.048f, 0.056f),
                Radius = 0.005f,
                MinImpactSpeed = 1.2f,
                PeakPressurePa = 340_000_000f, // 5.56 NATO ~340 MPa
                BarrelLengthM = 0.45f,
                BulletMassKg = 0.0040f,
                BoreAreaM2 = 0.0000243f
            }
        };

        // 0. BoltCarrier — only tracks its CockingCam node (forward of Hammer in battery; sweeps Hammer back on recoil!)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "BoltCarrier",
            Bone = "bolt",
            Mass = 0.36f,
            LayerMask = 0x2u,
            StartPos = new Vector2(-0.010f, 0.056f),
            LinearDamping = 2.0f,
            Friction = 0.12f,
            Color = new Vector4(0.62f, 0.78f, 0.94f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "CockCam", LocalPos = new Vector2(0.028f, -0.003f), Radius = 0.0065f, LayerMask = 0x2u }
            ],
            Shapes = [Box(0.000f, 0.002f, 0.115f, 0.020f)]
        });

        // 1. Hammer — only tracks its Striker node (Layer 0x1 -> FiringPin, Layer 0x2 -> BoltCarrier CockCam)!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Hammer",
            Bone = "hammer",
            Mass = 0.032f,
            Inertia = 0.000014f,
            LayerMask = 0x1u | 0x2u,
            StartPos = new Vector2(-0.004f, 0.024f),
            StartAngle = 0.95f, // Starts cocked rearward
            AngularDamping = 3.0f,
            Friction = 0.10f,
            Color = new Vector4(0.98f, 0.62f, 0.24f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "Striker", LocalPos = new Vector2(0.004f, 0.031f), Radius = 0.006f, LayerMask = 0x1u | 0x2u }
            ],
            Shapes = [Box(0.0f, 0.016f, 0.011f, 0.032f)]
        });

        // 2. FiringPin — only tracks its PinTail node (struck by Hammer) + tip drives into Primer!
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "FiringPin",
            Bone = "firing_pin",
            Mass = 0.011f,
            LayerMask = 0x1u,
            StartPos = new Vector2(0.039f, 0.056f),
            LinearDamping = 4.0f,
            Color = new Vector4(1.0f, 0.35f, 0.28f, 1f),
            Nodes =
            [
                new ContactNode2D { Label = "PinTail", LocalPos = new Vector2(-0.037f, 0.0f), Radius = 0.0055f, LayerMask = 0x1u }
            ],
            Shapes = [Box(-0.020f, 0.0f, 0.048f, 0.004f)]
        });

        // 3. Trigger (Pivoting AR-15 trigger)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Trigger",
            Bone = "trigger",
            Mass = 0.024f,
            Inertia = 0.000010f,
            LayerMask = 0x8u,
            StartPos = new Vector2(-0.036f, 0.008f),
            AngularDamping = 8.0f,
            IsTrigger = true,
            TriggerPullForce = new Vector2(-30f, 0f),
            TriggerPullPoint = new Vector2(0f, -0.020f),
            Color = new Vector4(0.38f, 0.92f, 0.58f, 1f),
            Shapes =
            [
                Box(0.0f, -0.012f, 0.008f, 0.026f),
                Box(0.014f, 0.004f, 0.028f, 0.007f)
            ]
        });

        // 4. BoltCatch (Vertical paddle — lift UP to lock BoltCarrier open!)
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "BoltCatch",
            Bone = "bolt_catch",
            Mass = 0.016f,
            LayerMask = 0x10u,
            StartPos = new Vector2(0.028f, 0.036f),
            LinearDamping = 14.0f,
            Color = new Vector4(1.0f, 0.85f, 0.25f, 1f),
            Shapes = [Box(0.0f, 0.0f, 0.014f, 0.014f)]
        });

        // 5. Selector / Safety
        plane.Bodies.Add(new RigidPart2D
        {
            Name = "Safety",
            Bone = "safety",
            Mass = 0.015f,
            Inertia = 0.000008f,
            LayerMask = 0x20u,
            StartPos = new Vector2(-0.056f, 0.016f),
            AngularDamping = 18.0f,
            Color = new Vector4(0.95f, 0.30f, 0.35f, 1f),
            Shapes = [Box(-0.007f, 0.0f, 0.016f, 0.006f)]
        });

        // --- JOINTS ---
        plane.Joints.Add(new Joint2D
        {
            Name = "UpperRail",
            Kind = Joint2DKind.Rail,
            BodyA = "BoltCarrier",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.010f, 0.056f),
            Axis = new Vector2(-1f, 0f),
            MinLimit = 0f,
            MaxLimit = 0.088f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "HammerPin",
            Kind = Joint2DKind.Pin,
            BodyA = "Hammer",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.004f, 0.024f),
            MinLimit = -0.02f,
            MaxLimit = 1.22f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "FiringPinChannel",
            Kind = Joint2DKind.Rail,
            BodyA = "FiringPin",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.039f, 0.056f),
            Axis = new Vector2(1f, 0f),
            MinLimit = -0.002f,
            MaxLimit = 0.010f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "TriggerPin",
            Kind = Joint2DKind.Pin,
            BodyA = "Trigger",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.036f, 0.008f),
            MinLimit = -0.35f,
            MaxLimit = 0.02f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "BoltCatchSlot",
            Kind = Joint2DKind.Rail,
            BodyA = "BoltCatch",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.028f, 0.036f),
            Axis = new Vector2(0f, 1f),
            MinLimit = 0f,
            MaxLimit = 0.009f,
            UseLimits = true
        });
        plane.Joints.Add(new Joint2D
        {
            Name = "SafetyPin",
            Kind = Joint2DKind.Pin,
            BodyA = "Safety",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(-0.056f, 0.016f),
            MinLimit = 0f,
            MaxLimit = 0.65f,
            UseLimits = true
        });

        // --- HOOKE SPRINGS (rendered live via GPU SpringRenderPass!) ---
        plane.Springs.Add(new Spring2D
        {
            Name = "BufferSpring",
            BodyA = "BoltCarrier",
            AnchorA = new Vector2(-0.056f, 0f),
            AnchorB = new Vector2(-0.220f, 0.056f), // Buffer tube rear wall
            Stiffness = 390f,
            Damping = 2.6f,
            FreeLength = 0.215f, // Preloaded pushing BCG forward!
            Diameter = 0.016f,
            WireDiameter = 0.0018f,
            Coils = 20f,
            Color = new Vector3(0.84f, 0.68f, 0.26f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "HammerSpring",
            BodyA = "Hammer",
            AnchorA = new Vector2(0.002f, 0.024f),
            AnchorB = new Vector2(0.044f, 0.048f),
            Stiffness = 580f,
            Damping = 0.35f,
            FreeLength = 0.004f,
            Diameter = 0.006f,
            WireDiameter = 0.0009f,
            Coils = 10f,
            Color = new Vector3(0.92f, 0.54f, 0.24f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "FiringPinReturn",
            BodyA = "FiringPin",
            AnchorA = Vector2.Zero,
            AnchorB = new Vector2(0.014f, 0.056f),
            Stiffness = 180f,
            Damping = 0.8f,
            FreeLength = 0.025f,
            Diameter = 0.004f,
            WireDiameter = 0.0006f,
            Coils = 8f,
            Color = new Vector3(0.75f, 0.82f, 0.90f)
        });
        plane.Springs.Add(new Spring2D
        {
            Name = "TriggerReturn",
            BodyA = "Trigger",
            AnchorA = new Vector2(0f, -0.020f),
            AnchorB = new Vector2(-0.010f, -0.012f),
            Stiffness = 800f,
            Damping = 2.5f,
            FreeLength = 0.024f,
            Diameter = 0.005f,
            WireDiameter = 0.0008f,
            Coils = 7f,
            Color = new Vector3(0.45f, 0.90f, 0.55f)
        });

        // --- CONDITIONAL BLOCKER / LOCK CONSTRAINTS ---
        // 1. Trigger Sear: While Trigger is NOT pulled past -0.14 rad, Hammer stays cocked!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "TriggerSear",
            BlockerBody = "Trigger",
            BlockerMetric = MotionMetric2D.DeltaAngle,
            ActiveMin = -0.14f,
            ActiveMax = 0.15f,
            TargetBody = "Hammer",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = -0.02f,
            OneWayCatch = true,
            VisualPos = new Vector2(-0.012f, 0.024f)
        });
        // 1b. Semi-Auto Disconnector: Catches Hammer on re-cock while Trigger is still held down!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "Disconnector",
            BlockerBody = "Trigger",
            BlockerMetric = MotionMetric2D.DeltaAngle,
            ActiveMin = -0.50f,
            ActiveMax = -0.14f,
            TargetBody = "Hammer",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = 0.06f,
            OneWayCatch = true,
            VisualPos = new Vector2(-0.018f, 0.022f)
        });
        // 2. Bolt Catch: Lifting BoltCatch UP blocks BoltCarrier from moving forward past -72mm!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "BoltCatch",
            BlockerBody = "BoltCatch",
            BlockerMetric = MotionMetric2D.DeltaV,
            ActiveMin = 0.003f,
            ActiveMax = 0.012f,
            TargetBody = "BoltCarrier",
            TargetMetric = MotionMetric2D.DeltaU,
            BlockUpper = true,
            LimitValue = -0.072f,
            OneWayCatch = true,
            AutoEngageOnEmptyMag = true,
            VisualPos = new Vector2(0.028f, 0.048f)
        });
        // 3. Selector Safety: Rotating Safety UP physically blocks Trigger from pivoting!
        plane.Blockers.Add(new BlockerConstraint2D
        {
            Name = "SelectorSafe",
            BlockerBody = "Safety",
            BlockerMetric = MotionMetric2D.DeltaAngle,
            ActiveMin = 0.25f,
            ActiveMax = 0.75f,
            TargetBody = "Trigger",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = -0.01f,
            OneWayCatch = false,
            VisualPos = new Vector2(-0.048f, 0.014f)
        });

        // --- REAL BARREL GAS PORT (ONLY OPENS ONCE BULLET PASSES 220 mm DOWN THE BARREL!) ---
        plane.GasPorts.Add(new GasPort2D
        {
            Name = "CarbineGasPort",
            TriggerBulletZ = 0.220f, // 220 mm down the 450 mm barrel!
            TargetBody = "BoltCarrier",
            LocalPoint = new Vector2(0.020f, 0.012f), // Gas key on top of BCG
            ForceDir = new Vector2(-1f, 0f),
            EffectiveArea = 0.00018f,
            VisualPos = new Vector2(0.048f + 0.220f, 0.068f)
        });

        return new InternalSimBlueprint
        {
            WeaponId = weaponId,
            Planes = [plane]
        };
    }

    // =========================================================================
    // 3. ColtPython — Multi-Plane 2D Demo (Plane 0: SideYZ FCG + Plane 1: FrontXY 6-Shot Cylinder!)
    // =========================================================================
    public static InternalSimBlueprint BuildColtPython()
    {
        var side = new SimPlaneBlueprint
        {
            Name = "SideYZ (Trigger/Hammer)",
            Kind = SimPlaneKind.SideYZ,
            PlaneOffset = 0f,
            Primer = new PrimerSensor2D
            {
                StrikerBody = "FiringPin",
                Position = new Vector2(0.005f, 0.056f),
                Radius = 0.005f,
                MinImpactSpeed = 1.0f,
                PeakPressurePa = 240_000_000f, // .357 Magnum
                BarrelLengthM = 0.152f,
                BulletMassKg = 0.0102f,
                BoreAreaM2 = 0.000064f
            }
        };

        side.Bodies.Add(new RigidPart2D
        {
            Name = "Hammer",
            Bone = "hammer",
            Mass = 0.040f,
            Inertia = 0.000018f,
            LayerMask = 0x1u,
            StartPos = new Vector2(-0.032f, 0.028f),
            StartAngle = 0.85f,
            AngularDamping = 3.0f,
            Color = new Vector4(0.98f, 0.62f, 0.24f, 1f),
            Nodes = [new ContactNode2D { Label = "Striker", LocalPos = new Vector2(0.004f, 0.028f), Radius = 0.0055f, LayerMask = 0x1u }],
            Shapes = [Box(0.0f, 0.018f, 0.011f, 0.036f)]
        });
        side.Bodies.Add(new RigidPart2D
        {
            Name = "FiringPin",
            Mass = 0.010f,
            LayerMask = 0x1u,
            StartPos = new Vector2(-0.004f, 0.056f),
            LinearDamping = 4.5f,
            Color = new Vector4(1.0f, 0.35f, 0.28f, 1f),
            Nodes = [new ContactNode2D { Label = "PinTail", LocalPos = new Vector2(-0.018f, 0f), Radius = 0.005f, LayerMask = 0x1u }],
            Shapes = [Box(-0.010f, 0f, 0.024f, 0.004f)]
        });
        side.Bodies.Add(new RigidPart2D
        {
            Name = "Trigger",
            Bone = "trigger",
            Mass = 0.025f,
            Inertia = 0.000012f,
            LayerMask = 0x8u,
            StartPos = new Vector2(-0.004f, 0.012f),
            AngularDamping = 8.0f,
            IsTrigger = true,
            TriggerPullForce = new Vector2(-34f, 0f),
            TriggerPullPoint = new Vector2(0f, -0.022f),
            Color = new Vector4(0.38f, 0.92f, 0.58f, 1f),
            Shapes = [Box(0f, -0.012f, 0.009f, 0.026f)]
        });

        side.Joints.Add(new Joint2D { Name = "HammerPin", Kind = Joint2DKind.Pin, BodyA = "Hammer", AnchorB = new Vector2(-0.032f, 0.028f), MinLimit = -0.02f, MaxLimit = 1.15f });
        side.Joints.Add(new Joint2D { Name = "FiringPinChannel", Kind = Joint2DKind.Rail, BodyA = "FiringPin", AnchorB = new Vector2(-0.004f, 0.056f), Axis = new Vector2(1f, 0f), MinLimit = -0.002f, MaxLimit = 0.010f });
        side.Joints.Add(new Joint2D { Name = "TriggerPin", Kind = Joint2DKind.Pin, BodyA = "Trigger", AnchorB = new Vector2(-0.004f, 0.012f), MinLimit = -0.45f, MaxLimit = 0.02f });

        side.Springs.Add(new Spring2D { Name = "Mainspring", BodyA = "Hammer", AnchorA = new Vector2(0.002f, 0.024f), AnchorB = new Vector2(0.016f, 0.050f), Stiffness = 560f, Damping = 0.35f, FreeLength = 0.004f, Diameter = 0.007f, Coils = 10f });
        side.Springs.Add(new Spring2D { Name = "FiringPinReturn", BodyA = "FiringPin", AnchorB = new Vector2(-0.022f, 0.056f), Stiffness = 180f, Damping = 0.8f, FreeLength = 0.018f, Diameter = 0.004f, Coils = 7f, Color = new Vector3(0.75f, 0.82f, 0.90f) });
        side.Springs.Add(new Spring2D { Name = "TriggerReturn", BodyA = "Trigger", AnchorA = new Vector2(0f, -0.022f), AnchorB = new Vector2(0.022f, -0.010f), Stiffness = 750f, Damping = 2.5f, FreeLength = 0.026f, Diameter = 0.005f, Coils = 7f, Color = new Vector3(0.45f, 0.90f, 0.55f) });

        side.Blockers.Add(new BlockerConstraint2D
        {
            Name = "RevolverSear",
            BlockerBody = "Trigger",
            BlockerMetric = MotionMetric2D.DeltaAngle,
            ActiveMin = -0.22f,
            ActiveMax = 0.10f,
            TargetBody = "Hammer",
            TargetMetric = MotionMetric2D.DeltaAngle,
            BlockUpper = false,
            LimitValue = -0.02f,
            OneWayCatch = true,
            VisualPos = new Vector2(-0.020f, 0.028f)
        });

        // Plane 1: FrontXY cross-section for the rotating 6-chamber Cylinder!
        var front = new SimPlaneBlueprint
        {
            Name = "FrontXY (6-Shot Cylinder)",
            Kind = SimPlaneKind.FrontXY,
            PlaneOffset = 0.032f
        };
        var cyl = new RigidPart2D
        {
            Name = "Cylinder",
            Bone = "cylinder",
            Mass = 0.28f,
            Inertia = 0.00008f,
            LayerMask = 0x1u,
            StartPos = new Vector2(0f, 0.044f),
            AngularDamping = 6.0f,
            Color = new Vector4(0.55f, 0.85f, 1.0f, 1f)
        };
        // Hexagonal outer cylinder profile + 6 chamber indicator lugs
        var hex = new Vector2[6];
        for (int i = 0; i < 6; i++)
        {
            float a = i * (MathF.PI / 3f);
            hex[i] = new Vector2(MathF.Cos(a) * 0.020f, MathF.Sin(a) * 0.020f);
        }
        cyl.Shapes.Add(new ConvexPoly2D { Vertices = hex });
        front.Bodies.Add(cyl);
        front.Joints.Add(new Joint2D { Name = "CylinderArbor", Kind = Joint2DKind.Pin, BodyA = "Cylinder", AnchorB = new Vector2(0f, 0.044f), UseLimits = false });

        return new InternalSimBlueprint
        {
            WeaponId = "ColtPython",
            Planes = [side, front],
            Couplers =
            [
                // Plane 0 Trigger angle physically drives Plane 1 Cylinder rotation (60 deg per pull!)
                new CrossPlaneCoupler
                {
                    SourcePlane = 0, SourceBody = "Trigger", SourceIsAngle = true,
                    TargetPlane = 1, TargetBody = "Cylinder", TargetIsAngle = true,
                    Ratio = -2.35f
                }
            ]
        };
    }
}
