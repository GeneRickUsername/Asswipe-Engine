namespace Asswipe.Shared.Components;

public struct EditorSelectableComponent : IComponent
{
    public float PickRadius; // World-space bounding sphere radius for easy clicking
    public bool IsSelected;
}