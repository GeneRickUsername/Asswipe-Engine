using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a chip's mind (<c>- type: PdaChip</c>): keeps notes.</summary>
[NotReplicated]
public struct PdaChipComponent : IComponent
{
    /// <summary>The pages it shows (their numbers): without a note, with one, and while writing one.</summary>
    public int EmptyPage, NotePage, WritePage;
    public int MostNotes = 50, MostLetters = 200;

    [YamlIgnore] public List<Note> Notes { get; set; } = new();
    /// <summary>Which note is shown.</summary>
    [YamlIgnore] public int At { get; set; }
    [YamlIgnore] public bool Writing { get; set; }

    public PdaChipComponent() { }
}
