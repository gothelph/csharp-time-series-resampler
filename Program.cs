using System.Globalization;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length != 5 || args[0] is "-h" or "--help")
{
    Console.WriteLine("dotnet run -- samples.json <начало> <конец> <интервал> <макс-пропуск>");
    return args is ["-h"] or ["--help"] ? 0 : 2;
}

try
{
    var start = ReadTime(args[1]);
    var end = ReadTime(args[2]);
    var width = ReadTime(args[3]);
    var gap = ReadTime(args[4]);
    if (end <= start || width < 1 || gap < 1 || (end - start + width - 1) / width > 20_000)
        throw new InvalidDataException("Проверьте границы, шаг и размер пропуска. Допустимо до 20 000 интервалов.");

    using var input = File.OpenRead(args[0]);
    var rows = JsonSerializer.Deserialize<Sample[]>(input, JsonSerializerOptions.Web);
    if (rows is not { Length: >= 1 and <= 100_000 } ||
        rows.Any(item => item is null || item.Time is not (>= -1_000_000_000_000 and <= 1_000_000_000_000) ||
                        item.Value is not (>= -1_000_000_000_000m and <= 1_000_000_000_000m)))
        throw new InvalidDataException("Нужны от 1 до 100 000 измерений с допустимыми временем и значением.");

    var samples = rows.Select(item => new Point(item.Time!.Value, item.Value!.Value))
                      .OrderBy(item => item.Time).ToArray();
    if (samples.Select(item => item.Time).Distinct().Count() != samples.Length)
        throw new InvalidDataException("Время измерений не должно повторяться.");

    var report = Resampler.Build(samples, start, end, width, gap);
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerOptions.Web)
    {
        WriteIndented = true
    }));
    return 0;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                              JsonException or InvalidDataException or FormatException)
{
    Console.Error.WriteLine($"Ошибка измерений — {error.Message}");
    return 1;
}

static long ReadTime(string text) =>
    long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var time) &&
    time is >= -1_000_000_000_000 and <= 1_000_000_000_000
        ? time : throw new FormatException("Укажите целое время от −10¹² до 10¹².");

sealed record Sample(long? Time, decimal? Value);
readonly record struct Point(long Time, decimal Value);
sealed record Bucket(long Start, long End, long Covered, decimal Coverage,
                     decimal? Average, decimal? Minimum, decimal? Maximum);

static class Resampler
{
    public static Bucket[] Build(Point[] points, long start, long end, long width, long maxGap)
    {
        var output = new List<Bucket>();
        var next = 0;
        for (var lower = start; lower < end; lower += width)
        {
            var upper = Math.Min(end, lower + width);
            while (next + 1 < points.Length && points[next + 1].Time <= lower)
                next++;
            long covered = 0;
            decimal area = 0;
            decimal? minimum = null, maximum = null;

            for (var index = next; index + 1 < points.Length && points[index].Time < upper; index++)
            {
                var first = points[index];
                var second = points[index + 1];
                var duration = second.Time - first.Time;
                if (duration > maxGap)
                    continue;
                var left = Math.Max(lower, first.Time);
                var right = Math.Min(upper, second.Time);
                if (left >= right)
                    continue;

                var a = Interpolate(first, second, left);
                var b = Interpolate(first, second, right);
                var span = right - left;
                covered += span;
                area += (a + b) / 2 * span;
                var low = Math.Min(a, b);
                var high = Math.Max(a, b);
                minimum = minimum is null ? low : Math.Min(minimum.Value, low);
                maximum = maximum is null ? high : Math.Max(maximum.Value, high);
            }
            output.Add(new Bucket(lower, upper, covered, covered / (decimal)(upper - lower),
                covered == 0 ? null : area / covered, minimum, maximum));
        }
        return output.ToArray();
    }

    private static decimal Interpolate(Point first, Point second, long time)
    {
        var fraction = (time - first.Time) / (decimal)(second.Time - first.Time);
        return first.Value + (second.Value - first.Value) * fraction;
    }
}
