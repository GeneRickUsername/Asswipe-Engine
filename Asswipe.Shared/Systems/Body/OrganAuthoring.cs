using System.Numerics;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Writes a creature's organs into its prototype (Creature Editor), as its <c>- type: Body</c> block.</summary>
public static class OrganAuthoring
{
    public const string ComponentName = "Body";
    /// <summary>Where new creatures are saved.</summary>
    public const string Folder = "Entities/Creatures";

    public static OrganDefinition Clone(OrganDefinition o) => new()
    {
        Id = o.Id, Kind = o.Kind, Bone = o.Bone, Offset = o.Offset, HalfExtents = o.HalfExtents, Rotation = OrganShape.Turn(o.Rotation),
        Shows = o.Shows, ShowsAt = o.ShowsAt, ShowsSize = o.ShowsSize,
        MaxHealth = o.MaxHealth, Pain = o.Pain, Bleed = o.Bleed, Lung = o.Lung,
        OxygenDemand = o.OxygenDemand, ShockSensitivity = o.ShockSensitivity, PressureSensitivity = o.PressureSensitivity,
    };

    /// <summary>The component's lines, with what is not the default.</summary>
    public static List<string> Lines(in BodyComponent body, IReadOnlyList<OrganDefinition> organs, int indent)
    {
        string item = new(' ', indent), field = new(' ', indent + 2);
        var usual = new BodyComponent();
        var lines = new List<string> { $"{item}- type: {ComponentName}" };
        if (body.PenetratingShare != usual.PenetratingShare) lines.Add($"{field}penetratingShare: {F(body.PenetratingShare)}");
        if (body.BluntShare != usual.BluntShare) lines.Add($"{field}bluntShare: {F(body.BluntShare)}");
        if (body.BluntRadius != usual.BluntRadius) lines.Add($"{field}bluntRadius: {F(body.BluntRadius)}");
        if (organs.Count == 0) { lines.Add($"{field}organs: []"); return lines; }
        lines.Add($"{field}organs:");
        foreach (var o in organs) lines.Add($"{field}- {Line(o)}");
        return lines;
    }

    private static string Line(OrganDefinition o)
    {
        var usual = new OrganDefinition();
        var parts = new List<string>
        {
            $"id: {Name(o.Id)}", $"kind: {o.Kind}", $"bone: {Name(o.Bone)}", $"offset: {V(o.Offset)}", $"halfExtents: {V(o.HalfExtents)}",
        };
        var turn = OrganShape.Turn(o.Rotation);
        if (MathF.Abs(Quaternion.Dot(turn, Quaternion.Identity)) < 0.999999f) parts.Add($"rotation: {Q(turn)}");
        if (o.Shows.IsValid) parts.Add($"shows: {Name(o.Shows.Id)}");
        if (o.ShowsAt != usual.ShowsAt) parts.Add($"showsAt: {V(o.ShowsAt)}");
        if (o.ShowsSize != usual.ShowsSize) parts.Add($"showsSize: {F(o.ShowsSize)}");
        parts.Add($"maxHealth: {F(o.MaxHealth)}");
        parts.Add($"pain: {F(o.Pain)}");
        parts.Add($"bleed: {F(o.Bleed)}");
        if (o.Lung != usual.Lung) parts.Add($"lung: {Name(o.Lung)}");
        if (o.OxygenDemand >= 0f) parts.Add($"oxygenDemand: {F(o.OxygenDemand)}");
        if (o.ShockSensitivity >= 0f) parts.Add($"shockSensitivity: {F(o.ShockSensitivity)}");
        if (o.PressureSensitivity >= 0f) parts.Add($"pressureSensitivity: {F(o.PressureSensitivity)}");
        return "{ " + string.Join(", ", parts) + " }";
    }

    private static string Name(string s) => IsValidId(s) && char.IsLetter(s[0]) ? s : Quote(s);

    /// <summary>
    /// Saves the organs of creature <paramref name="id"/>. One that no file has yet becomes a new one that is like
    /// <paramref name="parent"/> in everything else. Returns the file, and what it holds now in <paramref name="text"/>.
    /// </summary>
    public static string Save(string id, string parent, BodyComponent body, IReadOnlyList<OrganDefinition> organs, out string text) =>
        EntityComponentAuthoring.Save(id, ComponentName, indent => Lines(body, organs, indent), Folder, () => NewFile(id, parent, body, organs), out text);

    public static string NewFile(string id, string parent, in BodyComponent body, IReadOnlyList<OrganDefinition> organs) =>
        $"# Made with the Creature Editor.\n- type: entity\n  id: {Name(id)}\n  parent: {Name(parent)}\n  components:\n{string.Join('\n', Lines(body, organs, 2))}\n";
}
