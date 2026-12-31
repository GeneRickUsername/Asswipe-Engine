using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Weapons;

/// <summary>Evaluates weapon actions (channels between keys, events passed) and applies their events to a weapon's state.</summary>
public static class WeaponActions
{
    /// <summary>Channels at <paramref name="time"/> (seconds), eased (smoothstep) between the keys around it.</summary>
    public static WeaponActionSample Sample(WeaponActionDefinition action, float time)
    {
        var s = new WeaponActionSample { SupportFrom = string.Empty, SupportTo = string.Empty };
        var keys = action.Keys;
        if (keys.Count == 0) return s;
        int next = 0;
        while (next < keys.Count && keys[next].Time <= time) next++;
        var a = keys[Math.Max(0, next - 1)];
        var b = next < keys.Count ? keys[next] : a;
        if (next == 0) b = a = keys[0];
        float span = b.Time - a.Time;
        float t = span > 1e-5f ? Math.Clamp((time - a.Time) / span, 0f, 1f) : 1f;
        float e = t * t * (3f - 2f * t);
        s.Slide = Lerp(a.Slide, b.Slide, e);
        s.Hammer = Lerp(a.Hammer, b.Hammer, e);
        s.Cant = Lerp(a.Cant, b.Cant, e);
        s.Magazine = Lerp(a.Magazine, b.Magazine, e);
        s.Draw = Lerp(a.Draw, b.Draw, e);
        s.SupportFrom = a.Support ?? string.Empty;
        s.SupportTo = b.Support ?? string.Empty;
        s.SupportBlend = e;
        return s;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    /// <summary>Keys whose time lies in (<paramref name="from"/>, <paramref name="to"/>] (a key at 0 fires when playback starts from below 0).</summary>
    public static IEnumerable<WeaponActionKey> Passed(WeaponActionDefinition action, float from, float to)
    {
        foreach (var k in action.Keys)
            if (k.Time > from && k.Time <= to) yield return k;
    }

    /// <summary>Sorts the keys by time and stretches the duration to cover the last one.</summary>
    public static void Normalize(WeaponActionDefinition action)
    {
        action.Keys.Sort((x, y) => x.Time.CompareTo(y.Time));
        if (action.Keys.Count > 0) action.Duration = MathF.Max(action.Duration, action.Keys[^1].Time);
        action.Duration = MathF.Max(0.02f, action.Duration);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Firearm settings
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Takes a firearm's tuning from its definition before it is first initialized: capacity, spares, chambering, cycle
    /// time, recoil, and the length of every handling step whose action is bound to it. Server and client both run this
    /// from the same prototypes, so they stay in step.
    /// </summary>
    public static void ApplyTo(ref FirearmComponent f, WeaponDefinitionPrototype def)
    {
        var fn = def.Function;
        if (fn.Kind != WeaponKind.Firearm) return;
        f.MagazineCapacity = Math.Max(1, fn.Capacity);
        f.SpareMagazines = Math.Max(0, fn.SpareMagazines);
        f.StartChambered = fn.StartChambered;
        f.CycleTime = MathF.Max(0.01f, fn.CycleTime);
        f.RecoilPitch = fn.RecoilPitch;
        f.RecoilYaw = fn.RecoilYaw;
        foreach (var a in def.Actions)
        {
            float d = MathF.Max(0.02f, a.Duration);
            switch (a.Step)
            {
                case FirearmStep.EjectMagazine: f.EjectTime = d; break;
                case FirearmStep.InsertMagazine: f.InsertTime = d; break;
                case FirearmStep.RackSlide: f.RackTime = d; break;
                case FirearmStep.SlideStop: f.SlideStopTime = d; break;
                case FirearmStep.ToggleSafety: f.SafetyTime = d; break;
                case FirearmStep.PressCheck: f.PressCheckTime = d; break;
                case FirearmStep.CockHammer: f.CockTime = d; break;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Editor clones / YAML
    // ---------------------------------------------------------------------------------------------------------

    public const string Folder = "Weapons";

    public static WeaponDefinitionPrototype Clone(WeaponDefinitionPrototype d) => new()
    {
        ID = d.ID,
        Archetype = d.Archetype,
        Preview = d.Preview,
        MeleeGraph = d.MeleeGraph,
        HandBone = d.HandBone,
        SupportBone = d.SupportBone,
        Function = (WeaponFunction)CloneShallow(d.Function),
        Melee = d.Melee == null ? null : DataYaml.Copy(d.Melee),
        Mechanism = d.Mechanism == null ? null : DataYaml.Copy(d.Mechanism),
        Bow = d.Bow == null ? null : DataYaml.Copy(d.Bow),
        Skeleton = d.Skeleton,
        Materials = d.Materials.ToList(),
        Sockets = d.Sockets.Select(DataYaml.Copy).ToList(),
        Parts = d.Parts.Select(DataYaml.Copy).ToList(),
        Actions = d.Actions.Select(Clone).ToList(),
        BlockRails = d.BlockRails.ToList(),
        HitShapes = d.HitShapes.Select(h => new WeaponHitShape { Name = h.Name, From = h.From, To = h.To, Radius = h.Radius, Damage = h.Damage, Wound = h.Wound }).ToList(),
        Holster = d.Holster,
        Model = d.Model,
        ModelPosition = d.ModelPosition,
        ModelRotation = d.ModelRotation,
        ModelScale = d.ModelScale,
        ModularParts = d.ModularParts.Select(DataYaml.Copy).ToList(),
        ProceduralSprings = d.ProceduralSprings.Select(DataYaml.Copy).ToList(),
    };

    public static WeaponActionDefinition Clone(WeaponActionDefinition a) => new()
    {
        Name = a.Name,
        Step = a.Step,
        OnFire = a.OnFire,
        Loop = a.Loop,
        Duration = a.Duration,
        Keys = a.Keys.Select(Clone).ToList(),
    };

    public static WeaponActionKey Clone(WeaponActionKey k) => new()
    {
        Time = k.Time,
        Slide = k.Slide,
        Hammer = k.Hammer,
        Cant = k.Cant,
        Magazine = k.Magazine,
        Draw = k.Draw,
        Support = k.Support,
        Event = k.Event,
    };

    private static object CloneShallow(object o) =>
        typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(o, null)!;

    public static string Save(WeaponDefinitionPrototype def) => PrototypeFileWriter.Save(Folder, def.ID, ToYaml(def));

    public static string ToYaml(WeaponDefinitionPrototype d)
    {
        var sb = new StringBuilder();
        sb.Append("# Authored with the Weapon Editor. Weapon frame: +Z out of the muzzle, +Y up, +X right, metres.\n");
        sb.Append("- type: weaponDefinition\n");
        sb.Append("  id: ").Append(Quote(d.ID)).Append('\n');
        if (d.Archetype.Length > 0) sb.Append("  archetype: ").Append(Quote(d.Archetype)).Append('\n');
        if (d.MeleeGraph.Length > 0) sb.Append("  meleeGraph: ").Append(Quote(d.MeleeGraph)).Append('\n');
        sb.Append("  preview: ").Append(Quote(d.Preview)).Append('\n');
        sb.Append("  handBone: ").Append(Quote(d.HandBone)).Append('\n');
        sb.Append("  supportBone: ").Append(Quote(d.SupportBone)).Append('\n');
        var f = d.Function;
        sb.Append("  function:\n");
        sb.Append("    kind: ").Append(f.Kind).Append('\n');
        if (f.Kind == WeaponKind.Firearm)
        {
            sb.Append("    action: ").Append(f.Action).Append('\n');
            sb.Append("    feed: ").Append(f.Feed).Append('\n');
            sb.Append("    trigger: ").Append(f.Trigger).Append('\n');
            sb.Append("    capacity: ").Append(f.Capacity).Append('\n');
            sb.Append("    spareMagazines: ").Append(f.SpareMagazines).Append('\n');
            sb.Append("    manualSafety: ").Append(f.ManualSafety ? "true" : "false").Append('\n');
            sb.Append("    lockOpenOnEmpty: ").Append(f.LockOpenOnEmpty ? "true" : "false").Append('\n');
            sb.Append("    startChambered: ").Append(f.StartChambered ? "true" : "false").Append('\n');
            sb.Append("    cycleTime: ").Append(F(f.CycleTime)).Append('\n');
            sb.Append("    recoilPitch: ").Append(F(f.RecoilPitch)).Append('\n');
            sb.Append("    recoilYaw: ").Append(F(f.RecoilYaw)).Append('\n');
            sb.Append("    kick: ").Append(V(f.Kick)).Append('\n');
            sb.Append("    rise: ").Append(F(f.Rise)).Append('\n');
        }
        if (f.Kind == WeaponKind.Bow)
        {
            sb.Append("    drawSeconds: ").Append(F(f.DrawSeconds)).Append('\n');
            sb.Append("    drawLength: ").Append(F(f.DrawLength)).Append('\n');
        }
        if (f.Kind == WeaponKind.Throwable) sb.Append("    throwSpeed: ").Append(F(f.ThrowSpeed)).Append('\n');
        if (f.Kind is not (WeaponKind.Firearm or WeaponKind.Bow)) sb.Append("    reach: ").Append(F(f.Reach)).Append('\n');
        if (f.Kind == WeaponKind.Shield) sb.Append("    guardArcDegrees: ").Append(F(f.GuardArcDegrees)).Append('\n');

        sb.Append(d.Sockets.Count == 0 ? "  sockets: []\n" : "  sockets:\n");
        foreach (var s in d.Sockets)
            sb.Append("  - { name: ").Append(Quote(s.Name)).Append(", kind: ").Append(s.Kind).Append(", position: ").Append(V(s.Position))
              .Append(", rotation: ").Append(Q(Quaternion.Normalize(s.Rotation)))
              .Append(s.MeleeGraph.Length > 0 ? ", meleeGraph: " + Quote(s.MeleeGraph) : "")
              .Append(s.Bone.Length > 0 ? ", bone: " + Quote(s.Bone) : "").Append(s.Hand.Length > 0 ? ", hand: " + Quote(s.Hand) : "").Append(s.FingerGap > 0f ? ", fingerGap: " + F(s.FingerGap) : "").Append(" }\n");

        if (d.Melee is { } melee)
        {
            sb.Append("  melee:\n");
            DataYaml.Lines(sb, melee, "    ");
        }
        if (d.Bow is { } bow)
        {
            sb.Append("  bow:\n");
            DataYaml.Lines(sb, bow, "    ");
        }
        if (d.Mechanism is { } mechanism)
        {
            sb.Append("  mechanism:\n");
            DataYaml.Lines(sb, mechanism, "    ");
        }

        if (d.HitShapes.Count > 0)
        {
            sb.Append("  hitShapes:\n");
            foreach (var h in d.HitShapes)
            {
                sb.Append("  - { name: ").Append(Quote(h.Name)).Append(", from: ").Append(Quote(h.From));
                if (!h.IsPoint) sb.Append(", to: ").Append(Quote(h.To));
                sb.Append(", radius: ").Append(F(h.Radius)).Append(", wound: ").Append(h.WoundOrDefault).Append(", damage: ").Append(h.Damage).Append(" }\n");
            }
        }

        sb.Append(d.Parts.Count == 0 ? "  parts: []\n" : "  parts:\n");
        foreach (var p in d.Parts)
            sb.Append("  - { name: ").Append(Quote(p.Name)).Append(", role: ").Append(p.Role).Append(", position: ").Append(V(p.Position))
              .Append(", rotation: ").Append(Q(Quaternion.Normalize(p.Rotation))).Append(", size: ").Append(V(p.Size))
              .Append(", color: [").Append(F(p.Color.X)).Append(", ").Append(F(p.Color.Y)).Append(", ").Append(F(p.Color.Z)).Append(", ").Append(F(p.Color.W)).Append(p.Bone.Length > 0 ? "], bone: " + Quote(p.Bone) + " }\n" : "] }\n");

        if (d.Holster.Length > 0) sb.Append("  holster: ").Append(Quote(d.Holster)).Append('\n');
        if (d.Skeleton.Length > 0) sb.Append("  skeleton: ").Append(Quote(d.Skeleton)).Append('\n');
        if (d.Materials.Count > 0)
        {
            sb.Append("  materials:\n");
            foreach (var slot in d.Materials) sb.Append("  - ").Append(DataYaml.Inline(slot)).Append('\n');
        }
        if (d.Model.Length > 0)
        {
            sb.Append("  model: ").Append(Quote(d.Model)).Append('\n');
            sb.Append("  modelPosition: ").Append(V(d.ModelPosition)).Append('\n');
            sb.Append("  modelRotation: ").Append(Q(Quaternion.Normalize(d.ModelRotation))).Append('\n');
            sb.Append("  modelScale: ").Append(V(d.ModelScale)).Append('\n');
        }
        if (d.ShellSpine is { Style: not ShellSpineStyle.None } sp)
        {
            sb.Append("  shellSpine:\n");
            sb.Append("    style: ").Append(sp.Style).Append('\n');
            sb.Append("    padding: ").Append(F(sp.Padding)).Append('\n');
            sb.Append("    blendRadius: ").Append(F(sp.BlendRadius)).Append('\n');
            if (sp.ControlPoints.Count > 0)
            {
                sb.Append("    controlPoints:\n");
                foreach (var cp in sp.ControlPoints) sb.Append("    - ").Append(V(cp)).Append('\n');
            }
            if (sp.ControlScales.Count > 0)
            {
                sb.Append("    controlScales:\n");
                foreach (var cs in sp.ControlScales) sb.Append("    - ").Append(V(cs)).Append('\n');
            }
        }
        if (d.ModularParts.Count > 0)
        {
            sb.Append("  modularParts:\n");
            foreach (var mp in d.ModularParts)
                sb.Append("  - { label: ").Append(Quote(mp.Label)).Append(", meshPath: ").Append(Quote(mp.MeshPath))
                  .Append(", position: ").Append(V(mp.Position)).Append(", rotation: ").Append(Q(Quaternion.Normalize(mp.Rotation)))
                  .Append(", scale: ").Append(V(mp.Scale)).Append(" }\n");
        }
        if (d.ProceduralSprings.Count > 0)
        {
            sb.Append("  proceduralSprings:\n");
            foreach (var spr in d.ProceduralSprings)
                sb.Append("  - { name: ").Append(Quote(spr.Name))
                  .Append(", start: ").Append(V(spr.Start))
                  .Append(", axis: ").Append(V(spr.Axis))
                  .Append(", diameter: ").Append(F(spr.Diameter))
                  .Append(", length: ").Append(F(spr.Length))
                  .Append(", wireDiameter: ").Append(F(spr.WireDiameter))
                  .Append(", coils: ").Append(F(spr.Coils))
                  .Append(", drivenBy: ").Append(Quote(spr.DrivenBy))
                  .Append(", color: ").Append(V(spr.Color)).Append(" }\n");
        }
        if (d.BlockRails.Count > 0)
        {
            sb.Append("  blockRails:\n");
            foreach (var r in d.BlockRails)
            {
                sb.Append("  - { name: ").Append(Quote(r.Name)).Append(", start: ").Append(V(r.Start)).Append(", end: ").Append(V(r.End))
                  .Append(", radius: ").Append(F(r.Radius));
                if (r.Absorb != 1f) sb.Append(", absorb: ").Append(F(r.Absorb));
                if (!r.CanParry) sb.Append(", canParry: false");
                sb.Append(" }\n");
            }
        }

        sb.Append(d.Actions.Count == 0 ? "  actions: []\n" : "  actions:\n");
        foreach (var a in d.Actions)
        {
            sb.Append("  - name: ").Append(Quote(a.Name)).Append('\n');
            if (a.Step != FirearmStep.None) sb.Append("    step: ").Append(a.Step).Append('\n');
            if (a.OnFire) sb.Append("    onFire: true\n");
            if (a.Loop) sb.Append("    loop: true\n");
            sb.Append("    duration: ").Append(F(a.Duration)).Append('\n');
            sb.Append(a.Keys.Count == 0 ? "    keys: []\n" : "    keys:\n");
            foreach (var k in a.Keys)
            {
                sb.Append("    - { time: ").Append(F(k.Time));
                if (k.Slide != 0f) sb.Append(", slide: ").Append(F(k.Slide));
                if (k.Hammer != 0f) sb.Append(", hammer: ").Append(F(k.Hammer));
                if (k.Cant != 0f) sb.Append(", cant: ").Append(F(k.Cant));
                if (k.Magazine != 0f) sb.Append(", magazine: ").Append(F(k.Magazine));
                if (k.Draw != 0f) sb.Append(", draw: ").Append(F(k.Draw));
                if (!string.IsNullOrEmpty(k.Support)) sb.Append(", support: ").Append(Quote(k.Support));
                if (!string.IsNullOrEmpty(k.Event)) sb.Append(", event: ").Append(Quote(k.Event));
                sb.Append(" }\n");
            }
        }
        return sb.ToString();
    }

    /// <summary>A starting definition for a weapon kind (sockets, a box model and the usual actions).</summary>
    public static WeaponDefinitionPrototype Template(string id, WeaponKind kind)
    {
        var d = new WeaponDefinitionPrototype { ID = id, Function = new WeaponFunction { Kind = kind } };
        void Socket(string n, WeaponSocketKind k, float x, float y, float z) => d.Sockets.Add(new WeaponSocketDefinition { Name = n, Kind = k, Position = new Vector3(x, y, z) });
        void Part(string n, WeaponPartRole r, Vector3 p, Vector3 s, Vector4 c) => d.Parts.Add(new WeaponPartDefinition { Name = n, Role = r, Position = p, Size = s, Color = c });
        WeaponActionDefinition Act(string n, float dur, bool loop = false) { var a = new WeaponActionDefinition { Name = n, Duration = dur, Loop = loop }; d.Actions.Add(a); return a; }
        var steel = new Vector4(0.2f, 0.2f, 0.22f, 1f);
        var wood = new Vector4(0.42f, 0.27f, 0.15f, 1f);
        switch (kind)
        {
            case WeaponKind.Firearm:
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("SupportHand", WeaponSocketKind.SupportHand, -0.035f, -0.03f, 0f);
                Socket("Muzzle", WeaponSocketKind.Muzzle, 0, 0.06f, 0.165f);
                Socket("MagazineWell", WeaponSocketKind.Magazine, 0, -0.11f, 0f);
                Socket("EjectionPort", WeaponSocketKind.EjectionPort, 0.016f, 0.07f, 0.06f);
                Socket("Sight", WeaponSocketKind.Sight, 0, 0.085f, -0.02f);
                Socket("SlideGrip", WeaponSocketKind.ActionHandle, 0, 0.07f, 0.02f);
                Part("Frame", WeaponPartRole.Frame, new(0, 0.02f, 0.06f), new(0.032f, 0.05f, 0.17f), new(0.12f, 0.12f, 0.13f, 1f));
                Part("Slide", WeaponPartRole.Slide, new(0, 0.06f, 0.07f), new(0.03f, 0.032f, 0.19f), new(0.22f, 0.22f, 0.24f, 1f));
                Part("Magazine", WeaponPartRole.Magazine, new(0, -0.04f, 0.005f), new(0.024f, 0.11f, 0.035f), new(0.3f, 0.27f, 0.2f, 1f));
                Part("Hammer", WeaponPartRole.Hammer, new(0, 0.07f, -0.035f), new(0.01f, 0.02f, 0.012f), steel);
                FirearmActions(d);
                break;
            case WeaponKind.Bow:
                d.Function.Capacity = 1;
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("Nock", WeaponSocketKind.SupportHand, 0, 0, -0.05f);
                Socket("ArrowRest", WeaponSocketKind.Muzzle, 0.02f, 0.03f, 0.02f);
                Part("Riser", WeaponPartRole.Frame, new(0, 0, 0), new(0.03f, 0.25f, 0.04f), wood);
                Part("UpperLimb", WeaponPartRole.String, new(0, 0.38f, 0.03f), new(0.02f, 0.5f, 0.02f), wood);
                Part("LowerLimb", WeaponPartRole.String, new(0, -0.38f, 0.03f), new(0.02f, 0.5f, 0.02f), wood);
                var draw = Act("Draw and loose", 1.2f, loop: true);
                draw.Keys.AddRange(new[]
                {
                    new WeaponActionKey { Time = 0f, Support = "Nock", Event = "Nock" },
                    new WeaponActionKey { Time = 0.6f, Draw = 1f, Support = "Nock" },
                    new WeaponActionKey { Time = 0.85f, Draw = 1f, Support = "Nock", Event = "Loose" },
                    new WeaponActionKey { Time = 0.95f, Support = "Nock" },
                    new WeaponActionKey { Time = 1.2f, Support = "Nock" },
                });
                break;
            case WeaponKind.Throwable:
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("Release", WeaponSocketKind.ThrowRelease, 0, 0.02f, 0.12f);
                Part("Blade", WeaponPartRole.Frame, new(0, 0, 0.09f), new(0.006f, 0.025f, 0.12f), new(0.7f, 0.72f, 0.75f, 1f));
                Part("Handle", WeaponPartRole.Frame, new(0, 0, -0.03f), new(0.015f, 0.022f, 0.1f), wood);
                var t = Act("Throw", 0.6f, loop: true);
                t.Keys.AddRange(new[] { new WeaponActionKey { Time = 0f, Cant = 0f }, new WeaponActionKey { Time = 0.25f, Cant = -40f }, new WeaponActionKey { Time = 0.35f, Cant = 10f, Event = "Release" }, new WeaponActionKey { Time = 0.6f } });
                break;
            case WeaponKind.Shield:
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("Strap", WeaponSocketKind.SupportHand, 0, 0.12f, 0);
                Part("Face", WeaponPartRole.Frame, new(0, 0.05f, 0.06f), new(0.55f, 0.6f, 0.03f), wood);
                var guard = Act("Guard", 0.5f, loop: true);
                guard.Keys.AddRange(new[] { new WeaponActionKey { Time = 0f }, new WeaponActionKey { Time = 0.2f, Cant = 15f, Event = "Guard" }, new WeaponActionKey { Time = 0.5f } });
                break;
            case WeaponKind.Unarmed:
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("Knuckles", WeaponSocketKind.Edge, 0, 0, 0.06f);
                var punch = Act("Strike", 0.45f, loop: true);
                punch.Keys.AddRange(new[] { new WeaponActionKey { Time = 0f }, new WeaponActionKey { Time = 0.15f, Event = "Strike" }, new WeaponActionKey { Time = 0.45f } });
                break;
            default: // blades, blunt weapons
                Socket("Grip", WeaponSocketKind.Grip, 0, 0, 0);
                Socket("Pommel", WeaponSocketKind.SupportHand, 0, 0, -0.12f);
                Socket("Edge", WeaponSocketKind.Edge, 0, 0, 0.75f);
                Part("Blade", WeaponPartRole.Frame, new(0, 0, 0.45f), new(0.008f, 0.05f, 0.7f), new(0.72f, 0.74f, 0.78f, 1f));
                Part("Guard", WeaponPartRole.Frame, new(0, 0, 0.09f), new(0.02f, 0.16f, 0.02f), steel);
                Part("Hilt", WeaponPartRole.Frame, new(0, 0, -0.02f), new(0.025f, 0.025f, 0.18f), wood);
                var swing = Act("Swing", 0.7f, loop: true);
                swing.Keys.AddRange(new[] { new WeaponActionKey { Time = 0f }, new WeaponActionKey { Time = 0.2f, Cant = -60f }, new WeaponActionKey { Time = 0.32f, Cant = 50f, Event = "Strike" }, new WeaponActionKey { Time = 0.7f } });
                break;
        }
        return d;
    }

    /// <summary>The Receiver-style pistol's actions (fire, every handling step, and the reload and ammo-check sequences).</summary>
    public static void FirearmActions(WeaponDefinitionPrototype d)
    {
        WeaponActionDefinition Act(string n, FirearmStep step, float dur, params WeaponActionKey[] keys)
        {
            var a = new WeaponActionDefinition { Name = n, Step = step, Duration = dur };
            a.Keys.AddRange(keys);
            d.Actions.Add(a);
            return a;
        }
        WeaponActionKey K(float t, float slide = 0, float hammer = 1, float cant = 0, float mag = 0, string support = "", string ev = "") =>
            new() { Time = t, Slide = slide, Hammer = hammer, Cant = cant, Magazine = mag, Support = support, Event = ev };

        var fire = Act("Fire", FirearmStep.None, 0.12f, K(0f, ev: "TriggerPull"), K(0.01f, hammer: 0), K(0.04f, slide: 0.07f), K(0.08f), K(0.12f));
        fire.OnFire = true;
        Act("Drop magazine", FirearmStep.EjectMagazine, 0.3f, K(0f), K(0.15f, cant: 29f, mag: 0.03f, support: "MagazineWell"), K(0.3f, mag: 0.12f, ev: "EjectMagazine"));
        Act("Seat magazine", FirearmStep.InsertMagazine, 0.7f, K(0f), K(0.35f, cant: 20f, support: "Pouch"), K(0.6f, cant: 10f, mag: 0.03f, support: "MagazineWell"), K(0.7f, support: "MagazineWell", ev: "InsertMagazine"));
        Act("Rack slide", FirearmStep.RackSlide, 0.5f, K(0f, support: "SlideGrip"), K(0.25f, slide: 0.07f, cant: 14f, support: "SlideGrip"), K(0.5f, support: "SlideGrip", ev: "RackSlide"));
        Act("Slide stop", FirearmStep.SlideStop, 0.25f, K(0f, support: "SlideGrip"), K(0.25f, support: "SlideGrip", ev: "SlideStop"));
        Act("Safety", FirearmStep.ToggleSafety, 0.15f, K(0f), K(0.15f, ev: "ToggleSafety"));
        Act("Check ammo", FirearmStep.PressCheck, 0.6f, K(0f, support: "SlideGrip"), K(0.3f, slide: 0.02f, cant: 8f, support: "SlideGrip"), K(0.6f, support: "SlideGrip", ev: "PressCheck"));
        Act("Cock hammer", FirearmStep.CockHammer, 0.3f, K(0f, hammer: 0), K(0.3f, hammer: 1, ev: "CockHammer"));
        // Preview sequences (no step: the game runs these as separate keys).
        Act("Reload", FirearmStep.None, 1.5f,
            K(0f), K(0.15f, cant: 29f, mag: 0.03f, support: "MagazineWell"), K(0.3f, mag: 0.12f, ev: "EjectMagazine"),
            K(0.65f, cant: 20f, support: "Pouch"), K(0.9f, cant: 10f, mag: 0.03f, support: "MagazineWell"), K(1.0f, support: "MagazineWell", ev: "InsertMagazine"),
            K(1.25f, slide: 0.07f, cant: 14f, support: "SlideGrip", ev: ""), K(1.5f, support: "SlideGrip", ev: "RackSlide"));
    }
}


