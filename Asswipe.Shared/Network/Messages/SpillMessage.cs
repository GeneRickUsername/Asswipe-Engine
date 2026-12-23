using System.Numerics;
using Asswipe.Shared.Data.Blocks;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>One patch as clients know it: enough to draw it.</summary>
/// <param name="At">Where it is in its cell (0..1 m).</param>
/// <param name="Holds">Each fluid and its litres. None: the patch is gone.</param>
public readonly record struct SpillLook(int Id, BlockCell Cell, Vector3 At, Vector3 Normal, (string Fluid, float Litres)[] Holds);

/// <summary>Server to client: the patches of a grid, or of the open world (grid 0), that changed.</summary>
public struct SpillMessage : INetworkMessage
{
    public uint GridNetId;
    /// <summary>These are all there are: forget the others.</summary>
    public bool All;
    public SpillLook[] Patches;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(All);
        var names = Patches.SelectMany(p => p.Holds).Select(h => h.Fluid).Distinct().Take(byte.MaxValue).ToList();
        writer.Put((byte)names.Count);
        foreach (string name in names) writer.Put(name);
        writer.Put((ushort)Patches.Length);
        foreach (var p in Patches)
        {
            writer.Put(p.Id);
            var holds = p.Holds.Where(h => names.Contains(h.Fluid)).Take(byte.MaxValue).ToArray();
            writer.Put((byte)holds.Length);
            if (holds.Length == 0) continue;
            writer.Put(p.Cell.X); writer.Put(p.Cell.Y); writer.Put(p.Cell.Z);
            foreach (float v in new[] { p.At.X, p.At.Y, p.At.Z }) writer.Put((byte)MathF.Round(Math.Clamp(v, 0f, 1f) * byte.MaxValue));
            foreach (float v in new[] { p.Normal.X, p.Normal.Y, p.Normal.Z }) writer.Put((sbyte)MathF.Round(Math.Clamp(v, -1f, 1f) * sbyte.MaxValue));
            foreach (var (fluid, litres) in holds)
            {
                writer.Put((byte)names.IndexOf(fluid));
                writer.Put(litres);
            }
        }
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        All = reader.GetBool();
        var names = new string[reader.GetByte()];
        for (int i = 0; i < names.Length; i++) names[i] = reader.GetString();
        var patches = new List<SpillLook>();
        for (int left = reader.GetUShort(); left > 0; left--)
        {
            int id = reader.GetInt();
            var holds = new (string, float)[reader.GetByte()];
            if (holds.Length == 0) { patches.Add(new SpillLook(id, default, default, Vector3.UnitY, holds)); continue; }
            var cell = new BlockCell(reader.GetInt(), reader.GetInt(), reader.GetInt());
            var at = new Vector3(reader.GetByte(), reader.GetByte(), reader.GetByte()) / byte.MaxValue;
            var normal = new Vector3(reader.GetSByte(), reader.GetSByte(), reader.GetSByte()) / sbyte.MaxValue;
            for (int i = 0; i < holds.Length; i++) holds[i] = (names[reader.GetByte()], reader.GetFloat());
            patches.Add(new SpillLook(id, cell, at, normal, holds));
        }
        Patches = patches.ToArray();
    }
}
