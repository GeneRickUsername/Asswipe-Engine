namespace Asswipe.Client.Components;

/// <summary>Someone this client can't see (a ghost) has this item: it hangs where the server says and can't be taken.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct CarriedUnseenComponent : IComponent;
