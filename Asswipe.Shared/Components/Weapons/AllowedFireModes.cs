namespace Asswipe.Shared.Components.Weapons;

[Flags]
public enum AllowedFireModes : byte
{
    None = 0,
    Safe = 1 << 0,
    Semi = 1 << 1,
    Burst = 1 << 2,
    Auto = 1 << 3
}

