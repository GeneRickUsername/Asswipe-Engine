using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Skills;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What the character panel says.</summary>
public sealed class CharacterSheetTests
{
    private static readonly SkillPrototype[] All = [new() { ID = "Construction", Name = "Construction", ExperienceCost = 100 }, new() { ID = "Medicine", Name = "Medicine" }];

    [Fact]
    public void AllFiveSectionsAreThereForSomeoneWithNothing()
    {
        var world = World.Create();
        var sheet = CharacterSheet.Of(world.Create(new AttributesComponent()), []);
        Assert.Equal(["Attributes", "Skills", "Talents", "Proficiencies", "Specializations"], sheet.Select(s => s.Title));
        Assert.Equal([3, 0, 0, 0, 0], sheet.Select(s => s.Entries.Count));
        Assert.Equal("1001 / 1001", sheet[0].Entries[0].Value);
        World.Destroy(world);
    }

    [Fact]
    public void EverythingLearntIsListed()
    {
        var world = World.Create();
        var skills = new SkillsComponent();
        skills.Skills["Medicine"] = 80;
        skills.CurrentExperience["Medicine"] = 40;
        var talents = new TalentsComponent();
        talents.Talents["PoisonResist"] = 3;
        var weapons = new ProficienciesComponent();
        weapons.Proficient.Add("Longsword");
        weapons.Specializations["Longsword"] = new() { Attack = 2, Speed = 1 };
        var builder = new BuilderComponent();
        builder.Points[BuildBranch.Plumbing] = 2;

        var sheet = CharacterSheet.Of(world.Create(skills, talents, weapons, builder), All);
        Assert.Empty(sheet[0].Entries);
        Assert.Equal([("Medicine", "80  Expert"), ("Construction", "0  Unskilled")], sheet[1].Entries.Select(e => (e.Name, e.Value)));
        Assert.StartsWith("40 of 100", sheet[1].Entries[0].Explained);
        Assert.Equal(("Poison resist", "3"), (sheet[2].Entries[0].Name, sheet[2].Entries[0].Value));
        Assert.Equal("Longsword", Assert.Single(sheet[3].Entries).Name);
        Assert.Equal([("Longsword", "2 / 0 / 1"), ("Building: plumbing", "2")], sheet[4].Entries.Select(e => (e.Name, e.Value)));
        World.Destroy(world);
    }
}
