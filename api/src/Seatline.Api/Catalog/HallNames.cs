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
    /// The name as stored: trimmed, with single spaces, and "Hall N" for a numbered one. It does not validate.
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
        _ when name.Any(char.IsControl) => "Name cannot contain control characters.",
        _ => null,
    };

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
