using System.Text.RegularExpressions;
using AT.Core.Models;

namespace AT.Infrastructure;

/// <summary>Egy instabil lépés egy teszten belül.</summary>
public sealed record FlakyStepInfo(string StepName, int Observations, int Failures, int RetryPasses);

/// <summary>Egy instabil (hol sikeres, hol hibás) teszt az elmúlt futások alapján.</summary>
public sealed record FlakyTestInfo(
    string Name,
    AutomationTarget Target,
    int Runs,
    int Failures,
    int Flips,
    int RetryRuns,
    double Score,
    DateTime LastRun,
    IReadOnlyList<FlakyStepInfo> Steps);

/// <summary>
/// Az előzményekből kiszűri az instabil teszteket és lépéseket.
///
/// Instabil az a teszt, ami az utolsó futásaiban hol sikeres, hol hibás ("váltott": legalább 2-szer
/// változott az eredménye), vagy legalább 2 futásban csak újrapróbálással ment át. Az az eset NEM
/// instabil, ha mindig hibás (az egyszerűen elromlott), vagy egyszer javult meg (egy váltás).
/// Az újrafuttatás-bejegyzések (Előzmények → Újra) beleszámítanak, a részleges újrafuttatások nem.
/// </summary>
public static class FlakyAnalyzer
{
    private static readonly Regex WholeRerunSuffix = new(@"\s*\(újrafuttatás\)$", RegexOptions.Compiled);
    private static readonly Regex PartialRerunSuffix = new(@"\((újra a\(z\) \d+\. lépéstől|csak a\(z\) \d+\. lépés)\)$", RegexOptions.Compiled);

    public static IReadOnlyList<FlakyTestInfo> Analyze(IEnumerable<TestRunRecord> runs, int window = 20, int minRuns = 3)
    {
        var groups = runs
            .Where(r => !PartialRerunSuffix.IsMatch(r.TestName ?? ""))
            .GroupBy(r => (r.Target, Name: WholeRerunSuffix.Replace(r.TestName ?? "", "").Trim()));

        var result = new List<FlakyTestInfo>();

        foreach (var group in groups)
        {
            var recent = group.OrderBy(r => r.StartedAt).TakeLast(window).ToList();
            if (recent.Count < minRuns)
                continue;

            var failures = recent.Count(r => r.HasFailures);
            var flips = 0;
            for (var i = 1; i < recent.Count; i++)
            {
                if (recent[i].HasFailures != recent[i - 1].HasFailures)
                    flips++;
            }

            var retryRuns = recent.Count(r => r.StepResults.Any(s => s.Status == TestStatus.Passed && s.AttemptCount > 1));

            var alternates = failures > 0 && failures < recent.Count && flips >= 2;
            if (!alternates && retryRuns < 2)
                continue;

            var flipRate = recent.Count > 1 ? (double)flips / (recent.Count - 1) : 0;
            var score = Math.Round(100 * (0.7 * flipRate + 0.3 * retryRuns / recent.Count));

            result.Add(new FlakyTestInfo(
                group.Key.Name.Length == 0 ? "(névtelen teszt)" : group.Key.Name,
                group.Key.Target,
                recent.Count,
                failures,
                flips,
                retryRuns,
                score,
                recent[^1].StartedAt,
                AnalyzeSteps(recent)));
        }

        return result.OrderByDescending(t => t.Score).ThenByDescending(t => t.LastRun).ToList();
    }

    private static IReadOnlyList<FlakyStepInfo> AnalyzeSteps(List<TestRunRecord> runs)
    {
        return runs
            .SelectMany(r => r.StepResults)
            .Where(s => s.Status is TestStatus.Passed or TestStatus.Failed)
            .GroupBy(s => s.StepName)
            .Select(g => new FlakyStepInfo(
                g.Key,
                g.Count(),
                g.Count(s => s.Status == TestStatus.Failed),
                g.Count(s => s.Status == TestStatus.Passed && s.AttemptCount > 1)))
            .Where(s => (s.Failures > 0 && s.Failures < s.Observations && s.Observations >= 3) || s.RetryPasses >= 2)
            .OrderByDescending(s => s.Failures + s.RetryPasses)
            .Take(3)
            .ToList();
    }
}
