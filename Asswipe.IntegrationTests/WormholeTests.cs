using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Passes;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Sight;
using Asswipe.Shared.Data.Wormholes;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Where things come out of a wormhole, how they are turned, and how far away what is behind it seems.</summary>
public sealed class WormholeTests
{
    private static Quaternion Around(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);

    /// <summary>One mouth at the origin, the other far off, turned and on a slope.</summary>
    private static Wormhole Tilted() => new(new WormholeEnd(default, Around(Vector3.UnitY, 30f)),
        new WormholeEnd(new Vector3D<double>(8000, 20, -16000), Quaternion.Normalize(Around(Vector3.UnitX, 25f) * Around(Vector3.UnitY, -110f))), 3.0);

    private static Wormhole Level() => new(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(100, 0, 0), Quaternion.Identity), 3.0);

    private static void Same(Vector3 expected, Vector3 actual, float within = 1e-3f) => Assert.True(Vector3.Distance(expected, actual) < within, $"{actual} instead of {expected}");

    [Theory]
    [InlineData("wormhole_view.frag"), InlineData("probe_trace.comp"), InlineData("probe_mark.comp"), InlineData("reflect_trace.comp"), InlineData("deferred_lighting.frag")]
    public void ShadersCompile(string file)
    {
        var kind = file.EndsWith(".comp") ? Silk.NET.Shaderc.ShaderKind.ComputeShader : Silk.NET.Shaderc.ShaderKind.FragmentShader;
        using var compiler = new RuntimeShaderCompiler();
        Assert.NotEmpty(compiler.LoadShaderFromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", file), kind));
    }

    [Fact]
    public void TheCameraComesCloseWithoutAJumpAndHasRoomBehindThePlayer()
    {
        const double usual = 3.0, close = 1.0, near = 4.5, gap = 0.15, step = 0.01, length = 6.0;
        double Camera(double x) => WormholeZoom.Length(usual, x < 0 ? -x : x > length ? x - length : Math.Min(x, length - x), x is >= 0 and <= length, close, near, gap);
        // Toward one mouth, through the throat, and away from the other.
        double before = Camera(-8.0);
        Assert.Equal(usual, before, 1e-9);
        for (double x = -8.0; x < length + 8.0; x += step)
        {
            double now = Camera(x);
            Assert.True(Math.Abs(now - before) <= step * 1.02, $"moves {now - before} m in a step of {step} m at {x}");
            if (x is >= 0 and <= length) Assert.True(now <= close + 1e-9);
            // Behind them there is the mouth that they came out of.
            if (x > 0 && x <= length) Assert.True(now <= x + gap + 1e-9, $"{now} m at {x}");
            if (x > length) Assert.True(now <= x - length + gap + 1e-9, $"{now} m at {x - length} from the mouth");
            before = now;
        }
        Assert.Equal(close, Camera(length / 2.0), 1e-9);
        Assert.Equal(gap, Camera(0.0), 1e-9);
        Assert.Equal(usual, Camera(length + 8.0), 1e-9);
        // One that is closer than that anyway doesn't go further off.
        Assert.True(WormholeZoom.Length(0.5, 2.0, false, close, near, gap) <= 0.5);
    }

    [Fact]
    public void LightIsTurnedMoreTheCloserItPasses()
    {
        const double fall = 1.4;
        // Added up in many even steps from far away to the closest point, and twice for both sides of it.
        double Slowly(double share)
        {
            const int steps = 200_000;
            double sum = 0.0;
            for (int i = 0; i < steps; i++) sum += 1.0 / Math.Sqrt(1.0 - Math.Pow(Math.Sin(Math.PI / 2.0 * (i + 0.5) / steps) * share, fall)) - 1.0;
            return sum * Math.PI / steps;
        }
        var past = WormholeBend.Table(WormholeBend.Past, fall);
        var through = WormholeBend.Table(WormholeBend.Through, fall);
        foreach (double share in new[] { 0.1, 0.3, 0.5, 0.8, 0.95 })
        {
            Assert.Equal(Slowly(share), WormholeBend.Past(share, fall), 1e-3);
            Assert.Equal(Slowly(share), WormholeBend.Read(past, (float)share), 0.02 + Slowly(share) * 0.02);
            Assert.True(WormholeBend.Read(past, (float)share) > WormholeBend.Read(past, (float)share * 0.9f));
            Assert.True(WormholeBend.Read(through, (float)share) > WormholeBend.Read(through, (float)share * 0.9f));
        }
        // Straight on nothing is turned, and at the rim light that just gets in runs as far around as light that just doesn't.
        Assert.Equal(0f, past[0], 1e-6f);
        Assert.Equal(0f, through[0], 1e-6f);
        Assert.InRange(through[^1] / past[^1], 0.8f, 1.25f);
    }

    /// <summary>How far around the mouth light goes from a place to a lamp when it meets the mouth that far off its middle. As MouthSwept in mouths.glsl.</summary>
    private static double Swept(float[] through, double at, double near, double far, double throat)
    {
        double off = 1.0 - (1.0 - at) * (1.0 - at);
        return 2.0 * Math.Asin(off) - Math.Asin(off * near) - Math.Asin(off * far) + WormholeBend.Read(through, (float)off) + throat * off / Math.Sqrt(1.0 - off * off);
    }

    /// <summary>What a lamp gives through a mouth against what it would give one meter away. As MouthShine in mouths.glsl.</summary>
    private static double Spread(float[] through, double at, double near, double far, double throat)
    {
        const double last = 0.99, step = 1.0 / (WormholeBend.Entries - 1);
        double a = Math.Max(at - step, 0.0), b = Math.Min(at + step, last), off = 1.0 - (1.0 - at) * (1.0 - at);
        double grows = (Swept(through, b, near, far, throat) - Swept(through, a, near, far, throat)) / ((b - a) * (2.0 - a - b));
        return off / Math.Sin(Swept(through, at, near, far, throat)) / (grows * Math.Sqrt(1.0 - off * off * near * near) * Math.Sqrt(1.0 - off * off * far * far));
    }

    /// <summary>All light that a lamp sends into a mouth comes out of the other one, however it is bent on the way.</summary>
    [Theory]
    [InlineData(1.5, 2.0, 0.0), InlineData(3.0, 1.2, 0.0), InlineData(4.0, 5.0, 2.0)]
    public void NoLightIsLostOrMadeInAMouth(double place, double lamp, double throat)
    {
        const double radius = 2.0;
        double near = 1.0 / place, far = 1.0 / lamp, arrives = 0.0;
        var through = WormholeBend.Table(WormholeBend.Through, 1.4);
        // Added up over the ball around the near mouth that the place is on, ring by ring, as far as light doesn't go around more than half.
        const int steps = 20_000;
        double last = 0.0, sent = 0.0;
        for (int i = 0; i < steps; i++)
        {
            double at = (i + 0.5) / steps * 0.99, angle = Swept(through, at, near, far, throat);
            if (angle >= Math.PI - 0.05) break;
            double off = 1.0 - (1.0 - at) * (1.0 - at), next = Swept(through, (i + 1.0) / steps * 0.99, near, far, throat);
            double strength = Spread(through, at, near, far, throat) * near * near * far * far / (radius * radius);
            arrives += strength * Math.Sqrt(1.0 - off * off * near * near) * 2.0 * Math.PI * Math.Sin(angle) * (next - last) * place * place * radius * radius;
            last = next;
            double edge = 1.0 - Math.Pow(1.0 - (i + 1.0) / steps * 0.99, 2);
            sent = 2.0 * Math.PI * (1.0 - Math.Sqrt(1.0 - edge * edge * far * far));
        }
        Assert.InRange(arrives / sent, 0.97, 1.03);
        // Straight through the middle of one that bends nothing, it seems as far off as it does to people.
        double straight = Spread(new float[WormholeBend.Entries], 1e-4, near, far, throat), seems = place * lamp * radius / Math.Sqrt(straight);
        Assert.Equal(new Wormhole(default, default, radius).Seems((place - 1.0) * radius, throat * radius, (lamp - 1.0) * radius), seems, seems * 0.05);
    }

    [Fact]
    public void ThereAndBackIsTheSamePlaceTurnedTheSameWay()
    {
        var hole = Tilted();
        var random = new Random(3);
        for (int i = 0; i < 200; i++)
        {
            var point = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f)) * (1.5f + random.NextSingle() * 3f);
            var there = hole.Across(point.ToDouble(), out var turn);
            // As deep in one as it is out of the other.
            Assert.Equal(6.0 - point.Length(), (there - hole.Far.Center).Length, 1e-4);
            var back = hole.Back.Across(there, out var again);
            Same(point, back.ToFloat());
            Same(new Vector3(1, 2, 3), Vector3.Transform(new Vector3(1, 2, 3), again * turn), 2e-3f);
        }
    }

    /// <summary>The surfaces are the same surface: small steps along it turn as bodies do, so no one becomes their mirror image.</summary>
    [Fact]
    public void NoOneIsMirrored()
    {
        var hole = Tilted();
        Vector3 on = Vector3.Normalize(new Vector3(1f, 0.4f, -2f)) * 3f;
        var there = hole.Across(on.ToDouble(), out var turn);
        foreach (var way in (Vector3[])[Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ])
        {
            var step = way * 0.01f;
            // Going in is going out, so the way toward the middle turns with it as well.
            Same(Vector3.Transform(step, turn), (hole.Across((on + step).ToDouble(), out _) - there).ToFloat(), 2e-4f);
        }
    }

    [Fact]
    public void StraightInIsStraightOutAndLevelStaysLevel()
    {
        var hole = Level();
        var out1 = hole.Across(new Vector3D<double>(0, 0, 3), out var turn);
        Same(new Vector3(100, 0, -3), out1.ToFloat());
        Same(-Vector3.UnitZ, Vector3.Transform(-Vector3.UnitZ, turn));
        Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, turn));
        for (int angle = 0; angle < 360; angle += 20)
        {
            hole.Across(new Vector3D<double>(3 * Math.Sin(angle), 0, 3 * Math.Cos(angle)), out turn);
            Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, turn));
        }
        // 15 degrees above the middle tips a body by 30.
        hole.Across(new Vector3D<double>(0, 3 * Math.Sin(Math.PI / 12), 3 * Math.Cos(Math.PI / 12)), out turn);
        Assert.Equal(MathF.Cos(MathF.PI / 6f), Vector3.Transform(Vector3.UnitY, turn).Y, 1e-3f);
    }

    /// <summary>A whole ball stands over the floor, between two places on a round world where up is not the same way.</summary>
    [Fact]
    public void ARaisedMouthJoinsTheFloorsAndKeepsPeopleUpright()
    {
        var over = Around(Vector3.UnitZ, -76f);
        Vector3 up = Vector3.Transform(Vector3.UnitY, over);
        var floor = new Vector3D<double>(3000, -2300, 0);
        var hole = new Wormhole(new WormholeEnd(new(0, 1, 0), Around(Vector3.UnitY, 40f)), new WormholeEnd(floor + up.ToDouble(), over), 1.5, Raise: 1.0);
        for (int angle = 0; angle < 360; angle += 20)
        {
            var way = new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
            Assert.False(hole.Takes((way * 1.51f).ToDouble()));
            Assert.True(hole.Takes((way * 1.49f).ToDouble()));
            var feet = hole.Carry((way * 1.49f).ToDouble(), out var turn);
            Same(up, Vector3.Transform(Vector3.UnitY, turn));
            Assert.Equal(0.0, Vector3D.Dot(feet - floor, up.ToDouble()), 1e-3);
            Assert.Equal(1.51, (feet - floor).Length, 1e-3);
            Assert.False(hole.Back.Takes(feet));
            Same(way * 1.49f, hole.Back.Carry(feet, out _).ToFloat(), 2e-3f);
        }
    }

    [Fact]
    public void AMouthMakesWhatIsBehindItLookSmaller()
    {
        var hole = Level();
        Assert.Equal(87, hole.Seems(10, 10), 0.5);
        Assert.Equal(2000, hole.Reach(2000, 0), 1e-6);
        Assert.Equal(350, hole.Reach(2000, 7), 2.0);
        Assert.Equal(60, hole.Reach(2000, 47), 1.0);
        Assert.Equal(2000, hole.Seems(47, hole.Reach(2000, 47)), 1e-6);
    }

    [Fact]
    public void ALineGoesThroughAndLeavesTheMouthForGood()
    {
        var hole = Level();
        var pieces = Wormhole.Along([hole, hole.Back], new Vector3D<double>(0, 0, 10), -Vector3.UnitZ, 50f, most: 4);
        Assert.Equal(2, pieces.Count);
        Assert.Equal((7f, 43f, 7f), (pieces[0].Length, pieces[1].Length, pieces[1].Before));
        Same(new Vector3(100, 0, -3), pieces[1].Origin.ToFloat());
        Same(-Vector3.UnitZ, pieces[1].Direction);
        // Two mouths that face each other would go on forever.
        var facing = new Wormhole(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(0, 0, 20), Quaternion.Identity), 3.0);
        pieces = Wormhole.Along([facing, facing.Back], new Vector3D<double>(0, 0, 10), -Vector3.UnitZ, 1000f, most: 4);
        Assert.Equal(5, pieces.Count);
        Assert.Equal(1000f, pieces.Sum(p => p.Length), 0.01f);
        Assert.Single(Wormhole.Along([hole], new Vector3D<double>(4, 0, 10), -Vector3.UnitZ, 50f, most: 4));
    }

    [Fact]
    public void SomethingSoundsAsFarAwayAsItLooks()
    {
        var hole = new Wormhole(new WormholeEnd(default, Quaternion.Identity), new WormholeEnd(new Vector3D<double>(8000, 0, 0), Quaternion.Identity), 3.0);
        Wormhole[] holes = [hole, hole.Back];
        // The design doc: 7 m before a mouth, 20 m past it.
        Assert.Equal(27 + 2 * 7 * 20 / 3.0, Wormhole.Apparent(holes, new(0, 0, 10), new(8000, 0, 23), out var through), 1e-6);
        Assert.Equal(hole, through);
        Assert.Equal(5.0, Wormhole.Apparent(holes, new(0, 0, 10), new(0, 0, 15), out through), 1e-6);
        Assert.Null(through);
        // Walking through changes nothing.
        double before = Wormhole.Apparent(holes, new(0, 0, 3.001), new(8000, 0, -23), out _);
        double after = Wormhole.Apparent(holes, hole.Across(new Vector3D<double>(0, 0, 2.999), out _), new(8000, 0, -23), out _);
        Assert.InRange(Math.Abs(before - after), 0.0, 0.05);
    }

    private static Wormhole Long(double length = 4.0) => Tilted() with { Length = length, Throat = new Vector3D<double>(8000, 0, 0) };

    [Fact]
    public void TheThroatLeadsFromOneMouthToTheOther()
    {
        var hole = Long();
        var random = new Random(5);
        for (int i = 0; i < 200; i++)
        {
            Vector3 normal = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() * 0.5f, random.NextSingle() - 0.5f));
            normal = Vector3.Transform(normal, hole.Near.Facing);
            var surface = hole.Near.Center + (normal * 3f).ToDouble();
            var inside = WormholeThroat.Into(hole, surface, out var turn);
            Assert.True(WormholeThroat.Holds(hole, inside));
            var place = WormholeThroat.At(hole, inside);
            Assert.Equal(0.0, place.Depth, 1e-4);
            // In is in, and the other end sees the same place from the other side.
            Same(-Vector3.UnitZ, Vector3.Transform(-normal, turn), 2e-3f);
            var other = WormholeThroat.At(hole.Back, inside);
            Assert.Equal((-place.Side, place.Up, 4.0 - place.Depth), (other.Side, other.Up, other.Depth));
            // Straight through comes out where it would without a throat, turned the same way.
            var end = WormholeThroat.PointAt(hole, place with { Depth = 4.0 });
            var there = WormholeThroat.Out(hole.Back, end, out var again);
            var direct = hole.Across(surface, out var whole);
            Same(Vector3.Zero, (there - direct).ToFloat(), 2e-3f);
            Same(Vector3.Transform(new Vector3(1, 2, 3), whole), Vector3.Transform(new Vector3(1, 2, 3), again * turn), 4e-3f);
            // And back out by the same end.
            Same(Vector3.Zero, (WormholeThroat.Out(hole, inside, out _) - surface).ToFloat(), 2e-3f);
        }
    }

    /// <summary>Mouths that stand on the floor as whole balls: the throat's floor lies as far below the middle as the floors outside.</summary>
    [Fact]
    public void ARaisedMouthHasALowerFloorInItsThroat()
    {
        var hole = new Wormhole(new WormholeEnd(new(0, 1, 0), Around(Vector3.UnitY, 40f)), new WormholeEnd(new(3000, 1, 0), Around(Vector3.UnitZ, -76f)), 1.5, 4.0, new Vector3D<double>(8000, 0, 0), Raise: 1.0);
        Wormhole[] holes = [hole, hole.Back];
        for (int angle = 0; angle < 360; angle += 20)
        {
            var way = new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
            // Feet on the floor stay on it, all the way through, and come out where they would without a throat.
            var feet = WormholeThroat.Enter(hole, (way * 1.49f).ToDouble(), out var turn);
            var place = WormholeThroat.At(hole, feet);
            Assert.Equal((0.0, 0.01), (Math.Round(place.Up, 3), Math.Round(place.Depth, 3)));
            Same(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, turn));
            var there = WormholeThroat.Leave(hole.Back, WormholeThroat.PointAt(hole, place with { Depth = 4.01 }), out var again);
            Same(Vector3.Zero, (there - hole.Carry((way * 1.49f).ToDouble(), out var whole)).ToFloat(), 2e-3f);
            Same(Vector3.Transform(new Vector3(1, 2, 3), whole), Vector3.Transform(new Vector3(1, 2, 3), again * turn), 4e-3f);
            // What is seen where the ball meets the floor is on the floor inside too.
            var foot = WormholeThroat.Into(hole, (way * MathF.Sqrt(1.25f)).ToDouble(), out _);
            Assert.Equal(0.0, WormholeThroat.At(hole, foot).Up, 1e-3);
        }
        var middle = hole.Throat + new Vector3D<double>(0, 1.5, 0);
        var down = WormholeThroat.Follow(hole, middle, -Vector3.UnitY, 50f);
        Assert.Equal(1.5, down.Length, 1e-3);
        Assert.Equal(0.0, (down.End - hole.Throat).Y, 1e-3);
        // Level at the height of the middle it runs around without meeting the floor.
        var level = WormholeThroat.Follow(hole, hole.Throat + new Vector3D<double>(0, WormholeThroat.Sunk(hole) * 1.5, 0), Vector3.UnitX, 9f);
        Assert.Equal(9f, level.Length, 1e-3f);
        Assert.Equal(3, Wormhole.Along(holes, new Vector3D<double>(0, 1.2, 5), -Vector3.UnitZ, 30f, most: 4).Count);
    }

    [Fact]
    public void EachViewSkipsWhatItCantSee()
    {
        (Vector3 Dir, Vector3 Up)[] faces =
        [
            (Vector3.UnitX, -Vector3.UnitY), (-Vector3.UnitX, -Vector3.UnitY),
            (Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitY, -Vector3.UnitZ),
            (Vector3.UnitZ, -Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitY)
        ];
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1f, 0.1f, 500f);
        foreach (var (dir, up) in faces)
        {
            var bounds = new ViewBounds(Matrix4x4.CreateLookAt(Vector3.Zero, dir, up) * proj);
            int seen = 0;
            foreach (var way in (Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ]) if (bounds.Shows(way * 100f, 1f)) seen++;
            Assert.Equal(1, seen);
            Assert.True(bounds.Shows(Vector3.Zero, 5f));
            Assert.True(bounds.Shows(new Vector3(30f, -20f, 10f), 60f));
        }
    }

    [Fact]
    public void ALineRunsAroundTheThroat()
    {
        var hole = Level() with { Length = 4.0, Throat = new Vector3D<double>(8000, 0, 0) };
        Wormhole[] holes = [hole, hole.Back];
        // Straight in is straight out, four metres later.
        var pieces = Wormhole.Along(holes, new Vector3D<double>(0, 1e-3, 10), -Vector3.UnitZ, 50f, most: 4);
        Assert.Equal(3, pieces.Count);
        Assert.Equal((7f, 4f, 39f), (pieces[0].Length, MathF.Round(pieces[1].Length, 3), MathF.Round(pieces[2].Length, 3)));
        Same(new Vector3(100, 0, -3), pieces[2].Origin.ToFloat(), 5e-3f);
        Same(-Vector3.UnitZ, pieces[2].Direction, 5e-3f);
        // To the side it comes back to where it was, once around, and level it never meets the floor.
        var middle = hole.Throat + new Vector3D<double>(0, 1e-7, 0);
        var way = WormholeThroat.Follow(hole, middle, Vector3.UnitX, (float)WormholeThroat.AroundLength(hole));
        Assert.Null(way.Out);
        // Up it goes over the top and down onto the floor of the other half.
        way = WormholeThroat.Follow(hole, middle, Vector3.UnitY, 50f);
        Assert.Equal(Math.PI * 3.0, way.Length, 1e-3);
        Assert.Equal(0.0, (way.End - hole.Throat).Y, 1e-3);
        // Down it meets the floor.
        way = WormholeThroat.Follow(hole, hole.Throat + new Vector3D<double>(0, 1.5, 0), -Vector3.UnitY, 50f);
        Assert.Equal(1.5, way.Length, 1e-3);
        // Many short steps go the same way as one long one.
        var from = hole.Throat + new Vector3D<double>(0, 1.2, 1.9);
        Vector3 aim = Vector3.Normalize(new Vector3(0.5f, 0.2f, -1f));
        var once = Wormhole.Along(holes, from, aim, 10f, most: 4);
        var at = from;
        Vector3 toward = aim;
        for (int i = 0; i < 100; i++)
        {
            var steps = Wormhole.Along(holes, at, toward, 0.1f, most: 4);
            at = steps[^1].Origin + (steps[^1].Direction * steps[^1].Length).ToDouble();
            toward = steps[^1].Onward;
        }
        Same((once[^1].Origin + (once[^1].Direction * once[^1].Length).ToDouble()).ToFloat(), at.ToFloat(), 0.05f);
    }

    [Fact]
    public void AThroatMakesThingsSeemFurtherOff()
    {
        var hole = Long();
        Wormhole[] holes = [hole, hole.Back];
        Assert.True(hole.Seems(5, 5) > Tilted().Seems(5, 5) + 4);
        Assert.Equal(2000, hole.Seems(47, hole.Reach(2000, 47)), 1e-6);
        // The same whether someone stands right before the near end or right behind it.
        var out1 = hole.Near.Center + new Vector3D<double>(0, 0, 3.001);
        var far = hole.Far.Center + new Vector3D<double>(0, 9, 0);
        double before = Wormhole.Apparent(holes, out1, far, out _), after = Wormhole.Apparent(holes, WormholeThroat.Into(hole, out1, out _), far, out var through);
        Assert.InRange(Math.Abs(before - after), 0.0, 0.05);
        Assert.Equal(hole, through);
        // Two in the throat are as far apart as they stand.
        Assert.Equal(2.0, Wormhole.Apparent(holes, hole.Throat, hole.Throat + new Vector3D<double>(0, 0, 2), out _), 1e-6);
    }

    [Fact]
    public void AnEyeBehindAMouthSeesLessFar()
    {
        var grid = new SightGrid<string>((64, 300), (512, 5000));
        grid.Add(SightLevel.Small, new Vector3D<double>(50, 0, 0), "near item");
        grid.Add(SightLevel.Small, new Vector3D<double>(200, 0, 0), "item");
        grid.Add(SightLevel.Large, new Vector3D<double>(200, 0, 0), "person");
        grid.Add(SightLevel.Large, new Vector3D<double>(900, 0, 0), "far person");
        var seen = new List<string>();
        grid.Around(default, 100, 350, seen.Add);
        Assert.Equal(["near item", "person"], seen);
    }
}

/// <summary>Walks, falls, shoots and throws through a wormhole between two spaces.</summary>
public sealed class WormholePlayTests(WormholeRun fixture) : IClassFixture<WormholeRun>
{
    [Fact] public void PowerOnBothMachinesOpensIt() { fixture.Run.Assert("load"); fixture.Run.Assert("open"); fixture.Run.Assert("close"); }

    [Fact] public void TheThroatHoldsPeopleOnItsFloor() => fixture.Run.Assert("pull");

    [Fact] public void TheOtherSideIsSeenWhereRaysEnd() => fixture.Run.Assert("seen");

    [Fact] public void SomeoneWalksThrough() { fixture.Run.Assert("walk"); fixture.Run.Assert("camera"); }

    [Fact] public void InTheThroatBothSidesAreSeen() => fixture.Run.Assert("inside");

    [Fact] public void LightIsBentAroundAMouth() => fixture.Run.Assert("bent");

    [Fact] public void LightGoesAroundTheThroatToTheBackOfThePlayer() => fixture.Run.Assert("around");

    [Fact] public void ClosingPutsWhoeverIsInItOut() { fixture.Run.Assert("close"); fixture.Run.Assert("out"); }

    [Fact] public void AFallingBodyGoesThroughWhole() => fixture.Run.Assert("fall");

    [Fact] public void ShotsAndThrowsGoThrough() { fixture.Run.Assert("shot"); fixture.Run.Assert("throw"); }
}

public sealed class WormholeRun
{
    public readonly ScenarioRun Run = new("wormhole", ScenarioRun.Timeout(8));
}
