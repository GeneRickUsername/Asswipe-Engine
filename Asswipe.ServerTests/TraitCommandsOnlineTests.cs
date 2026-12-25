using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Skills;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Skills;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>The skill, talent and attribute commands on a server: only admins may, and the player is told the new numbers.</summary>
[Collection(OnlineCollection.Name)]
public sealed class TraitCommandsOnlineTests(OnlineServer online)
{
    private uint Me => online.IdOf(online.Player);

    private void Ask(TraitKind kind, params string[] words)
    {
        Assert.True(TraitChange.TryParse(kind, words, out var change));
        online.Send(new TraitRequestMessage { Target = Me, Change = change });
    }

    private (bool Done, string Said) Do(TraitKind kind, params string[] words)
    {
        Assert.True(TraitChange.TryParse(kind, words, out var change));
        return (online.System<TraitSystem>().Change(online.Player, change, out string said), said);
    }

    [Fact]
    public void AnAdminChangesAllThreeAndThePlayerIsTold()
    {
        online.SetAdmin(true);
        int strength = online.Player.Get<AttributesComponent>().Strength;
        Ask(TraitKind.Skill, "medicine", "40");
        Ask(TraitKind.Skill, "Medicine", "+10");
        Ask(TraitKind.Talent, "poison", "resist", "3");
        Ask(TraitKind.Attribute, "strength", "-100");
        Assert.True(online.Until(() => online.Seen<SkillsComponent>(Me)?.MasteryOf("Medicine") == 50));
        Assert.True(online.Until(() => online.Seen<TalentsComponent>(Me)?.BonusFor("PoisonResist") == 3));
        Assert.True(online.Until(() => online.Seen<AttributesComponent>(Me)?.Strength == strength - 100));
    }

    [Fact]
    public void AnyoneElseIsRefused()
    {
        online.SetAdmin(false);
        int agility = online.Player.Get<AttributesComponent>().Agility;
        Ask(TraitKind.Attribute, "Agility", "200");
        online.Run(30);
        Assert.Equal(agility, online.Player.Get<AttributesComponent>().Agility);
    }

    [Fact]
    public void LevelsStayInRangeAndUnknownNamesAreRefused()
    {
        Assert.True(Do(TraitKind.Skill, "Swimming").Done);
        Assert.Equal(1, online.Player.Get<SkillsComponent>().MasteryOf("Swimming"));
        Do(TraitKind.Skill, "Swimming", "+2000000000");
        Do(TraitKind.Skill, "Swimming"); // giving it again doesn't lower it
        Assert.Equal(100, online.Player.Get<SkillsComponent>().MasteryOf("Swimming"));
        Assert.False(Do(TraitKind.Skill, "Juggling", "5").Done);

        Do(TraitKind.Talent, "tough as nails", "2");
        Do(TraitKind.Talent, "Tough_As_Nails", "+1");
        Assert.Equal(3, online.Player.Get<TalentsComponent>().BonusFor("ToughAsNails"));
        Do(TraitKind.Talent, "toughasnails", "0");
        Assert.DoesNotContain("ToughAsNails", online.Player.Get<TalentsComponent>().Talents.Keys);
        Assert.False(Do(TraitKind.Talent, "!!!", "1").Done);

        Do(TraitKind.Attribute, "Constitution", "999999");
        Assert.Equal(2201, online.Player.Get<AttributesComponent>().Constitution);
        Assert.False(Do(TraitKind.Attribute, "Charm", "5").Done);
    }

    [Fact]
    public void WordsBecomeChanges()
    {
        static TraitChange? Read(TraitKind kind, params string[] words) => TraitChange.TryParse(kind, words, out var change) ? change : null;
        Assert.Equal(new TraitChange(TraitKind.Skill, "Medicine", TraitChangeMode.Learn), Read(TraitKind.Skill, "Medicine"));
        Assert.Equal(new TraitChange(TraitKind.Skill, "Medicine", TraitChangeMode.Shift, -5), Read(TraitKind.Skill, "Medicine", "-5"));
        Assert.Equal(new TraitChange(TraitKind.Talent, "poison resist", TraitChangeMode.Set, 3), Read(TraitKind.Talent, "poison", "resist", "3"));
        Assert.Equal(new TraitChange(TraitKind.Attribute, "Strength", TraitChangeMode.Shift, 50), Read(TraitKind.Attribute, "Strength", "50"));
        Assert.Null(Read(TraitKind.Attribute, "Strength"));
        Assert.Null(Read(TraitKind.Skill, "40"));
    }
}
