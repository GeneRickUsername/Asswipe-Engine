using System.Numerics;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Body;
using Asswipe.Shared.YAML;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Saving a creature's body parts, and the numbers of a part.</summary>
[Collection("Game")]
public sealed class CreatureAuthoringTests
{
    private static string Shipped => File.ReadAllText(Path.Combine(ScenarioRun.RepositoryRoot(), "Assets", "Prototypes", "Creatures", "ClayGrub.yml"));

    private static CreaturePrototype Grub() => new()
    {
        ID = "ClayGrub", Body = "ClayTorso", Shape = [new() { Bone = "hips", At = new(0, 0.3f, 0), Radius = 0.2f }, new() { Bone = "head", At = new(0, 1.5f, 0.1f), Radius = 0.12f }], Paint = new() { Color = new(0.1f, 0.2f, 0.3f), Pattern = PaintPattern.Spots, PatternColor = new(0.5f, 0, 1), PatternSize = 0.12f },
        Parts =
        [
            new() { Part = "ClayArm", Bone = "chest", Offset = new(0.1f, -0.02f, 0.003f), Rotation = new(0, 0, -0.6f, 0.8f), Scale = 1.25f, Blend = 0.05f, Mirror = true },
            new() { Part = "ClayArm", Bone = "hand.L", Blend = 0f, Shape = [new() { Bone = "upper_arm.L", Radius = 0.07f }, new() { Bone = "hand.L", At = new(0.1f, 0.5f, 0), Radius = 0.05f }], Paint = new() { Color = new(0.7f, 0.6f, 0.5f) } },
        ],
    };

    [Fact]
    public void SavingChangesOnlyTheParts()
    {
        string text = Shipped.Replace("\r\n", "\n"), saved = CreatureAuthoring.Patch(text, Grub())!;
        int from = text.IndexOf("- type: creature\n", StringComparison.Ordinal), after = text.IndexOf("- type: entity", StringComparison.Ordinal);
        Assert.StartsWith(text[..from], saved);
        Assert.EndsWith("\n\n" + text[after..], saved);
        Assert.Null(CreatureAuthoring.Patch(text, new CreaturePrototype { ID = "Other" }));
    }

    [Fact]
    public void WhatIsSavedComesBack()
    {
        string folder = Directory.CreateTempSubdirectory("creature").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.yml"), CreatureAuthoring.Patch(Shipped, Grub())! + CreatureAuthoring.EntityText("Second", "ClayGrub", "creature:Second"));
            var protos = new Core().PrototypeManager;
            protos.LoadPrototypesFromDirectory(folder);
            var (was, now) = (Grub(), protos.TryIndex<CreaturePrototype>("ClayGrub")!);
            Assert.Equal(was.Body, now.Body);
            Assert.Equal(was.Parts.Count, now.Parts.Count);
            static IEnumerable<(string, Vector3, float)> Clay(CreaturePrototype c) => c.Shape.Concat(c.Parts.SelectMany(p => p.Shape)).Select(b => (b.Bone, b.At, b.Radius));
            Assert.Equal(Clay(was), Clay(now));
            static IEnumerable<(Vector3, PaintPattern, Vector3, float)?> Paints(CreaturePrototype c) =>
                c.Parts.Select(p => p.Paint).Prepend(c.Paint).Select(p => p == null ? ((Vector3, PaintPattern, Vector3, float)?)null : (p.Color, p.Pattern, p.PatternColor, p.PatternSize));
            Assert.Equal(Paints(was), Paints(now));
            foreach (var (a, b) in was.Parts.Zip(now.Parts))
            {
                Assert.Equal((a.Part, a.Bone, a.Scale, a.Blend, a.Mirror), (b.Part, b.Bone, b.Scale, b.Blend, b.Mirror));
                Assert.True(Vector3.Distance(a.Offset, b.Offset) < 1e-5f && MathF.Abs(Quaternion.Dot(a.Rotation, b.Rotation)) > 0.99999f);
            }
            var second = protos.TryGetEntityPrototype("Second")!;
            Assert.Equal("creature:Second", second.Components["LoadMesh"]["meshPath"].ToString());
            Assert.Contains("Body", second.Components.Keys);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void NumbersStayInWhatCanBeMade()
    {
        var joint = Grub().Parts[0];
        var rules = new CreatureEditorRulesPrototype();
        var numbers = PartProperty.Of(joint, rules).ToList();
        foreach (var n in numbers) { string was = n.Show(); Assert.True(PropertyTable.Apply(n, was)); Assert.Equal(was, n.Show()); }
        PropertyTable.Apply(numbers[0], "-5");
        PropertyTable.Apply(numbers[1], "0");
        Assert.Equal((0f, rules.LeastPartSize), (joint.Blend, joint.Scale));
        PropertyTable.Apply(numbers[0], "500");
        Assert.Equal(rules.MostBlend, joint.Blend);
    }
}
