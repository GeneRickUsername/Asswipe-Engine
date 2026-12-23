namespace Asswipe.Shared.Machines;

/// <summary>A 3 by 5 pixel font for machine screens: capitals, digits and a little punctuation.</summary>
public static class PixelFont
{
    public const int Width = 3, Height = 5, Advance = Width + 1;

    // Five rows of three, top row first; '1' is lit.
    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['A'] = "010101111101101", ['B'] = "110101110101110", ['C'] = "011100100100011", ['D'] = "110101101101110",
        ['E'] = "111100110100111", ['F'] = "111100110100100", ['G'] = "011100101101011", ['H'] = "101101111101101",
        ['I'] = "111010010010111", ['J'] = "001001001101010", ['K'] = "101101110101101", ['L'] = "100100100100111",
        ['M'] = "101111111101101", ['N'] = "110101101101101", ['O'] = "010101101101010", ['P'] = "110101110100100",
        ['Q'] = "010101101111011", ['R'] = "110101110101101", ['S'] = "011100010001110", ['T'] = "111010010010010",
        ['U'] = "101101101101111", ['V'] = "101101101101010", ['W'] = "101101111111101", ['X'] = "101101010101101",
        ['Y'] = "101101010010010", ['Z'] = "111001010100111",
        ['0'] = "111101101101111", ['1'] = "010110010010111", ['2'] = "110001010100111", ['3'] = "110001010001110",
        ['4'] = "101101111001001", ['5'] = "111100110001110", ['6'] = "011100111101111", ['7'] = "111001010010010",
        ['8'] = "111101111101111", ['9'] = "111101111001110",
        ['.'] = "000000000000010", ['-'] = "000000111000000", [':'] = "000010000010000", ['!'] = "010010010000010",
        ['?'] = "110001010000010", [','] = "000000000010100", ['\''] = "010010000000000", ['"'] = "101101000000000",
        ['+'] = "000010111010000", ['/'] = "001001010100100", ['%'] = "101001010100101", ['$'] = "011110010011110",
        ['<'] = "001010100010001", ['>'] = "100010001010100", ['='] = "000111000111000", ['_'] = "000000000000111",
        ['('] = "001010010010001", [')'] = "100010010010100", ['*'] = "000101010101000", ['#'] = "101111101111101",
        [';'] = "000010000010100", ['&'] = "010101010101011", ['@'] = "010101111100011"
    };

    /// <summary>The width in pixels of a line of text.</summary>
    public static int Columns(string text) => text.Length == 0 ? 0 : text.Length * Advance - 1;

    /// <summary>The lit pixels of a line, from its top left. Lower case reads as capitals; unknown characters are blank.</summary>
    public static IEnumerable<(int X, int Y)> Lit(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!Glyphs.TryGetValue(char.ToUpperInvariant(text[i]), out var glyph)) continue;
            for (int p = 0; p < glyph.Length; p++)
                if (glyph[p] == '1') yield return (i * Advance + p % Width, p / Width);
        }
    }
}
