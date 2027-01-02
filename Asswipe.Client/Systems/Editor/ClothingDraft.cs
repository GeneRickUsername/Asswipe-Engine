using Asswipe.Client.Graphics.Clothing;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Editor;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The piece of clothing that is open in the <see cref="ClothingWorkshopSystem"/>, all of it that a save writes.</summary>
public sealed class ClothingDraft
{
    /// <summary>The entity that it is a variant of, or nothing.</summary>
    public string Parent = string.Empty;
    public ArmorPieceComponent Piece = new() { Name = "Clothing", Socket = "Shirt", Bone = "chest" };
    public ClothingComponent Clothing = new();

    public static bool Is(string id, PrototypeManager protos) => Read(id, protos) != null;

    public static ClothingComponent? Read(string id, PrototypeManager protos) => id.Length == 0 ? null : HardModel.Component<ClothingComponent>(id, ClothingAuthoring.ComponentName, protos);
    private static ArmorPieceComponent? Fit(string id, PrototypeManager protos) => id.Length == 0 ? null : HardModel.Component<ArmorPieceComponent>(id, "ArmorPiece", protos);

    public static ClothingDraft? Load(string id, PrototypeManager protos)
    {
        if (Read(id, protos) is not { } clothing) return null;
        string parent = protos.TryGetEntityPrototype(id)?.Parent ?? string.Empty;
        return new ClothingDraft { Parent = Is(parent, protos) ? parent : string.Empty, Clothing = Tidy(clothing), Piece = Fit(id, protos) ?? new() { Name = id, Socket = "Shirt", Bone = "chest" } };
    }

    /// <summary>Parts that are off are as good as gone. A save says again that they are off.</summary>
    private static ClothingComponent Tidy(ClothingComponent clothing)
    {
        clothing.Soft = clothing.WornSoft.ToDictionary(p => p.Key, p => p.Value);
        clothing.Hard = clothing.WornHard.ToDictionary(p => p.Key, p => p.Value);
        return clothing;
    }

    /// <summary>A variant of something that is saved. What was changed in it since is its own.</summary>
    public ClothingDraft Variant(string of)
    {
        var made = StateCopy.Of(this);
        made.Parent = of;
        made.Piece.Name += " variant";
        return made;
    }

    /// <summary>What the parent has for a part, or null for one that is new here.</summary>
    public object? Above(string name, bool hard, PrototypeManager protos) =>
        Read(Parent, protos) is not { } parent ? null : hard ? parent.WornHard.FirstOrDefault(p => p.Key == name).Value : parent.WornSoft.FirstOrDefault(p => p.Key == name).Value;

    /// <summary>Writes it, and lets the game know it. Everything that has it as a parent changes with it.</summary>
    public string Save(string id, PrototypeManager protos)
    {
        string path = ClothingAuthoring.Save(id, Parent, Piece, Fit(Parent, protos), Clothing, Read(Parent, protos), out string text);
        protos.RegisterEntityText(text);
        return path;
    }

    public string FreeName(string wanted)
    {
        string name = wanted;
        for (int i = 2; Clothing.Soft.ContainsKey(name) || Clothing.Hard.ContainsKey(name); i++) name = $"{wanted} {i}";
        return name;
    }
}
