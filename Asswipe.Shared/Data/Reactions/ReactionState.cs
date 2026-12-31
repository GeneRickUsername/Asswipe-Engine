namespace Asswipe.Shared.Data.Reactions;

/// <summary>What one container remembers between steps: the reactions it could have, and which were set off.</summary>
public sealed class ReactionState
{
    private int _kindsAt = -1;
    private Reaction[] _possible = [];

    /// <summary>Set off, and going until something is used up.</summary>
    internal HashSet<Reaction> Lit { get; } = new();

    /// <summary>Looked up again only after a substance appeared or ran out.</summary>
    internal Reaction[] Possible(IReactive mix, ReactionCatalog catalog)
    {
        if (_kindsAt == mix.KindsVersion) return _possible;
        _possible = catalog.Among(mix.Kinds);
        _kindsAt = mix.KindsVersion;
        return _possible;
    }
}
