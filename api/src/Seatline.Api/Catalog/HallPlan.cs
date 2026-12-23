using System.Diagnostics.CodeAnalysis;

namespace Seatline.Api.Catalog;

/// <summary>A seat as a plan places and names it. Line and column count from 0, from the front and from the left.</summary>
public sealed record PlannedSeat(int Line, int Column, string Row, int Number, SeatKind Kind);

/// <summary>
/// The plan of a hall: a grid of lines (front to back) and columns (left to right, facing the screen), written as equal
/// strings with <c>S</c> a seat, <c>A</c> an accessible seat and <c>_</c> nothing. Lines with seats take consecutive
/// letters from the front, and the seats of each are numbered from 1, skipping gaps.
/// </summary>
public sealed class HallPlan
{
    public const int MaxLines = 20;
    public const int MaxColumns = 30;
    public const int MaxSeats = 400;

    private const char Standard = 'S';
    private const char Accessible = 'A';
    private const char Empty = '_';

    private readonly string[] _lines;

    private HallPlan(string[] lines)
    {
        _lines = lines;
        Columns = lines[0].Length;
        Seats = NameSeats(lines);
    }

    public int Lines => _lines.Length;

    public int Columns { get; }

    public int Capacity => Seats.Count;

    /// <summary>The seats by line and then by column, which is also by row and number.</summary>
    public IReadOnlyList<PlannedSeat> Seats { get; }

    public IReadOnlyList<string> ToLines() => [.. _lines];

    /// <summary>
    /// Reads a plan and removes the empty lines and columns around it. The size limits apply to the plan as given.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string>? lines,
        [NotNullWhen(true)] out HallPlan? plan,
        [NotNullWhen(false)] out string? error)
    {
        plan = null;
        error = Check(lines);
        if (error is not null)
        {
            return false;
        }

        plan = new HallPlan(Trim(lines!));
        return true;
    }

    /// <summary>The plan of a stored hall, from its size and the positions of its seats, in any order.</summary>
    public static HallPlan FromSeats(int lines, int columns, IEnumerable<Seat> seats)
    {
        var grid = Enumerable.Range(0, lines).Select(_ => Enumerable.Repeat(Empty, columns).ToArray()).ToArray();
        foreach (var seat in seats)
        {
            grid[seat.Line][seat.Column] = seat.Kind == SeatKind.Accessible ? Accessible : Standard;
        }

        return new HallPlan([.. grid.Select(line => new string(line))]);
    }

    private static string? Check(IReadOnlyList<string>? lines)
    {
        if (lines is null || lines.Count == 0 || lines.Any(string.IsNullOrEmpty))
        {
            return "The plan needs at least one line, and no line can be blank text.";
        }

        if (lines.Count > MaxLines)
        {
            return $"The plan can have at most {MaxLines} lines.";
        }

        if (lines.Any(line => line.Length != lines[0].Length))
        {
            return "Every line of the plan must have the same length.";
        }

        if (lines[0].Length > MaxColumns)
        {
            return $"The plan can have at most {MaxColumns} columns.";
        }

        if (lines.Any(line => line.Any(cell => cell is not (Standard or Accessible or Empty))))
        {
            return $"The plan can only contain {Standard}, {Accessible} and {Empty}.";
        }

        return lines.Sum(line => line.Count(cell => cell != Empty)) switch
        {
            0 => "The plan needs at least one seat.",
            > MaxSeats => $"The plan can have at most {MaxSeats} seats.",
            _ => null,
        };
    }

    private static string[] Trim(IReadOnlyList<string> lines)
    {
        var used = lines.Where(HasSeats).ToList();
        var left = used.Min(line => line.Length - line.TrimStart(Empty).Length);
        var right = used.Max(line => line.TrimEnd(Empty).Length);
        return
        [
            .. lines
                .SkipWhile(line => !HasSeats(line))
                .Reverse()
                .SkipWhile(line => !HasSeats(line))
                .Reverse()
                .Select(line => line[left..right]),
        ];
    }

    private static bool HasSeats(string line) => line.Any(cell => cell != Empty);

    private static List<PlannedSeat> NameSeats(string[] lines)
    {
        var seats = new List<PlannedSeat>();
        var letter = 'A';
        for (var line = 0; line < lines.Length; line++)
        {
            if (!HasSeats(lines[line]))
            {
                continue;
            }

            var row = letter++.ToString();
            var number = 0;
            for (var column = 0; column < lines[line].Length; column++)
            {
                if (lines[line][column] is not Empty and var cell)
                {
                    seats.Add(new PlannedSeat(
                        line, column, row, ++number, cell == Accessible ? SeatKind.Accessible : SeatKind.Standard));
                }
            }
        }

        return seats;
    }
}
