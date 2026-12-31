using Arch.Core.Extensions;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>Per-tier mirror switches for the selected entity's procedural locomotion component.</summary>
internal static class GaitInspector
{
    public static void AddRows(PrototypeManager proto, Entity parent, List<Entity> rows, in ProceduralLocomotionComponent loco)
    {
        Add(loco.Gaits, nameof(loco.Gaits));
        Add(loco.SneakGaits, nameof(loco.SneakGaits));

        void Add(List<GaitTierData>? tiers, string key)
        {
            if (tiers == null) return;
            for (int i = 0; i < tiers.Count; i++)
            {
                var row = proto.SpawnWidget("InspectorGaitMirror", parent: parent);
                ref var item = ref row.Get<ListRowComponent>();
                item.Key = key;
                item.Index = i;
                item.Selected = !tiers[i].Mirror;
                rows.Add(row);
            }
        }
    }

    private static List<GaitTierData>? Tiers(Entity entity, in ListRowComponent item)
    {
        if (!entity.IsAlive() || !entity.Has<ProceduralLocomotionComponent>()) return null;
        ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
        var tiers = item.Key switch
        {
            nameof(loco.Gaits) => loco.Gaits,
            nameof(loco.SneakGaits) => loco.SneakGaits,
            _ => null
        };
        return tiers != null && (uint)item.Index < tiers.Count ? tiers : null;
    }

    public static bool Refresh(Entity entity, Entity row)
    {
        ref var item = ref row.Get<ListRowComponent>();
        if (Tiers(entity, item) is not { } tiers) return false;
        var gait = tiers[item.Index];
        if (item.Selected == gait.Mirror) return true;
        item.Selected = gait.Mirror;
        row.Get<WidgetTextComponent>().Text = $"[{(gait.Mirror ? "x" : " ")}] Mirror {gait.Name} ({item.Key}[{item.Index}])";
        return true;
    }

    public static void Toggle(Entity entity, Entity row)
    {
        if (!row.IsAlive() || !row.Has<ListRowComponent>()) return;
        var item = row.Get<ListRowComponent>();
        if (Tiers(entity, item) is not { } tiers) return;
        // Spawned components can share a prototype list. Detach it before editing one entity.
        var copy = new List<GaitTierData>(tiers);
        var gait = copy[item.Index];
        gait.Mirror = !gait.Mirror;
        copy[item.Index] = gait;
        ref var loco = ref entity.Get<ProceduralLocomotionComponent>();
        if (item.Key == nameof(loco.Gaits)) loco.Gaits = copy;
        else loco.SneakGaits = copy;
        ComponentEditor.NotifySet(entity, typeof(ProceduralLocomotionComponent));
    }
}
