using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using AT.Core.Models;
using AT.Infrastructure;

namespace AT.App.Services;

public sealed record TestPlanResult(bool Success, string Message, string? FilePath);

/// <summary>
/// Emberileg olvasható tesztterv készítése egy mentett tesztből: cím, leírás, változók, lépéstábla
/// (művelet, elem, érték, elvárt eredmény, megjegyzés) és üres „Megfelelt / Nem felelt meg” oszlopok kézi végrehajtáshoz.
/// Kimenet: Word (.docx) vagy HTML (a HTML a böngészőből PDF-be nyomtatható). A .docx külön csomag nélkül,
/// közvetlenül a szükséges XML-részekből készül.
/// </summary>
public static class TestPlanExporter
{
    /// <returns>Null, ha a felhasználó megszakította a mentést.</returns>
    public static async Task<TestPlanResult?> ExportAsync(string testFilePath, string testName, ITestSuiteFileService fileService)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Tesztterv exportálása",
            Filter = "Word dokumentum (*.docx)|*.docx|HTML fájl (*.html)|*.html",
            FilterIndex = 1,
            DefaultExt = ".docx",
            FileName = Sanitize(testName) + "-tesztterv"
        };

        if (dialog.ShowDialog() != true)
            return null;

        try
        {
            var file = await fileService.LoadAnyAsync(testFilePath);
            var plan = Build(file, testName);

            if (dialog.FileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                await File.WriteAllTextAsync(dialog.FileName, ToHtml(plan), new UTF8Encoding(true));
            else
                WriteDocx(plan, dialog.FileName);

            try { Process.Start(new ProcessStartInfo { FileName = dialog.FileName, UseShellExecute = true }); } catch { /* megnyitás nem kötelező */ }
            return new TestPlanResult(true, $"A tesztterv elkészült: {dialog.FileName}", dialog.FileName);
        }
        catch (Exception ex)
        {
            return new TestPlanResult(false, "A tesztterv készítése sikertelen: " + ex.Message, null);
        }
    }

    // ---------- tartalom ----------

    private sealed class Plan
    {
        public string Title = "";
        public List<(string Key, string Value)> Meta = new();
        public string? Description;
        public List<string[]> Variables = new();   // név, fajta, leírás
        public List<string[]> Steps = new();       // sorszám, lépés, művelet, elem, érték, elvárt eredmény, megjegyzés
    }

    private static readonly string[] VariableHeader = { "Változó", "Fajta", "Értéke / előállítása" };
    private static readonly string[] StepHeader = { "#", "Lépés", "Művelet", "Elem", "Érték", "Elvárt eredmény", "Megjegyzés", "Megfelelt" };

    private static Plan Build(TestSuiteFile file, string testName)
    {
        var plan = new Plan { Title = string.IsNullOrWhiteSpace(file.Name) ? testName : file.Name! };
        plan.Meta.Add(("Modul", file.Target switch
        {
            AutomationTarget.Web => "Web",
            AutomationTarget.Desktop => "Desktop",
            _ => "Mobil"
        }));
        plan.Meta.Add(("Lépések száma", file.Steps.Count.ToString()));
        if (file.SavedAtUtc != default)
            plan.Meta.Add(("Utolsó mentés", file.SavedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm")));
        plan.Meta.Add(("Terv készült", DateTime.Now.ToString("yyyy.MM.dd HH:mm")));
        plan.Description = string.IsNullOrWhiteSpace(file.Description) ? null : file.Description;

        foreach (var dto in file.Variables)
        {
            var v = TestSuiteMapper.ToVariable(dto);
            plan.Variables.Add(new[] { v.Name, KindOf(v), DescribeVariable(v) });
        }

        var number = 0;
        foreach (var dto in file.Steps)
        {
            var step = TestSuiteMapper.ToTestStep(dto, file.Target);
            number++;

            var name = step.Name + (step.Skip ? " (kihagyva)" : "");
            var element = string.IsNullOrWhiteSpace(step.Locator)
                ? ""
                : step.Locator!.StartsWith("@", StringComparison.Ordinal)
                    ? "Elemtár: " + step.Locator.TrimStart('@')
                    : $"{step.LocatorType}: {step.Locator}";

            var flags = new List<string>();
            if (!string.IsNullOrWhiteSpace(step.Note)) flags.Add(step.Note!);
            if (step.ExpectFailure) flags.Add("Várt hiba: a lépésnek hibára kell futnia.");
            if (step.ContinueOnError) flags.Add("Hiba esetén a teszt folytatódik.");
            if (step.AlwaysRun) flags.Add("Mindig lefut (takarító lépés).");
            if (step.RetryCount > 0) flags.Add($"Hiba esetén {step.RetryCount}× újrapróbálja.");
            if (step.MaxDurationSeconds > 0) flags.Add($"Legfeljebb {step.MaxDurationSeconds:0.#} mp.");
            if (!string.IsNullOrWhiteSpace(step.OnSuccessGoToLabel)) flags.Add($"Siker esetén ugrás: {step.OnSuccessGoToLabel}");
            if (!string.IsNullOrWhiteSpace(step.OnFailureGoToLabel)) flags.Add($"Hiba esetén ugrás: {step.OnFailureGoToLabel}");

            plan.Steps.Add(new[]
            {
                number.ToString(), name, step.Action, element, step.Value ?? "", ExpectedResult(step), string.Join(" ", flags), "☐"
            });
        }

        return plan;
    }

    private static string KindOf(TestVariable v) => v.Type switch
    {
        TestVariableType.Counter => "Számláló",
        TestVariableType.DateTime => "Dátum/idő",
        TestVariableType.Random => "Véletlen szöveg",
        TestVariableType.RandomNumber => "Véletlen szám",
        TestVariableType.Uuid => "Egyedi azonosító",
        TestVariableType.Captured => "Futás közben kiolvasott",
        _ => v.IsSecret ? "Titkos érték" : "Fix érték"
    };

    // Titkos változó értéke a tervben sosem szerepel.
    private static string DescribeVariable(TestVariable v)
    {
        if (v.IsSecret)
            return "*** (titkos, nem szerepel a tervben)";

        return v.Type switch
        {
            TestVariableType.Counter => $"{v.Prefix}{(v.NextValue.ToString().PadLeft(Math.Max(0, v.Padding), '0'))}{v.Suffix} (minden futásnál eggyel nő)",
            TestVariableType.DateTime => "Aktuális időpont" + (string.IsNullOrWhiteSpace(v.Format) ? "" : $", formátum: {v.Format}"),
            TestVariableType.Random => $"{v.Length} karakter véletlen betű és szám",
            TestVariableType.RandomNumber => $"{v.Length} számjegy véletlen szám",
            TestVariableType.Uuid => "Futásonként új egyedi azonosító",
            TestVariableType.Captured => string.IsNullOrWhiteSpace(v.Description) ? "A teszt közben, egy „Érték mentése változóba” lépés olvassa ki." : v.Description!,
            _ => v.FixedValue ?? ""
        };
    }

    private static string ExpectedResult(TestStep step)
    {
        var action = step.Action ?? "";
        if (action.Contains("assert", StringComparison.OrdinalIgnoreCase))
            return string.IsNullOrWhiteSpace(step.Value) ? "Az ellenőrzés teljesül." : $"Teljesül az ellenőrzés: {step.Value}";
        if (action == AT.Core.Assertions.CaptureEngine.ActionName)
            return "A kiolvasott érték elmentődik a futás változói közé.";
        if (step.ExpectFailure)
            return "A lépés hibára fut (ez a várt viselkedés).";
        return "A lépés hiba nélkül végrehajtható.";
    }

    private static string Sanitize(string name)
        => string.Concat((string.IsNullOrWhiteSpace(name) ? "teszt" : name.Trim()).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

    // ---------- HTML ----------

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string ToHtml(Plan plan)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"hu\"><head><meta charset=\"utf-8\"><title>").Append(H(plan.Title)).Append(" – tesztterv</title>")
          .Append("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#222}h1{margin-bottom:4px}h2{margin-top:28px;border-bottom:2px solid #2b6cb0;padding-bottom:4px}")
          .Append("table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #bbb;padding:6px 8px;vertical-align:top;text-align:left}th{background:#e8eef7}")
          .Append(".meta td{border:none;padding:2px 12px 2px 0}@media print{body{margin:12mm}tr{page-break-inside:avoid}}</style></head><body>");
        sb.Append("<h1>").Append(H(plan.Title)).Append("</h1><div>Tesztterv</div><table class=\"meta\">");
        foreach (var (k, v) in plan.Meta)
            sb.Append("<tr><td><b>").Append(H(k)).Append("</b></td><td>").Append(H(v)).Append("</td></tr>");
        sb.Append("</table>");

        if (plan.Description is not null)
            sb.Append("<h2>Leírás</h2><p>").Append(H(plan.Description)).Append("</p>");

        if (plan.Variables.Count > 0)
        {
            sb.Append("<h2>Változók</h2>");
            AppendHtmlTable(sb, VariableHeader, plan.Variables);
        }

        sb.Append("<h2>Lépések</h2>");
        AppendHtmlTable(sb, StepHeader, plan.Steps);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void AppendHtmlTable(StringBuilder sb, string[] header, List<string[]> rows)
    {
        sb.Append("<table><tr>");
        foreach (var h in header)
            sb.Append("<th>").Append(H(h)).Append("</th>");
        sb.Append("</tr>");
        foreach (var row in rows)
        {
            sb.Append("<tr>");
            foreach (var cell in row)
                sb.Append("<td>").Append(H(cell)).Append("</td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");
    }

    // ---------- DOCX ----------

    private static string X(string? s)
    {
        // XML-ben tiltott vezérlőkarakterek kiszűrése + escape.
        var clean = new string((s ?? "").Where(ch => ch >= ' ' || ch == '\t' || ch == '\n' || ch == '\r').ToArray());
        return System.Security.SecurityElement.Escape(clean) ?? "";
    }

    private static string Para(string text, bool bold = false, int size = 0, string? shade = null)
    {
        var rpr = (bold ? "<w:b/>" : "") + (size > 0 ? $"<w:sz w:val=\"{size}\"/>" : "");
        return $"<w:p><w:r>{(rpr.Length > 0 ? $"<w:rPr>{rpr}</w:rPr>" : "")}<w:t xml:space=\"preserve\">{X(text)}</w:t></w:r></w:p>";
    }

    private static string Cell(string text, int width, bool header)
    {
        var shade = header ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"E8EEF7\"/>" : "";
        var rpr = (header ? "<w:b/>" : "") + "<w:sz w:val=\"18\"/>";
        return $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>{shade}</w:tcPr><w:p><w:r><w:rPr>{rpr}</w:rPr><w:t xml:space=\"preserve\">{X(text)}</w:t></w:r></w:p></w:tc>";
    }

    private static string Table(string[] header, List<string[]> rows, int[] widths)
    {
        var sb = new StringBuilder();
        sb.Append("<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblBorders>");
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
            sb.Append($"<w:{side} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"AAAAAA\"/>");
        sb.Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/></w:tblPr><w:tblGrid>");
        foreach (var w in widths)
            sb.Append($"<w:gridCol w:w=\"{w}\"/>");
        sb.Append("</w:tblGrid>");

        sb.Append("<w:tr><w:trPr><w:tblHeader/></w:trPr>");
        for (var i = 0; i < header.Length; i++)
            sb.Append(Cell(header[i], widths[i], true));
        sb.Append("</w:tr>");

        foreach (var row in rows)
        {
            sb.Append("<w:tr><w:trPr><w:cantSplit/></w:trPr>");
            for (var i = 0; i < header.Length; i++)
                sb.Append(Cell(i < row.Length ? row[i] : "", widths[i], false));
            sb.Append("</w:tr>");
        }

        sb.Append("</w:tbl>");
        return sb.ToString();
    }

    private static void WriteDocx(Plan plan, string path)
    {
        var body = new StringBuilder();
        body.Append(Para(plan.Title, bold: true, size: 40));
        body.Append(Para("Tesztterv", size: 24));
        foreach (var (k, v) in plan.Meta)
            body.Append(Para($"{k}: {v}", size: 20));

        if (plan.Description is not null)
        {
            body.Append(Para("Leírás", bold: true, size: 28));
            body.Append(Para(plan.Description));
        }

        if (plan.Variables.Count > 0)
        {
            body.Append(Para("Változók", bold: true, size: 28));
            body.Append(Table(VariableHeader, plan.Variables, new[] { 2600, 1800, 9000 }));
        }

        body.Append(Para("Lépések", bold: true, size: 28));
        body.Append(Table(StepHeader, plan.Steps, new[] { 450, 2300, 1300, 2300, 1700, 2500, 2300, 800 }));

        // Fekvő A4 — a széles lépéstáblához.
        var document =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
            body +
            "<w:sectPr><w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/><w:pgMar w:top=\"850\" w:right=\"850\" w:bottom=\"850\" w:left=\"850\" w:header=\"400\" w:footer=\"400\" w:gutter=\"0\"/></w:sectPr>" +
            "</w:body></w:document>";

        const string contentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "</Types>";

        const string rels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
            "</Relationships>";

        if (File.Exists(path))
            File.Delete(path);

        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        AddEntry(archive, "[Content_Types].xml", contentTypes);
        AddEntry(archive, "_rels/.rels", rels);
        AddEntry(archive, "word/document.xml", document);
    }

    private static void AddEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }
}
