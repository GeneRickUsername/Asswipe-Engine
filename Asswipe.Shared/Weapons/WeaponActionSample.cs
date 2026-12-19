using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Weapons;

/// <summary>The animated channels of a weapon action at one moment (see <see cref="WeaponActionKey"/>).</summary>
public struct WeaponActionSample
{
    public float Slide, Hammer, Cant, Magazine, Draw;
    /// <summary>Off-hand targets of the two keys around the moment, and how far between them (0..1).</summary>
    public string SupportFrom, SupportTo;
    public float SupportBlend;
}

