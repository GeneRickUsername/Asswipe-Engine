using System.Globalization;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Economy;

namespace Asswipe.Shared.Data.Economy;

/// <summary>Sums of money, counted in the smallest amount there is so that nothing is lost to rounding.</summary>
public static class MoneyMath
{
    /// <summary>How many of the money's smallest amount this is.</summary>
    public static long Units(MoneyPrototype money, float amount) =>
        float.IsFinite(amount) ? (long)Math.Round(Math.Clamp(amount, -LogicBoard.MaxLevel, LogicBoard.MaxLevel) / (double)money.Least) : 0;

    public static float Amount(MoneyPrototype money, long units) => (float)(units * (double)money.Least);

    /// <summary>The amount rounded up to one that can be paid.</summary>
    public static float Payable(MoneyPrototype money, float amount)
    {
        const double slack = 1e-3; // an amount that is only off by a float's rounding isn't rounded up
        return float.IsFinite(amount) ? Amount(money, (long)Math.Ceiling(amount / (double)money.Least - slack)) : 0f;
    }

    /// <summary>
    /// Which coins to hand out for <paramref name="wanted"/> from the ones there are: exactly, or else as near below it as they
    /// go. Returns how many of each.
    /// </summary>
    public static int[] Change(IReadOnlyList<(long Worth, int Count)> coins, long wanted)
    {
        var give = new int[coins.Count];
        long most = Math.Min(wanted, coins.Sum(c => c.Worth * c.Count));
        if (most <= 0) return give;
        // The coin each sum was first reached with, large coins first. -1: no way to it.
        var with = new int[most + 1];
        Array.Fill(with, -1);
        with[0] = coins.Count;
        foreach (int i in Enumerable.Range(0, coins.Count).OrderByDescending(i => coins[i].Worth))
        {
            var (worth, count) = coins[i];
            if (worth <= 0) continue;
            var used = new int[most + 1];
            for (long sum = worth; sum <= most; sum++)
            {
                if (with[sum] >= 0 || with[sum - worth] < 0 || used[sum - worth] >= count) continue;
                with[sum] = i;
                used[sum] = used[sum - worth] + 1;
            }
        }
        long left = most;
        while (with[left] < 0) left--;
        for (; left > 0; left -= coins[with[left]].Worth) give[with[left]]++;
        return give;
    }

    /// <summary>An amount as people write it: £1 19s 11¾d, or $5.00.</summary>
    public static string Write(MoneyPrototype money, float amount)
    {
        long units = Units(money, amount);
        string sign = units < 0 ? "-" : string.Empty;
        units = Math.Abs(units);
        if (money.Marks.Count == 0) return sign + money.Symbol + Amount(money, units).ToString("0.00", CultureInfo.InvariantCulture);

        var words = new List<string>();
        for (int i = 0; i < money.Marks.Count; i++)
        {
            var mark = money.Marks[i];
            long worth = Math.Max(1, Units(money, mark.Worth)), whole = units / worth;
            units %= worth;
            bool last = i == money.Marks.Count - 1;
            string part = last ? Fraction(units, worth) : string.Empty;
            if (whole == 0 && part.Length == 0 && !(last && words.Count == 0)) continue;
            words.Add(string.Format(CultureInfo.InvariantCulture, mark.Text, whole == 0 && part.Length > 0 ? part : whole + part));
        }
        return sign + string.Join(' ', words);
    }

    private static string Fraction(long units, long of) => (units * 4 / of) switch { 1 => "¼", 2 => "½", 3 => "¾", _ => string.Empty };
}
