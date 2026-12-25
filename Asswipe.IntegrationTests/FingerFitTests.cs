using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.YAML;
using Xunit;
using Xunit.Abstractions;

namespace Asswipe.IntegrationTests;

/// <summary>The human's fingers on the weapons' own surfaces, with the real hand bones, poses and joint limits.</summary>
[Collection("Game")]
public sealed class FingerFitTests(ITestOutputHelper output)
{
    private static readonly Lazy<PrototypeManager> Loaded = new(() =>
    {
        var protos = new Core().PrototypeManager;
        foreach (var folder in new[] { "Weapons", "Poses", "Entities" })
            protos.LoadPrototypesFromDirectory(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", folder));
        return protos;
    });
    private static readonly Lazy<MeshData> Human = new(() => MachineModelTests.Read("Assets/Models/character.fbx"));
    private static readonly Lazy<(HandSocketsComponent Hands, List<IKBoneConstraint> Limits)> Body = new(() =>
    {
        var body = Loaded.Value.SpawnFromPrototype("HumanBody");
        return (body.Get<HandSocketsComponent>(), body.Get<FabrikChainSourceComponent>().Constraints);
    });

    private static Quaternion Turn(Matrix4x4 m) => Matrix4x4.Decompose(m, out _, out var turn, out _) ? Quaternion.Normalize(turn) : Quaternion.Identity;

    private static Finger Read(FingerChain chain)
    {
        var bones = Human.Value.Skeleton!.BoneInfo;
        Matrix4x4 Bind(string bone) { Matrix4x4.Invert(bones[bone].InvBindPose, out var m); return m; }
        var hand = Bind(chain.Hand);
        var toHand = Matrix4x4.CreateTranslation(-hand.Translation) * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(Turn(hand)));
        bool At(string bone, out Matrix4x4 m)
        {
            var world = Bind(bone);
            m = Matrix4x4.CreateFromQuaternion(Turn(world)) * Matrix4x4.CreateTranslation(world.Translation) * toHand;
            return true;
        }
        // The bones in between (the palm's own) stay as they are, so the knuckle's turn at rest is measured from the hand.
        bool Rest(string bone, out Quaternion turn)
        {
            int i = chain.Bones.IndexOf(bone);
            string parent = i > 0 ? chain.Bones[i - 1] : ParentOf(bone);
            turn = Quaternion.Normalize(Quaternion.Concatenate(Turn(Bind(bone)), Quaternion.Inverse(Turn(Bind(parent)))));
            return true;
        }
        HandSkeleton.TurnOf In(string pose)
        {
            var compiled = PoseCache.Compile(Loaded.Value.TryIndex<PosePrototype>(pose)!);
            return (string bone, out Quaternion turn) =>
            {
                Assert.True(compiled.TryFind(bone, out int i), $"{pose}: {bone}");
                turn = Quaternion.Normalize(compiled.Samples[i].Rotation);
                return true;
            };
        }
        bool Limit(string bone, out IKJointConstraintComponent limit)
        {
            var entry = Body.Value.Limits.FirstOrDefault(c => c.BoneName == bone);
            limit = entry.ToComponent();
            return entry.BoneName == bone;
        }
        return HandSkeleton.Read(chain, At, Rest, Rest, In(Body.Value.Hands.OpenPose), In(Body.Value.Hands.FistPose), Limit)!;
    }

    private static string ParentOf(string bone)
    {
        AssimpNodeData? Find(AssimpNodeData node) => node.Children.Any(c => c.Name == bone) ? node : node.Children.Select(Find).FirstOrDefault(f => f != null);
        return Find(Human.Value.Skeleton!.RootNode)!.Name;
    }

    private static WeaponRigSystem.Model Model(WeaponDefinitionPrototype def)
    {
        var mesh = MachineModelTests.Read(def.Skeleton);
        return new(new WeaponSkeleton(mesh.Skeleton!), mesh.Vertices, mesh.Indices, mesh.Skeleton!.BoneInfo.ToDictionary(b => b.Key, b => b.Value.Index));
    }

    [Theory]
    [InlineData("M1911")]
    [InlineData("AR15")]
    [InlineData("ColtPython")]
    [InlineData("Bow")]
    public void FingersCloseOnTheWeapon(string id)
    {
        var def = Loaded.Value.TryIndex<WeaponDefinitionPrototype>(id)!;
        var model = Model(def);
        foreach (var socket in def.Sockets.Where(s => s.Hand.Length > 0))
        {
            string bone = socket.Kind == WeaponSocketKind.Grip ? def.HandBone : def.SupportBone;
            var on = Body.Value.Hands.Find(bone, socket.Hand);
            Assert.NotNull(on);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var surface = HandSkeleton.Around(def, model, socket, on, 0.2f, out var trigger);
            var line = new List<string>();
            foreach (var chain in Body.Value.Hands.Fingers.Where(f => f.Hand == bone))
            {
                var finger = Read(chain);
                if (chain.Trigger) finger.Target = trigger;
                var turns = FingerFit.Close(finger, surface, socket.FingerGap);
                var joints = new Vector3[turns.Length + 1];
                FingerFit.Place(finger, turns, joints, new Quaternion[turns.Length]);
                Assert.True(joints.All(j => float.IsFinite(j.X + j.Y + j.Z)));
                FingerFit.Nearest(joints[^1], surface, out var skin, out _);
                float off = Vector3.Distance(skin, joints[^1]) - finger.Radius - socket.FingerGap;
                if (finger.Target is { } onto) Assert.True(Vector3.Distance(onto, joints[^1]) < 0.004f, $"{id}: the trigger finger is {Vector3.Distance(onto, joints[^1]) * 1000f:0} mm off the trigger");
                else if (socket.Kind == WeaponSocketKind.Grip) Assert.InRange(off, -0.002f, 0.005f);
                line.Add($"{chain.Bones[0]} {off * 1000f:0}" + (finger.Target is { } pad ? $" (trigger {Vector3.Distance(pad, joints[^1]) * 1000f:0})" : "") + $" tip {joints[^1]*1000f:0}");
            }
            output.WriteLine($"{socket.Name}/{socket.Hand}: {surface.Length / 3} triangles, {clock.ElapsedMilliseconds} ms; mm off, trigger at {trigger * 1000f:0}: {string.Join("; ", line)}");
        }
    }
}
