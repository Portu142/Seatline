using Seatline.Api.Catalog;

namespace Seatline.Api.Tests;

/// <summary>The rules of a hall's plan: size, characters, trimming and the names of its seats.</summary>
public sealed class HallPlanTests
{
    private static HallPlan Parse(params string[] lines)
    {
        Assert.True(HallPlan.TryParse(lines, out var plan, out var error), error);
        Assert.Null(error);
        return plan;
    }

    private static List<Seat> SeatsOf(HallPlan plan) =>
        [.. plan.Seats.Select(s => new Seat { Id = Guid.NewGuid(), Row = s.Row, Number = s.Number, Line = s.Line, Column = s.Column, Kind = s.Kind })];

    [Fact]
    public void Numbers_skip_gaps()
    {
        var plan = Parse("SS_SS");

        Assert.Equal((1, 5, 4), (plan.Lines, plan.Columns, plan.Capacity));
        Assert.Equal(
            [
                new PlannedSeat(0, 0, "A", 1, SeatKind.Standard),
                new PlannedSeat(0, 1, "A", 2, SeatKind.Standard),
                new PlannedSeat(0, 3, "A", 3, SeatKind.Standard),
                new PlannedSeat(0, 4, "A", 4, SeatKind.Standard),
            ],
            plan.Seats);
    }

    [Fact]
    public void An_empty_line_takes_no_letter()
    {
        var plan = Parse("SS", "__", "SA");

        Assert.Equal(["A1", "A2", "B1", "B2"], plan.Seats.Select(s => s.Row + s.Number));
        Assert.Equal(new PlannedSeat(2, 1, "B", 2, SeatKind.Accessible), plan.Seats[^1]);
    }

    [Fact]
    public void Empty_outer_lines_and_columns_are_removed()
    {
        var plan = Parse("____", "_SS_", "____");

        Assert.Equal((1, 2, 2), (plan.Lines, plan.Columns, plan.Capacity));
        Assert.Equal(["SS"], plan.ToLines());
        Assert.Equal([(0, 0), (0, 1)], plan.Seats.Select(s => (s.Line, s.Column)));
    }

    [Fact]
    public void The_largest_sizes_are_accepted()
    {
        var tall = Parse([.. Enumerable.Repeat("SSSSSSSSSSSSSSSSSSSS", 20)]);
        Assert.Equal((20, 20, 400), (tall.Lines, tall.Columns, tall.Capacity));
        Assert.Equal("T", tall.Seats[^1].Row);

        Assert.Equal(30, Parse(new string('S', 30)).Columns);
    }

    public static TheoryData<string[]?> RefusedPlans => new()
    {
        (string[]?)null,
        Array.Empty<string>(),
        new[] { "SS", "S" },
        new[] { "SX" },
        new[] { "Ss" },
        new[] { "__" },
        new[] { "" },
        new[] { "S", null! },
        Enumerable.Repeat("S", 21).ToArray(),
        new[] { new string('S', 31) },
        Enumerable.Repeat(new string('S', 30), 14).ToArray(),
    };

    [Theory]
    [MemberData(nameof(RefusedPlans))]
    public void Broken_plans_are_refused_with_a_message(string[]? lines)
    {
        Assert.False(HallPlan.TryParse(lines, out var plan, out var error));

        Assert.Null(plan);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Seats_give_back_their_plan()
    {
        Assert.Equal(
            HallLayout.Plan.ToLines(),
            HallPlan.FromSeats(HallLayout.Plan.Lines, HallLayout.Plan.Columns, HallLayout.Seats()).ToLines());

        string[] drawing = ["SS_SS", "_____", "A___S"];
        var plan = Parse(drawing);
        var rebuilt = HallPlan.FromSeats(plan.Lines, plan.Columns, SeatsOf(plan).AsEnumerable().Reverse());

        Assert.Equal(drawing, rebuilt.ToLines());
        Assert.Equal(plan.Seats, rebuilt.Seats);
    }

    [Fact]
    public void Hall_1_keeps_its_ids_and_names_around_the_aisle()
    {
        var seats = HallLayout.Seats();

        Assert.Equal((10, 21, 200), (HallLayout.Plan.Lines, HallLayout.Plan.Columns, HallLayout.Plan.Capacity));
        Assert.Equal(
            from line in Enumerable.Range(0, 10) from number in Enumerable.Range(1, 20) select $"{(char)('A' + line)}{number}",
            seats.Select(s => s.Row + s.Number));
        Assert.All(seats, s => Assert.Equal(HallLayout.SeatId(s.Row, s.Number), s.Id));
        Assert.Equal(["J1", "J2", "J19", "J20"], seats.Where(s => s.Kind == SeatKind.Accessible).Select(s => s.Row + s.Number));
        Assert.DoesNotContain(seats, s => s.Column == 10);
    }
}
