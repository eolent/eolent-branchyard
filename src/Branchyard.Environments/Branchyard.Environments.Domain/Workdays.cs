using System;

namespace Branchyard.Environments.Domain;

/// <summary>
/// The workdays of PRD E5: Monday to Friday, the days the server runs, counted in UTC (the product has no calendar of holidays). A period of <c>n</c> workdays from a moment ends <c>n</c> workday
/// boundaries later at the same time of day, so a Friday evening plus one workday is Monday evening.
/// </summary>
public static class Workdays
{
    /// <summary>Whether a day is a workday.</summary>
    public static bool IsWorkday(DateTimeOffset day) => day.UtcDateTime.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>The moment <paramref name="count"/> workdays after <paramref name="from"/>; zero or fewer gives <paramref name="from"/>.</summary>
    public static DateTimeOffset Add(DateTimeOffset from, int count)
    {
        var result = from.ToUniversalTime();
        for (var left = count; left > 0;)
        {
            result = result.AddDays(1);
            if (IsWorkday(result))
            {
                left--;
            }
        }

        return result;
    }

    /// <summary>The whole workdays from <paramref name="from"/> to <paramref name="to"/>; 0 when <paramref name="to"/> is not after it. It is the inverse of <see cref="Add"/>: <c>Between(t, Add(t, n)) == n</c>.</summary>
    public static int Between(DateTimeOffset from, DateTimeOffset to)
    {
        var count = 0;
        var day = from.ToUniversalTime();
        var end = to.ToUniversalTime();
        while (day.AddDays(1) <= end)
        {
            day = day.AddDays(1);
            if (IsWorkday(day))
            {
                count++;
            }
        }

        return count;
    }
}
