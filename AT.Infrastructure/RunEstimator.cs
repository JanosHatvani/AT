using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>
/// Futásidő-becslés és lassulás-jelzés a korábbi futások (Előzmények) alapján.
///   • Estimate: egy teszt várható futásideje — az utolsó 5 futás ideje közül a középső (medián).
///   • SlowdownDetector.Check: egy lépés (pl. oldalbetöltés) a szokásosnál lassabb-e.
/// </summary>
public static class RunEstimator
{
    public const int SampleSize = 5;

    /// <summary>A teszt legutóbbi futásai (legfeljebb <paramref name="count"/>), a legújabb elöl. A több böngészős
    /// futások "Név [Chrome]" alakú nevét is a tesztéhez számítja.</summary>
    public static IReadOnlyList<TestRunRecord> RecentRuns(IEnumerable<TestRunRecord> history, string testName, AutomationTarget target, int count = SampleSize)
        => history
            .Where(r => r.Target == target && r.TotalSteps > 0 && NameMatches(r.TestName, testName))
            .OrderByDescending(r => r.StartedAt)
            .Take(count)
            .ToList();

    private static bool NameMatches(string recorded, string name)
        => !string.IsNullOrWhiteSpace(name)
           && (string.Equals(recorded, name, StringComparison.OrdinalIgnoreCase)
               || recorded.StartsWith(name + " [", StringComparison.OrdinalIgnoreCase));

    /// <summary>A korábbi futások ideje alapján a várható futásidő (medián), vagy null, ha nincs korábbi futás.</summary>
    public static TimeSpan? Estimate(IEnumerable<TestRunRecord> history, string testName, AutomationTarget target)
    {
        var durations = RecentRuns(history, testName, target)
            .Select(r => r.TotalDuration)
            .Where(d => d > TimeSpan.Zero)
            .OrderBy(d => d)
            .ToList();

        return durations.Count == 0 ? null : durations[durations.Count / 2];
    }

    public static async Task<TimeSpan?> EstimateAsync(ITestRunHistoryService history, string testName, AutomationTarget target)
    {
        if (string.IsNullOrWhiteSpace(testName))
            return null;

        return Estimate(await history.GetAllRunsAsync(), testName, target);
    }

    /// <summary>Rövid, olvasható időtartam: "8 mp", "2 perc 5 mp", "1 ó 3 perc".</summary>
    public static string Format(TimeSpan time)
    {
        if (time.TotalSeconds < 60)
            return $"{Math.Max(1, (int)Math.Round(time.TotalSeconds))} mp";
        if (time.TotalHours < 1)
            return $"{(int)time.TotalMinutes} perc {time.Seconds} mp";
        return $"{(int)time.TotalHours} ó {time.Minutes} perc";
    }
}

/// <summary>Jelzi, ha egy lépés (tipikusan egy oldal betöltése) lényegesen lassabb a korábbi futásokénál.</summary>
public static class SlowdownDetector
{
    private const int MinSamples = 3;
    private const double RatioLimit = 1.5;
    private static readonly TimeSpan MinDifference = TimeSpan.FromMilliseconds(500);

    /// <summary>Figyelmeztető szöveg, ha a lépés a korábbi sikeres futások átlagánál 1,5×-esnél is lassabb
    /// (és legalább fél másodperccel); különben null. Legalább 3 korábbi mintát kér.</summary>
    public static string? Check(IReadOnlyList<TestRunRecord> recentRuns, string stepName, TimeSpan current)
    {
        var previous = recentRuns
            .SelectMany(r => r.StepResults)
            .Where(s => s.Status == TestStatus.Passed && s.Duration is not null
                        && string.Equals(s.StepName, stepName, StringComparison.Ordinal))
            .Select(s => s.Duration!.Value)
            .ToList();

        if (previous.Count < MinSamples)
            return null;

        var average = TimeSpan.FromSeconds(previous.Average(d => d.TotalSeconds));
        if (current > TimeSpan.FromSeconds(average.TotalSeconds * RatioLimit) && current - average > MinDifference)
            return $"Lassabb a szokásosnál: {current.TotalSeconds:0.0} mp (átlag {average.TotalSeconds:0.0} mp)";

        return null;
    }
}
