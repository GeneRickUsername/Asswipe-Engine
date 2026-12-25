using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Systems.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>The guns' actions, worked from their own prototypes without a game: trigger and hands in, shots and cases out.</summary>
public sealed class WeaponMechanismTests
{
    private const float Frame = 1f / 60f;

    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Weapons"));
        return protos;
    });

    private sealed class Gun
    {
        public readonly WeaponDefinitionPrototype Def;
        public FirearmComponent F = new();
        public readonly List<MechanismEvent> Events = new();
        public readonly Dictionary<string, float> Most = new();
        public WeaponMechanism M => Def.Mechanism!;

        public Gun(string id)
        {
            Def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>(id)!;
            MechanismHandling.Initialize(ref F, Def);
            F.Drawn = true;
        }

        public float X(string part) => F.Mechanism!.X[M.IndexOf(part)];
        public int Count(MechanismEvent what) => Events.Count(e => e == what);

        public void Run(float seconds, bool trigger = false, bool pull = false)
        {
            for (float t = 0f; t < seconds; t += Frame, pull = false)
            {
                MechanismHandling.Advance(ref F, M, trigger, pull, Frame, Events);
                foreach (var part in M.Parts) Most[part.Name] = MathF.Max(Most.GetValueOrDefault(part.Name), X(part.Name));
            }
        }

        public void Shoot() => Run(0.5f, pull: true);

        public void Do(FirearmStep step)
        {
            Assert.True(MechanismHandling.TryStart(ref F, M, step), F.Refused);
            Run(F.StepLength + 0.3f);
        }
    }

    [Fact]
    public void TheM1911FiresOncePerPullAndLocksOpenWhenEmpty()
    {
        var gun = new Gun("M1911");
        gun.Shoot();
        Assert.Empty(gun.Events); // nothing is cocked
        gun.Do(FirearmStep.RackSlide);
        Assert.Equal((ChamberState.Live, true, 6), (gun.F.Chamber, gun.F.HammerCocked, gun.F.MagazineRounds));

        gun.Most.Clear();
        gun.Run(1f, trigger: true); // held: the disconnector keeps it at one
        Assert.Equal((1, 1, 0), (gun.F.ShotsFired, gun.Count(MechanismEvent.CaseOut), gun.F.DryFires));
        Assert.Equal((ChamberState.Live, true, 5), (gun.F.Chamber, gun.F.HammerCocked, gun.F.MagazineRounds));
        Assert.Equal(0f, gun.X("Slide"), 4);
        Assert.True(gun.Most["Barrel"] > 0.001f);

        gun.Run(0.2f);
        for (int i = 0; i < 6; i++) gun.Shoot();
        Assert.Equal(7, gun.F.ShotsFired);
        Assert.True(gun.F.SlideLocked);
        Assert.True(gun.X("Slide") > 0.035f);
        gun.Shoot();
        Assert.Equal((7, 0), (gun.F.ShotsFired, gun.F.DryFires));

        gun.Do(FirearmStep.EjectMagazine);
        Assert.False(gun.F.MagazineInserted);
        gun.Do(FirearmStep.InsertMagazine);
        Assert.True(gun.F.SlideLocked);
        gun.Do(FirearmStep.SlideStop);
        Assert.Equal((false, ChamberState.Live, 6), (gun.F.SlideLocked, gun.F.Chamber, gun.F.MagazineRounds));
        gun.Shoot();
        Assert.Equal(8, gun.F.ShotsFired);
    }

    [Fact]
    public void TheSafetyAndThePressCheckChangeNothingElse()
    {
        var gun = new Gun("M1911");
        gun.Do(FirearmStep.RackSlide);
        gun.Do(FirearmStep.PressCheck);
        Assert.Equal((ChamberState.Live, ChamberState.Live, 0), (gun.F.CheckedChamber, gun.F.Chamber, gun.F.RoundsEjected));
        gun.Do(FirearmStep.ToggleSafety);
        gun.Shoot();
        Assert.Equal(0, gun.F.ShotsFired);
        gun.Do(FirearmStep.ToggleSafety);
        gun.Shoot();
        Assert.Equal(1, gun.F.ShotsFired);
    }

    [Fact]
    public void TheArKeepsFiringOnAutoAndNotOnSemi()
    {
        var gun = new Gun("AR15");
        gun.Do(FirearmStep.RackSlide);
        Assert.Equal((ChamberState.Live, true), (gun.F.Chamber, gun.F.HammerCocked));
        gun.Run(0.5f, trigger: true);
        Assert.Equal(1, gun.F.ShotsFired);
        gun.Run(0.2f);

        gun.Do(FirearmStep.ToggleSafety);
        gun.Run(1f, trigger: true);
        Assert.InRange(gun.F.ShotsFired, 11, 17); // 600 to 960 a minute
        int fired = gun.F.ShotsFired;
        gun.Run(0.5f);
        Assert.InRange(gun.F.ShotsFired, fired, fired + 1);
        gun.Run(3f, trigger: true);
        Assert.True(30 == gun.F.ShotsFired, FirearmMechanics.Describe(gun.F) + $" ejected {gun.F.RoundsEjected} dry {gun.F.DryFires} x {string.Join(" ", gun.F.Mechanism!.X)}");
        Assert.True(gun.F.SlideLocked);

        gun.Run(0.2f);
        gun.Do(FirearmStep.EjectMagazine);
        gun.Do(FirearmStep.InsertMagazine);
        gun.Do(FirearmStep.SlideStop);
        gun.Do(FirearmStep.ToggleSafety);
        Assert.True(gun.F.Safety);
        gun.Shoot();
        Assert.Equal(30, gun.F.ShotsFired);
    }

    [Fact]
    public void ThePythonTurnsItsCylinderBothWaysOfFiring()
    {
        var gun = new Gun("ColtPython");
        gun.Shoot(); // double action
        Assert.Equal((1, 1), (gun.F.ShotsFired, gun.F.Mechanism!.AtHammer));
        gun.Do(FirearmStep.CockHammer);
        Assert.Equal((true, 2), (gun.F.HammerCocked, gun.F.Mechanism.AtHammer));
        gun.Shoot();
        Assert.Equal((2, 2), (gun.F.ShotsFired, gun.F.Mechanism.AtHammer));
        for (int i = 0; i < 4; i++) gun.Shoot();
        Assert.Equal((6, 0), (gun.F.ShotsFired, gun.F.DryFires));
        gun.Shoot();
        Assert.Equal((6, 1), (gun.F.ShotsFired, gun.F.DryFires));

        gun.Do(FirearmStep.EjectMagazine);
        Assert.True(gun.X("Crane") > 0.03f);
        gun.Shoot();
        Assert.Equal(6, gun.F.ShotsFired);
        gun.Do(FirearmStep.InsertMagazine);
        Assert.Equal((0f, 6), (gun.X("Crane"), gun.F.TotalRounds - gun.F.Pouch.Sum()));
        gun.Shoot();
        Assert.Equal(7, gun.F.ShotsFired);
    }

    /// <summary>How fast the game runs changes nothing.</summary>
    [Fact]
    public void AShotIsTheSameAtAnyFrameRate()
    {
        foreach (float frame in new[] { 1f / 20f, 1f / 144f })
        {
            var gun = new Gun("AR15");
            gun.Do(FirearmStep.RackSlide);
            gun.Do(FirearmStep.ToggleSafety);
            var other = new Gun("AR15");
            other.Do(FirearmStep.RackSlide);
            other.Do(FirearmStep.ToggleSafety);
            gun.Run(1f, trigger: true);
            for (float t = 0f; t < 1f; t += frame) MechanismHandling.Advance(ref other.F, other.M, true, false, frame, other.Events);
            Assert.InRange(other.F.ShotsFired, gun.F.ShotsFired - 1, gun.F.ShotsFired + 1);
        }
    }

    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    [InlineData("ColtPython")]
    [InlineData("Bow")]
    public void EveryPartAndSocketIsOnABoneOfItsModel(string id)
    {
        var def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>(id)!;
        var mesh = MachineModelTests.Read(def.Skeleton);
        var bones = mesh.Skeleton!.BoneNames.ToHashSet();
        foreach (var part in def.Mechanism?.Parts ?? new()) if (part.Bone.Length > 0) Assert.Contains(part.Bone, bones);
        foreach (var link in def.Mechanism?.Links ?? new())
            foreach (var name in new[] { link.Part, link.By, link.Cut, link.Needs })
                Assert.True(name.Length == 0 || def.Mechanism!.IndexOf(name) >= 0, $"{link.Kind}: {name}");
        foreach (var socket in def.Sockets) if (socket.Bone.Length > 0) Assert.Contains(socket.Bone, bones);
        var used = mesh.Vertices.Select(v => (int)(v.UV1.X * def.Materials.Count)).Distinct().Order();
        Assert.Equal(Enumerable.Range(0, def.Materials.Count), used);
        Assert.All(mesh.Vertices, v => Assert.Equal(1f, v.BoneWeights.X + v.BoneWeights.Y + v.BoneWeights.Z + v.BoneWeights.W, 3));
    }

    [Fact]
    public void TheBowstringKeepsItsLengthWhenDrawn()
    {
        var def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>("Bow")!;
        var skeleton = MachineModelTests.Read(def.Skeleton).Skeleton!;
        Vector3 At(string bone) { Assert.True(Matrix4x4.Invert(skeleton.BoneInfo[bone].InvBindPose, out var bind)); return bind.Translation; }
        Vector3 nock = At(def.Bow!.Nock), pulled = nock - Vector3.UnitZ * def.Function.DrawLength;
        Assert.True(Vector3.Distance(nock, def.FindSocket(WeaponSocketKind.Nock)!.Position) < 1e-4f);
        Assert.True(Vector3.Distance(nock, At(def.Bow.Arrow)) < 1e-4f);
        foreach (var limb in def.Bow.Limbs)
        {
            float angle = BowBend.Angle(At(limb.Root), At(limb.Outer), limb.Tip, nock, pulled);
            var tip = BowBend.TipAt(At(limb.Root), At(limb.Outer), limb.Tip, angle);
            Assert.Equal(Vector3.Distance(limb.Tip, nock), Vector3.Distance(tip, pulled), 3);
            Assert.True(tip.Z < limb.Tip.Z - 0.05f && MathF.Abs(tip.Y) < MathF.Abs(limb.Tip.Y));
            Assert.True(MathF.Abs(BowBend.Angle(At(limb.Root), At(limb.Outer), limb.Tip, nock, nock)) < 0.01f);
        }
    }

    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    [InlineData("ColtPython")]
    [InlineData("Bow")]
    public void SavingFromTheEditorKeepsEverything(string id)
    {
        var def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>(id)!;
        string yaml = WeaponActions.ToYaml(WeaponActions.Clone(def));
        string folder = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(folder, id + ".yml"), yaml);
        var protos = new Core().PrototypeManager;
        protos.LoadPrototypesFromDirectory(folder);
        Directory.Delete(folder, true);
        var back = protos.TryIndex<WeaponDefinitionPrototype>(id)!;
        Assert.Equal(yaml, WeaponActions.ToYaml(back));
        Assert.Equal(def.Mechanism?.Links.Count, back.Mechanism?.Links.Count);
        Assert.Equal(def.Mechanism?.Parts.Sum(p => p.Travel + p.Mass) ?? 0f, back.Mechanism?.Parts.Sum(p => p.Travel + p.Mass) ?? 0f, 3);
        Assert.Equal(def.Skeleton, back.Skeleton);
        Assert.Equal(def.Bow?.Limbs.Count, back.Bow?.Limbs.Count);
    }

    private static WeaponActionSimulator Bench(string id)
    {
        var sim = new WeaponActionSimulator();
        sim.Reset(WeaponActions.Clone(Loaded.Value.TryIndex<WeaponDefinitionPrototype>(id)!));
        return sim;
    }

    private static void Wait(WeaponActionSimulator sim, float seconds)
    {
        for (float t = 0f; t < seconds; t += Frame) sim.Advance(Frame);
    }

    /// <summary>In the Weapon Editor the mouse takes the slide and the magazine, and the gun works on.</summary>
    [Fact]
    public void AGunIsWorkedByDraggingItsParts()
    {
        var sim = Bench("M1911");
        int slide = sim.Mechanism!.IndexOf(sim.Mechanism.Handle), magazine = sim.Mechanism.IndexOf(sim.Mechanism.Magazine);
        float travel = sim.Mechanism.Parts[slide].Travel;
        for (float x = 0f; x < travel; x += 0.004f) { sim.Hold(slide, x); sim.Advance(Frame); }
        sim.Hold(slide, travel);
        Wait(sim, 0.2f);
        Assert.True(sim.Firearm.Mechanism!.X[slide] > travel * 0.95f);
        sim.LetGo();
        Wait(sim, 0.3f);
        Assert.Equal(ChamberState.Live, sim.Firearm.Chamber);
        int left = sim.Firearm.MagazineRounds;

        sim.Apply("TriggerPull");
        Wait(sim, 0.5f);
        Assert.Contains("bang", sim.Log);
        Assert.Equal(left - 1, sim.Firearm.MagazineRounds);

        sim.Hold(magazine, 1f);
        Wait(sim, 0.2f);
        sim.LetGo();
        Assert.False(sim.Firearm.MagazineInserted);
        sim.Hold(magazine, 0f);
        Wait(sim, 0.2f);
        sim.LetGo();
        Assert.True(sim.Firearm.MagazineInserted);
        Assert.Contains("magazine in", sim.Describe() + string.Join('\n', sim.Log));
    }

    [Fact]
    public void AStringThatIsLetGoSnapsBackAndThrowsTheArrow()
    {
        var sim = Bench("Bow");
        sim.HoldString(9f);
        sim.Advance(Frame);
        Assert.Equal(sim.Definition!.Function.DrawLength, sim.String.Pull);
        Assert.True(sim.ArrowNocked);
        sim.Loose();
        Assert.Equal(1, sim.ArrowsLoosed);
        float past = 0f;
        for (int i = 0; i < 240; i++) { sim.Advance(Frame); past = MathF.Min(past, sim.String.Pull); }
        Assert.True(past < 0f);
        Assert.Equal(0f, sim.String.Pull, 2);
    }

    [Fact]
    public void ARenamedPartKeepsItsLinks()
    {
        var m = WeaponActions.Clone(Loaded.Value.TryIndex<WeaponDefinitionPrototype>("M1911")!).Mechanism!;
        int links = m.Links.Count(l => l.Part == "Slide" || l.By == "Slide" || l.Cut == "Slide" || l.Needs == "Slide");
        Assert.True(MechanismRows.Rename(m, m.Parts[m.IndexOf("Slide")], "Bolt carrier"));
        Assert.Equal(links, m.Links.Count(l => l.Part == "Bolt carrier" || l.By == "Bolt carrier" || l.Cut == "Bolt carrier" || l.Needs == "Bolt carrier"));
        Assert.Equal("Bolt carrier", m.Handle);
        Assert.False(MechanismRows.Rename(m, m.Parts[0], "Bolt carrier"));
    }

    [Theory]
    [InlineData("M1911", 1f / 60f)]
    [InlineData("AR15", 1f / 60f)]
    [InlineData("AR15", 1f / 10f)]
    public void PullingTheHandlePastItsEndTakesTheGunAlong(string id, float frame)
    {
        var gun = new Gun(id);
        int handle = gun.M.IndexOf(gun.M.Handle);
        var way = Vector3.Normalize(gun.M.Parts[handle].Axis);
        Vector3 lever = gun.Def.FindSocket(WeaponSocketKind.ActionHandle)!.Position - gun.Def.FindSocket(WeaponSocketKind.Grip)!.Position;
        var tug = new WeaponTugComponent();
        float Pull(float over)
        {
            var held = new HeldPartComponent { Part = handle, At = gun.M.Parts[handle].Travel, Over = over };
            for (float t = 0f; t < 1.5f; t += frame)
            {
                MechanismHandling.Advance(ref gun.F, gun.M, false, false, frame, gun.Events, held);
                WeaponTug.Run(ref tug, gun.M.Hold, way * WeaponTug.Force(gun.M, gun.F, held), lever, Vector3.Zero, frame);
            }
            return Vector3.Dot(tug.Offset, way);
        }
        float atEnd = Pull(0f), past = Pull(0.08f);
        Assert.InRange(atEnd, 0.01f, 0.06f); // its springs alone
        Assert.InRange(past, atEnd + 0.015f, 0.15f);
        Assert.InRange(tug.Turn.Length(), 0.02f, 0.6f);
        bool moves = true;
        for (float t = 0f; t < 3f && moves; t += frame) moves = WeaponTug.Run(ref tug, gun.M.Hold, Vector3.Zero, lever, Vector3.Zero, frame);
        Assert.False(moves);
        Assert.Equal(Vector3.Zero, tug.Offset);
    }
}
