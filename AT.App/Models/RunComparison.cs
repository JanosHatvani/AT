using System.IO;
using System.Security.Cryptography;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Models;

// Két futás lépésenkénti összehasonlítása az Előzmények nézethez.
// A lépéseket név szerint illeszti (LCS), így egy beszúrt/törölt lépés nem csúsztatja el az egészet.

public enum CompareSeverity { None, Bad, Good, Info }

public sealed class CompareRow
{
    public required string StepName { get; init; }
    public string AText { get; init; } = "—";
    public string BText { get; init; } = "—";
    public string Difference { get; init; } = "";
    public CompareSeverity Severity { get; init; } = CompareSeverity.None;
    public bool IsDifferent => Severity != CompareSeverity.None;
    public string SeverityName => Severity.ToString();
}

public sealed class RunComparison
{
    public required IReadOnlyList<CompareRow> Rows { get; init; }
    public required string Summary { get; init; }

    /// <summary>"A" a régebbi, "B" az újabb futás. Lassulásnak számít, ha B legalább 50%-kal és 0,5 mp-cel lassabb.</summary>
    public static RunComparison Build(TestRunRecord a, TestRunRecord b)
    {
        var sa = a.StepResults.ToList();
        var sb = b.StepResults.ToList();

        // LCS tábla a lépésnevekre
        var lcs = new int[sa.Count + 1, sb.Count + 1];
        for (var i = sa.Count - 1; i >= 0; i--)
            for (var j = sb.Count - 1; j >= 0; j--)
                lcs[i, j] = sa[i].StepName == sb[j].StepName
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var rows = new List<CompareRow>();
        int x = 0, y = 0;
        while (x < sa.Count || y < sb.Count)
        {
            if (x < sa.Count && y < sb.Count && sa[x].StepName == sb[y].StepName)
            {
                rows.Add(Compare(sa[x], sb[y]));
                x++; y++;
            }
            else if (y < sb.Count && (x >= sa.Count || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                rows.Add(new CompareRow
                {
                    StepName = sb[y].StepName, BText = Describe(sb[y]),
                    Difference = "Új lépés (a régebbi futásban nem volt)", Severity = CompareSeverity.Info
                });
                y++;
            }
            else
            {
                rows.Add(new CompareRow
                {
                    StepName = sa[x].StepName, AText = Describe(sa[x]),
                    Difference = "Hiányzik az újabb futásból", Severity = CompareSeverity.Info
                });
                x++;
            }
        }

        var newFail = rows.Count(r => r.Difference.StartsWith("Új hiba"));
        var fixedCount = rows.Count(r => r.Difference.StartsWith("Javult"));
        var slower = rows.Count(r => r.Difference.StartsWith("Lassabb"));
        var shots = rows.Count(r => r.Difference.Contains("képernyőkép eltér"));
        var summary = rows.All(r => !r.IsDifferent)
            ? "Nincs eltérés a két futás között."
            : $"Új hiba: {newFail} · Javult: {fixedCount} · Lassabb: {slower} · Eltérő képernyőkép: {shots} · Összes eltérő sor: {rows.Count(r => r.IsDifferent)}";

        return new RunComparison { Rows = rows, Summary = summary };
    }

    private static CompareRow Compare(TestStepResult a, TestStepResult b)
    {
        var diffs = new List<string>();
        var severity = CompareSeverity.None;

        void Raise(CompareSeverity s)
        {
            if (severity == CompareSeverity.None || s == CompareSeverity.Bad) severity = s;
        }

        if (a.Status != TestStatus.Failed && b.Status == TestStatus.Failed)
        {
            diffs.Add($"Új hiba: {Trim(b.Message)}");
            Raise(CompareSeverity.Bad);
        }
        else if (a.Status == TestStatus.Failed && b.Status != TestStatus.Failed)
        {
            diffs.Add("Javult (korábban hibás volt)");
            Raise(CompareSeverity.Good);
        }
        else if (a.Status != b.Status)
        {
            diffs.Add($"Állapot: {a.Status} → {b.Status}");
            Raise(CompareSeverity.Info);
        }

        if (a.Duration is { } da && b.Duration is { } db
            && db.TotalSeconds > da.TotalSeconds * 1.5 && (db - da).TotalSeconds >= 0.5)
        {
            diffs.Add($"Lassabb: +{(db - da).TotalSeconds:0.0} mp ({db.TotalSeconds / Math.Max(da.TotalSeconds, 0.01):0.0}×)");
            Raise(CompareSeverity.Bad);
        }
        else if (a.Duration is { } fa && b.Duration is { } fb
                 && fa.TotalSeconds > fb.TotalSeconds * 1.5 && (fa - fb).TotalSeconds >= 0.5)
        {
            diffs.Add($"Gyorsabb: −{(fa - fb).TotalSeconds:0.0} mp");
            Raise(CompareSeverity.Good);
        }

        if (b.AttemptCount > a.AttemptCount)
        {
            diffs.Add($"Több próbálkozás kellett ({a.AttemptCount} → {b.AttemptCount})");
            Raise(CompareSeverity.Bad);
        }

        if (a.ScreenshotPath is not null && b.ScreenshotPath is not null)
        {
            var ha = HashOf(a.ScreenshotPath);
            var hb = HashOf(b.ScreenshotPath);
            if (ha is not null && hb is not null && ha != hb)
            {
                diffs.Add("a képernyőkép eltér");
                Raise(CompareSeverity.Info);
            }
        }

        if (b.Status == TestStatus.Passed && (b.Message?.Contains("Tartalék lokátorral") ?? false)
            && !(a.Message?.Contains("Tartalék lokátorral") ?? false))
        {
            diffs.Add("Tartalék lokátorral sikerült");
            Raise(CompareSeverity.Info);
        }

        return new CompareRow
        {
            StepName = b.StepName,
            AText = Describe(a),
            BText = Describe(b),
            Difference = string.Join(" · ", diffs),
            Severity = severity
        };
    }

    private static string Describe(TestStepResult r)
    {
        var status = r.Status switch
        {
            TestStatus.Passed => "✔ sikeres",
            TestStatus.Failed => "✘ hibás",
            TestStatus.Skipped => "– kihagyva",
            _ => r.Status.ToString()
        };
        return r.Duration is { } d ? $"{status} · {d.TotalSeconds:0.00} mp" : status;
    }

    private static string Trim(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "(nincs üzenet)";
        s = s.Replace('\n', ' ').Trim();
        return s.Length > 120 ? s[..120] + "…" : s;
    }

    private static string? HashOf(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }
        catch { return null; }
    }
}
