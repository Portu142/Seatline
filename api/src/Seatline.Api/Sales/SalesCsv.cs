using System.Globalization;
using System.Text;
using Seatline.Api.Catalog;

namespace Seatline.Api.Sales;

/// <summary>Writes the per-screening sales of a period as a CSV that Excel opens: a BOM, RFC 4180 quoting, no formulas.</summary>
public static class SalesCsv
{
    private static readonly string[] EnglishHeaders =
        ["Date", "Start", "Film", "Seats", "Tickets sold", "Occupancy %", "Revenue", "Counter tickets", "Counter revenue", "Hall"];

    private static readonly string[] SpanishHeaders =
        ["Fecha", "Hora", "Película", "Butacas", "Entradas vendidas", "Ocupación %", "Ingresos", "Entradas taquilla", "Ingresos taquilla", "Sala"];

    /// <summary>
    /// The CSV of <paramref name="rows"/> with its start times in <paramref name="zone"/>. Spanish uses ";" between
    /// cells and a decimal comma; English uses "," and a decimal point.
    /// </summary>
    public static byte[] Write(IEnumerable<ScreeningSalesDto> rows, bool spanish, TimeZoneInfo zone)
    {
        var separator = spanish ? ';' : ',';
        var text = new StringBuilder();
        AppendLine(text, separator, spanish ? SpanishHeaders : EnglishHeaders);
        foreach (var row in rows)
        {
            var local = TimeZoneInfo.ConvertTime(row.StartsAt, zone);
            var occupancy = row.Capacity == 0 ? 0m : 100m * row.TicketsSold / row.Capacity;
            AppendLine(text, separator,
            [
                local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                local.ToString("HH:mm", CultureInfo.InvariantCulture),
                row.MovieTitle,
                row.Capacity.ToString(CultureInfo.InvariantCulture),
                row.TicketsSold.ToString(CultureInfo.InvariantCulture),
                Decimal(occupancy, "0.0", spanish),
                Decimal(row.Revenue, "0.00", spanish),
                row.CounterTicketsSold.ToString(CultureInfo.InvariantCulture),
                Decimal(row.CounterRevenue, "0.00", spanish),
                HallNames.Show(row.HallName, spanish),
            ]);
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(text.ToString())];
    }

    private static string Decimal(decimal value, string format, bool spanish)
    {
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        return spanish ? text.Replace('.', ',') : text;
    }

    private static void AppendLine(StringBuilder text, char separator, IReadOnlyList<string> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                text.Append(separator);
            }

            text.Append(Cell(cells[i], separator));
        }

        text.Append("\r\n");
    }

    /// <summary>A cell that is safe in a spreadsheet: a leading "=", "+", "-" or "@" is defused, then it is quoted if needed.</summary>
    private static string Cell(string value, char separator)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([separator, '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
