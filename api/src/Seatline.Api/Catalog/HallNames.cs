using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Seatline.Api.Catalog;

/// <summary>
/// The rules of a hall's name. A numbered one ("Hall 4", "Sala 4") is stored as "Hall N" and shown in the reader's
/// language; any other name is shown as typed.
/// </summary>
public static partial class HallNames
{
    public const int MaxLength = 40;

    /// <summary>"Hall 2" before "Hall 10": runs of digits compare as numbers, the rest without regard to case.</summary>
    public static IComparer<string> NaturalOrder { get; } = Comparer<string>.Create(CompareNatural);

    /// <summary>
    /// The name trimmed, with single spaces, and "Hall N" for a numbered one. It does not validate, and accents typed
    /// apart are joined by <see cref="HallChanges.ComposeAsync"/>.
    /// </summary>
    public static string Normalize(string name)
    {
        var spaced = string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var numbered = TypedNumberedName().Match(spaced);
        if (!numbered.Success)
        {
            return spaced;
        }

        var number = numbered.Groups[1].Value.TrimStart('0');
        return $"Hall {(number.Length == 0 ? "0" : number)}";
    }

    /// <summary>What is wrong with a normalized name, or null when it can be stored.</summary>
    public static string? Check(string name) => name switch
    {
        "" => "Name is required.",
        { Length: > MaxLength } => $"Name can have at most {MaxLength} characters.",
        _ when !IsWellFormed(name) => "Name contains invalid characters.",
        _ when name.Any(char.IsControl) => "Name cannot contain control characters.",
        _ when HasInvisible(name) => "Name cannot contain invisible characters.",
        _ => null,
    };

    /// <summary>No half of a surrogate pair on its own.</summary>
    public static bool IsWellFormed(string name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsSurrogate(name[i]) && !char.IsSurrogatePair(name, i++))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Format characters (zero width, direction marks) would let two halls look the same. Only a zero-width joiner
    /// between two visible characters stays: it holds joined emoji and some scripts together.
    /// </summary>
    private static bool HasInvisible(string name)
    {
        Rune[] runes = [.. name.EnumerateRunes()];
        for (var i = 0; i < runes.Length; i++)
        {
            if (Rune.GetUnicodeCategory(runes[i]) != UnicodeCategory.Format)
            {
                continue;
            }

            // What the joiner follows may carry marks, such as an emoji's variation selector.
            var before = i - 1;
            while (before >= 0 && IsMark(runes[before]))
            {
                before--;
            }

            if (runes[i].Value != 0x200D
                || before < 0 || !IsVisible(runes[before])
                || i + 1 == runes.Length || !IsVisible(runes[i + 1]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMark(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark;

    private static bool IsVisible(Rune rune) =>
        !IsMark(rune) && !Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format;

    /// <summary>A stored name as a reader of that language sees it.</summary>
    public static string Show(string name, bool spanish) =>
        spanish && StoredNumberedName().Match(name) is { Success: true } numbered
            ? $"Sala {numbered.Groups[1].Value}"
            : name;

    private static int CompareNatural(string? left, string? right)
    {
        var a = Chunks().Matches(left ?? "");
        var b = Chunks().Matches(right ?? "");
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var (x, y) = (a[i].Value, b[i].Value);
            int order;
            if (char.IsAsciiDigit(x[0]) && char.IsAsciiDigit(y[0]))
            {
                // Without leading zeros the longer number is the bigger one, so no length overflows.
                var (m, n) = (x.TrimStart('0'), y.TrimStart('0'));
                order = m.Length != n.Length ? m.Length.CompareTo(n.Length) : string.CompareOrdinal(m, n);
            }
            else
            {
                order = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            }

            if (order != 0)
            {
                return order;
            }
        }

        return a.Count != b.Count ? a.Count.CompareTo(b.Count) : string.CompareOrdinal(left, right);
    }

    [GeneratedRegex("^(?:hall|sala) ([0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TypedNumberedName();

    [GeneratedRegex("^Hall ([0-9]+)$")]
    private static partial Regex StoredNumberedName();

    [GeneratedRegex("[0-9]+|[^0-9]+")]
    private static partial Regex Chunks();
}
