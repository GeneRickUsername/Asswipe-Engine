using System.Numerics;
using Asswipe.Shared.Combat;
using Xunit;

public class ContactRecoilTests
{
    [Fact]
    public void SwingMassChangesMomentumWhileSpeedChangesBoth()
    {
        var light = DamageInput.Melee(DamageType.Blade, 1, 10, 20);
        var heavy = DamageInput.Melee(DamageType.Blade, 2, 10, 20);
        var fast = light;
        light.ApplySwingSpeed(5, 10, 2);
        heavy.ApplySwingSpeed(5, 10, 2);
        fast.ApplySwingSpeed(10, 10, 2);
        Assert.Equal(light.Momentum * 2, heavy.Momentum);
        Assert.Equal(light.BaseDamage, heavy.BaseDamage);
        Assert.Equal(light.Momentum * 2, fast.Momentum);
        Assert.Equal(light.BaseDamage * 4, fast.BaseDamage);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(-1, 0, 1)]
    [InlineData(3, 4, 0.6f)]
    [InlineData(0, 1, 0)]
    public void OnlyNormalSpeedDrivesOpposingKicks(float x, float y, float expected)
    {
        Assert.True(ParryMath.TryContact(Vector3.UnitX, new Vector3(x, y, 0), out var direction, out float incidence));
        Assert.Equal(expected, incidence, 5);
        Assert.True(direction.X <= 0);
        var spring = new WeaponSpringProfile(4, 0.5f, 0);
        var exchange = ParryMath.Exchange(1, 1, incidence, 1, direction, spring, spring);
        Assert.Equal((1 + ParryMath.DefaultRestitution) * expected / 2, exchange.Impulse, 5);
        Assert.True(Vector3.Dot(exchange.AttackerKick, exchange.DefenderKick) <= 0);
    }
}
