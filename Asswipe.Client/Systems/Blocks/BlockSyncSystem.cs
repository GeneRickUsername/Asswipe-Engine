using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;

namespace Asswipe.Client.Systems.Blocks;

/// <summary>Changes and damages blocks as the server says.</summary>
public sealed class BlockSyncSystem : EntitySystem
{
    [Dependency] private BlockGridSystem _blocks = default!;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<BlockChangedMessage>((_, m) =>
            _blocks.Apply(GetEntity(new NetEntity(m.GridNetId)), new BlockCell(m.X, m.Y, m.Z), m.Block, (BlockSide)m.Facing, m.Open, m.Detail));
        Core.NetworkMessageManager.Subscribe<BlockDamagedMessage>((_, m) =>
            _blocks.ApplyDamage(GetEntity(new NetEntity(m.GridNetId)), new BlockCell(m.X, m.Y, m.Z), m.Integrity));
    }
}
