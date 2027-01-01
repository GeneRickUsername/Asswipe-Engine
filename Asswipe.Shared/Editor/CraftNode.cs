namespace Asswipe.Shared.Editor;

/// <summary>A part's place in the tree of a craft.</summary>
public class CraftNode
{
    public int PartId;
    /// <summary><see cref="PartId"/> of the part this one is attached to, or -1: it is the root, or loose.</summary>
    public int ParentPartId = -1;
}
