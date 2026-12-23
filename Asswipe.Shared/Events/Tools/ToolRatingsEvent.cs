using Asswipe.Shared.Data.Tools;

namespace Asswipe.Shared.Events.Tools;

/// <summary>Raised on an item to ask what it is good for. Everything on it and in it adds its own.</summary>
public struct ToolRatingsEvent()
{
    public readonly Dictionary<ToolRating, int> Ratings = new();
    /// <summary>How well it is made: -2 (shoddy) to 2 (masterwork).</summary>
    public int Quality;

    public readonly void Add(IReadOnlyDictionary<ToolRating, int> more)
    {
        foreach (var (rating, points) in more) Ratings[rating] = Ratings.GetValueOrDefault(rating) + points;
    }
}
