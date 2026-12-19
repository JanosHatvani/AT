using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace AT.App.Services;

/// <summary>Egy fejezet a súgóban (H2 szintű cím) — a tartalomjegyzékhez és a kereséshez.</summary>
public sealed class HelpSection
{
    public required string Title { get; init; }
    public required Block Anchor { get; init; }
    public string BodyText { get; set; } = "";
    public override string ToString() => Title;
}

public sealed class RenderedHelp
{
    public required FlowDocument Document { get; init; }
    public required List<HelpSection> Sections { get; init; }
    /// <summary>Fejezetszám (pl. "18", "18.7") → a címsor blokkja; H2 és H3 szintű címekre.</summary>
    public required Dictionary<string, Block> Anchors { get; init; }
}

/// <summary>
/// Kicsi Markdown → FlowDocument átalakító a súgóhoz. Támogatott: # / ## / ### címsor, bekezdés,
/// - felsorolás, 1. számozott lista, > megjegyzés, | táblázat |, **félkövér**, *dőlt*, `kód`, --- vonal.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly Regex InlineRx =
        new(@"(\*\*.+?\*\*|`.+?`|(?<![\*\w])\*[^\*\s][^\*]*?\*(?![\*\w]))", RegexOptions.Compiled);
    private static readonly Regex NumberedRx = new(@"^\s*\d+\.\s+(.*)$", RegexOptions.Compiled);

    private static Brush Res(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    public static RenderedHelp Render(string markdown)
    {
        var text = Res("Brush.TextPrimary", Brushes.Black);
        var muted = Res("Brush.TextMuted", Brushes.Gray);
        var accent = Res("Brush.Accent", Brushes.SteelBlue);
        var border = Res("Brush.Border", Brushes.LightGray);
        var surface = Res("Brush.Surface", Brushes.WhiteSmoke);

        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            Foreground = text,
            PagePadding = new Thickness(28, 20, 28, 40),
            Background = Brushes.Transparent,
            ColumnWidth = double.PositiveInfinity,
            TextAlignment = TextAlignment.Left
        };
        var sections = new List<HelpSection>();
        var anchors = new Dictionary<string, Block>();
        HelpSection? current = null;
        var bodyBuilders = new Dictionary<HelpSection, StringBuilder>();

        void AddBlock(Block b, string plain)
        {
            doc.Blocks.Add(b);
            if (current != null && !string.IsNullOrWhiteSpace(plain))
                bodyBuilders[current].Append(plain).Append(' ');
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        List? list = null;
        var tableRows = new List<string[]>();
        var inFence = false;
        var fenceLines = new List<string>();

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            var joined = string.Join(" ", paragraph.Select(l => l.Trim()));
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10), LineHeight = 22 };
            AddInlines(p.Inlines, joined, text, surface, border);
            AddBlock(p, joined);
            paragraph.Clear();
        }

        void FlushList()
        {
            if (list == null) return;
            AddBlock(list, "");
            list = null;
        }

        void FlushTable()
        {
            if (tableRows.Count == 0) return;
            var cols = tableRows.Max(r => r.Length);
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 14) };
            for (var c = 0; c < cols; c++)
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            var group = new TableRowGroup();
            for (var r = 0; r < tableRows.Count; r++)
            {
                var row = new TableRow();
                if (r == 0)
                {
                    row.Background = surface;
                    row.FontWeight = FontWeights.SemiBold;
                }
                for (var c = 0; c < cols; c++)
                {
                    var cellText = c < tableRows[r].Length ? tableRows[r][c] : "";
                    var p = new Paragraph { Margin = new Thickness(0) };
                    AddInlines(p.Inlines, cellText, text, surface, border);
                    row.Cells.Add(new TableCell(p)
                    {
                        Padding = new Thickness(8, 5, 8, 5),
                        BorderBrush = border,
                        BorderThickness = new Thickness(0, 0, 0, 1)
                    });
                }
                group.Rows.Add(row);
            }
            table.RowGroups.Add(group);
            AddBlock(table, string.Join(' ', tableRows.SelectMany(r => r)));
            tableRows.Clear();
        }

        void FlushAll() { FlushParagraph(); FlushList(); FlushTable(); }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();

            // ``` kódblokk: egységes szélességű betűtípus, sortörések megtartva
            if (trimmed.StartsWith("```"))
            {
                if (!inFence)
                {
                    FlushAll();
                    inFence = true;
                    fenceLines.Clear();
                }
                else
                {
                    inFence = false;
                    var code = new Paragraph
                    {
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 13,
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 4, 0, 14)
                    };
                    for (var i = 0; i < fenceLines.Count; i++)
                    {
                        if (i > 0) code.Inlines.Add(new LineBreak());
                        code.Inlines.Add(new Run(fenceLines[i]));
                    }
                    AddBlock(code, string.Join(' ', fenceLines));
                    fenceLines.Clear();
                }
                continue;
            }
            if (inFence)
            {
                fenceLines.Add(raw.TrimEnd());
                continue;
            }

            if (trimmed.Length == 0) { FlushAll(); continue; }

            if (trimmed.StartsWith('|'))
            {
                FlushParagraph(); FlushList();
                var cells = trimmed.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                if (cells.All(c => Regex.IsMatch(c, @"^:?-{2,}:?$"))) continue; // elválasztó sor
                tableRows.Add(cells);
                continue;
            }
            FlushTable();

            if (trimmed.StartsWith("# "))
            {
                FlushAll();
                var p = new Paragraph(new Run(trimmed[2..]))
                { FontSize = 30, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 12), Foreground = text };
                doc.Blocks.Add(p);
                continue;
            }
            if (trimmed.StartsWith("## "))
            {
                FlushAll();
                var title = trimmed[3..];
                var p = new Paragraph(new Run(title))
                {
                    FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = accent,
                    Margin = new Thickness(0, 22, 0, 8), BorderBrush = border,
                    BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 4)
                };
                doc.Blocks.Add(p);
                RegisterAnchor(anchors, title, p);
                current = new HelpSection { Title = title, Anchor = p };
                bodyBuilders[current] = new StringBuilder();
                sections.Add(current);
                continue;
            }
            if (trimmed.StartsWith("### "))
            {
                FlushAll();
                var p = new Paragraph(new Run(trimmed[4..]))
                { FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6), Foreground = text };
                doc.Blocks.Add(p);
                RegisterAnchor(anchors, trimmed[4..], p);
                continue;
            }
            if (trimmed == "---")
            {
                FlushAll();
                doc.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Border
                { Height = 1, Background = border, Margin = new Thickness(0, 8, 0, 8) }));
                continue;
            }
            if (trimmed.StartsWith('>'))
            {
                FlushAll();
                var note = trimmed.TrimStart('>').Trim();
                var p = new Paragraph
                {
                    Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(12, 8, 12, 8),
                    Background = surface, BorderBrush = accent, BorderThickness = new Thickness(3, 0, 0, 0)
                };
                AddInlines(p.Inlines, note, text, surface, border);
                AddBlock(p, note);
                continue;
            }
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* "))
            {
                FlushParagraph();
                if (list == null || list.MarkerStyle != TextMarkerStyle.Disc)
                {
                    FlushList();
                    list = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(22, 0, 0, 0) };
                }
                AddListItem(list, trimmed[2..], text, surface, border, bodyBuilders, current);
                continue;
            }
            var m = NumberedRx.Match(trimmed);
            if (m.Success)
            {
                FlushParagraph();
                if (list == null || list.MarkerStyle != TextMarkerStyle.Decimal)
                {
                    FlushList();
                    list = new List { MarkerStyle = TextMarkerStyle.Decimal, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(26, 0, 0, 0) };
                }
                AddListItem(list, m.Groups[1].Value, text, surface, border, bodyBuilders, current);
                continue;
            }

            FlushList();
            paragraph.Add(line);
        }
        FlushAll();

        foreach (var s in sections) s.BodyText = bodyBuilders[s].ToString();
        return new RenderedHelp { Document = doc, Sections = sections, Anchors = anchors };
    }

    private static readonly Regex NumberKeyRx = new(@"^(\d+(?:\.\d+)?)\.?\s", RegexOptions.Compiled);

    private static void RegisterAnchor(Dictionary<string, Block> anchors, string title, Block block)
    {
        var m = NumberKeyRx.Match(title);
        if (m.Success) anchors[m.Groups[1].Value] = block;
    }

    private static void AddListItem(List list, string content, Brush text, Brush surface, Brush border,
        Dictionary<HelpSection, StringBuilder> bodies, HelpSection? current)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 3), LineHeight = 22 };
        AddInlines(p.Inlines, content, text, surface, border);
        list.ListItems.Add(new ListItem(p));
        if (current != null) bodies[current].Append(content).Append(' ');
    }

    private static void AddInlines(InlineCollection target, string source, Brush text, Brush codeBg, Brush border)
    {
        var pos = 0;
        foreach (Match m in InlineRx.Matches(source))
        {
            if (m.Index > pos) target.Add(new Run(source[pos..m.Index]));
            var token = m.Value;
            if (token.StartsWith("**"))
                target.Add(new Bold(new Run(token[2..^2])));
            else if (token.StartsWith('`'))
                target.Add(new Run(token[1..^1])
                {
                    FontFamily = new FontFamily("Consolas"),
                    Background = codeBg,
                    FontSize = 13
                });
            else
                target.Add(new Italic(new Run(token[1..^1])));
            pos = m.Index + m.Length;
        }
        if (pos < source.Length) target.Add(new Run(source[pos..]));
    }
}
