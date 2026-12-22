namespace Asswipe.Shared.Components.Hands;

/// <summary>Bone names are only needed for imported rigs. Other parts can carry Hand directly.</summary>
public struct HandRigComponent : IComponent
{
    public string[] Bones = [];
    public string[] Left = [];
    public string Hips = string.Empty;
    public float Reach = 1.2f;
    public float ReachSeconds = 0.45f;
    public float ReturnSeconds = 0.3f;
    public float DropHeight = 0.35f;
    public float Crouch = 0.65f;
    public float Gravity = 9.81f;
    public HandRigComponent() { }
}
