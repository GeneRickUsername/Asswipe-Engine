using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Systems.Pipes;

/// <summary>Changes pipes as the server says.</summary>
public sealed class PipeSyncSystem : EntitySystem
{
    [Dependency] private PipeSystem _pipes = default!;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<PipeChangedMessage>((_, m) =>
        _pipes.Apply(GetEntity(new NetEntity(m.GridNetId)),
            new PipePart { X = m.X, Y = m.Y, Z = m.Z, Part = m.Part, Carries = (SubstanceState)m.Carries, Ends = m.Ends, Facing = (BlockSide)m.Facing, On = m.On },
            gone: m.Part.Length == 0));
}
