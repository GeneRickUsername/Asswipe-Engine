using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Audio.Mixing;
using Asswipe.Client.Systems.Body;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Systems.Body;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>A body sees and hears by the eyes and ears that are in it.</summary>
public sealed class BodySensesTests : IDisposable
{
    private const float FullAt = 0.6f, Side = 0.05f;

    private readonly World _world = World.Create();

    public void Dispose() => World.Destroy(_world);

    private Entity Organ(OrganKind kind, float x) =>
        _world.Create(new OrganComponent { Kind = kind, Offset = new Vector3(x, 0f, 0f), Health = 40f, MaxHealth = 40f, Strength = 1f });

    private Entity Body(params Entity[] organs) => _world.Create(new BodyComponent { OrganEntities = [.. organs], Spawned = true });

    private static Senses Sight(Entity body) => BodySenses.Of(body, OrganKind.Eye, FullAt);

    [Fact]
    public void EachEyeSeesForItsOwnSide()
    {
        Entity left = Organ(OrganKind.Eye, Side), right = Organ(OrganKind.Eye, -Side), body = Body(left, right, Organ(OrganKind.Ear, Side));
        Assert.Equal(Senses.Whole, Sight(body));

        var part = OrganSwap.TakeOut(left);
        Assert.Equal(PartSlot.Eye, part.Slot);
        Assert.Equal(new Senses(0f, 1f), Sight(body));
        right.Get<OrganComponent>().Health = 0f;
        Assert.Equal(0f, Sight(body).Best);
        Assert.Equal(Senses.Whole, BodySenses.Of(body, OrganKind.Ear, FullAt));

        // It sees again once it is joined.
        OrganSwap.PutIn(left, part);
        Assert.Equal(0f, Sight(body).Best);
        left.Get<OrganComponent>().Loose = false;
        Assert.Equal(new Senses(1f, 0f), Sight(body));
    }

    [Fact]
    public void AScratchDoesntMatterAndWorseDoes()
    {
        Entity eye = Organ(OrganKind.Eye, Side), body = Body(eye, Organ(OrganKind.Eye, -Side));
        eye.Get<OrganComponent>().Health = 30f;
        Assert.Equal(Senses.Whole, Sight(body));
        eye.Get<OrganComponent>().Health = 12f;
        Assert.Equal(0.5f, Sight(body).Left, 1e-4f);
    }

    [Fact]
    public void OneInTheMiddleIsForBothSidesAndNoneIsNotMissed()
    {
        var eye = Organ(OrganKind.Eye, 0f);
        var body = Body(eye);
        Assert.Equal(Senses.Whole, Sight(body));
        eye.Get<OrganComponent>().Health = 0f;
        Assert.Equal(new Senses(0f, 0f), Sight(body));
        Assert.Equal(Senses.Whole, Sight(Body(Organ(OrganKind.Heart, 0f))));
    }

    [Fact]
    public void AnEyeIsSeenWhileItIsInItsSocket()
    {
        var eye = Organ(OrganKind.Eye, Side);
        var look = new OrganLookComponent { Own = "EyePart", Size = 1f, Shown = string.Empty };
        Assert.Equal("EyePart", OrganLookSystem.PartOf(eye.Get<OrganComponent>(), look));
        var part = OrganSwap.TakeOut(eye);
        Assert.Equal(string.Empty, OrganLookSystem.PartOf(eye.Get<OrganComponent>(), look));
        // Another one may look different.
        part.Item = "OtherEye";
        OrganSwap.PutIn(eye, part);
        Assert.Equal("OtherEye", OrganLookSystem.PartOf(eye.Get<OrganComponent>(), look));
    }

    [Fact]
    public void ALostEarIsSilent()
    {
        var mix = new EarMix { Reverb = Vector3.One };
        mix.Taps.Add(new EarTap { Left = Vector3.One, Right = Vector3.One });
        mix.Through(new Senses(0f, 1f));
        Assert.Equal((Vector3.Zero, Vector3.One, Vector3.One), (mix.Taps[0].Left, mix.Taps[0].Right, mix.Reverb));
        mix.Through(new Senses(0f, 0f));
        Assert.Equal((Vector3.Zero, Vector3.Zero), (mix.Taps[0].Right, mix.Reverb));
    }
}
