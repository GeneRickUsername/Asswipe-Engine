using System.Globalization;
using Asswipe.Shared.Prototypes.Machines;

namespace Asswipe.Shared.Data.Machines;

/// <summary>How a page reads the number on one of a screen's value pins.</summary>
public enum PageValueKind : byte { Plain, Money, Note, Chip }

/// <summary>One line of a page. {0}, {1} and so on are the screen's value pins.</summary>
public sealed class PageLine
{
    public string Text = string.Empty;
    /// <summary>What touching the line sends. 0 = it is only text.</summary>
    public int Button;
}

/// <summary>A row of a screen as it is shown.</summary>
public readonly record struct ScreenRow(string Text, int Button);

/// <summary>Turns a page and the numbers on a screen's pins into the rows the screen shows.</summary>
public static class ScreenPages
{
    /// <param name="lookup">The words behind a number that stands for something (a note, a chip).</param>
    public static List<ScreenRow> Fill(ScreenPagePrototype page, IReadOnlyList<float> values, int columns, int rows, Func<PageValueKind, int, string> lookup)
    {
        var shown = new List<ScreenRow>();
        foreach (var line in page.Lines)
        {
            string text = line.Text;
            for (int i = 0; i < values.Count; i++)
                if (text.Contains($"{{{i}}}", StringComparison.Ordinal))
                    text = text.Replace($"{{{i}}}", Read(i < page.Values.Count ? page.Values[i] : PageValueKind.Plain, values[i], lookup));
            foreach (string part in Wrap(text, columns)) shown.Add(new ScreenRow(part, line.Button));
        }
        // Too much text must not push the buttons off the screen: what was written longest ago goes first.
        while (shown.Count > rows)
        {
            int extra = shown.FindIndex(1, r => r.Button == 0);
            shown.RemoveAt(extra > 0 ? extra : shown.Count - 1);
        }
        return shown;
    }

    private static string Read(PageValueKind kind, float value, Func<PageValueKind, int, string> lookup)
    {
        // Any number can be wired to any screen, so this has to take all of them.
        if (kind == PageValueKind.Plain) return value.ToString("0.##", CultureInfo.InvariantCulture);
        if (kind == PageValueKind.Money) return "$" + value.ToString("0", CultureInfo.InvariantCulture);
        int number = (int)MathF.Round(value);
        return number == 0 ? "" : lookup(kind, number);
    }

    /// <summary>Breaks a text into rows, between words where it can.</summary>
    public static List<string> Wrap(string text, int columns)
    {
        var rows = new List<string>();
        columns = Math.Max(1, columns);
        foreach (string paragraph in text.Split('\n'))
        {
            string rest = paragraph;
            while (rest.Length > columns)
            {
                int cut = rest.LastIndexOf(' ', columns);
                bool word = cut > 0;
                if (!word) cut = columns;
                rows.Add(rest[..cut]);
                rest = rest[(word ? cut + 1 : cut)..];
            }
            rows.Add(rest);
        }
        return rows;
    }
}
