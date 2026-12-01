using System.Text;
using System.Text.RegularExpressions;

namespace CtrlWheel;

/// <summary>What gets pasted: always plain text, plus HTML and/or RTF where a real list or table helps.</summary>
internal sealed record ClipOut(string Text, string? Html = null, string? Rtf = null);

/// <summary>The ways to paste. Plain, list and table are made on this PC.</summary>
internal static class Transforms
{
    // ───────────────────────── plain ─────────────────────────

    public static ClipOut Plain(string text) => new(text);

    // ───────────────────────── list ─────────────────────────

    static readonly Regex OldBullet = new(@"^\s*(?:[-*•·–—▪◦○●]|\d{1,3}[.)]|[a-zA-Z][.)])\s+", RegexOptions.Compiled);

    public static List<string> ListItems(string text) =>
        Lines(text).Select(l => OldBullet.Replace(l, "").Trim()).Where(l => l.Length > 0).ToList();

    public static ClipOut List(string text)
    {
        var items = ListItems(text);
        var plain = string.Join("\r\n", items.Select(i => "• " + i));
        var html = new StringBuilder("<ul>");
        foreach (var i in items) html.Append("<li>").Append(Esc(i)).Append("</li>");
        html.Append("</ul>");
        return new ClipOut(plain, CfHtml(html.ToString()));
    }

    // ───────────────────────── table ─────────────────────────

    /// <summary>
    /// Rows and cells if the text is table-shaped: tab-separated (what Excel and most tables copy as),
    /// a Markdown pipe table, CSV with the same number of commas on every line, or columns lined up with
    /// two or more spaces. At least 2 rows and 2 columns; null otherwise.
    /// </summary>
    public static List<string[]>? ParseTable(string text)
    {
        if (text.Length > 500_000) return null;          // a huge paste isn't a table anyone wants laid out
        var lines = Lines(text).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count < 2) return null;

        List<string[]>? rows = null;
        if (lines.All(l => l.Contains('\t')) || lines.Count(l => l.Contains('\t')) >= lines.Count * 0.8)
            rows = lines.Select(l => l.Split('\t').Select(c => c.Trim()).ToArray()).ToList();
        else if (lines.All(l => l.TrimStart().StartsWith('|')))
            rows = lines.Where(l => !Regex.IsMatch(l, @"^\s*\|?[\s:\-|]+\|?\s*$"))
                        .Select(l => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray()).ToList();
        else if (lines.All(l => l.Contains(',')) && lines.Select(l => SplitCsv(l).Length).Distinct().Count() == 1)
            rows = lines.Select(SplitCsv).ToList();
        else
        {
            var split = lines.Select(l => Regex.Split(l.Trim(), @"\s{2,}")).ToList();
            if (split.Select(r => r.Length).Distinct().Count() == 1) rows = split;
        }
        if (rows == null || rows.Count < 2) return null;
        int cols = rows.Max(r => r.Length);
        if (cols < 2) return null;
        // Mostly-ragged rows mean it isn't really a table.
        if (rows.Count(r => r.Length == cols) < rows.Count * 0.6) return null;
        return rows.Select(r => r.Length == cols ? r : r.Concat(Enumerable.Repeat("", cols - r.Length)).ToArray()).ToList();
    }

    static string[] SplitCsv(string line)
    {
        var cells = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"' && cur.ToString().Trim().Length == 0) { cur.Clear(); quoted = true; }
            else if (c == ',') { cells.Add(cur.ToString().Trim()); cur.Clear(); }
            else cur.Append(c);
        }
        cells.Add(cur.ToString().Trim());
        return cells.ToArray();
    }

    /// <summary>An HTML table (Word, Excel, Outlook, Gmail…), an RTF table (WordPad, rich text boxes) and
    /// lined-up plain text for everywhere else.</summary>
    public static ClipOut Table(List<string[]> rows)
    {
        int cols = rows[0].Length;
        var widths = Enumerable.Range(0, cols).Select(c => rows.Max(r => r[c].Length)).ToArray();
        var plain = string.Join("\r\n", rows.Select(r =>
            string.Join("  ", r.Select((cell, c) => c == cols - 1 ? cell : cell.PadRight(widths[c]))).TrimEnd()));

        var html = new StringBuilder("<table border=\"1\" cellspacing=\"0\" cellpadding=\"4\" style=\"border-collapse:collapse\">");
        for (int i = 0; i < rows.Count; i++)
        {
            html.Append("<tr>");
            string tag = i == 0 ? "th" : "td";
            foreach (var cell in rows[i]) html.Append('<').Append(tag).Append('>').Append(Esc(cell)).Append("</").Append(tag).Append('>');
            html.Append("</tr>");
        }
        html.Append("</table>");

        // RTF: one \trowd per row, cell edges spread by content width (twips), header row bold.
        var rtf = new StringBuilder(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Segoe UI;}}\fs20 ");
        var edges = new int[cols];
        int x = 0;
        for (int c = 0; c < cols; c++) { x += Math.Clamp(widths[c] * 110 + 300, 900, 4500); edges[c] = x; }
        for (int i = 0; i < rows.Count; i++)
        {
            rtf.Append(@"\trowd\trgaph80");
            foreach (int e in edges)
                rtf.Append(@"\clbrdrt\brdrs\brdrw10\clbrdrl\brdrs\brdrw10\clbrdrb\brdrs\brdrw10\clbrdrr\brdrs\brdrw10\cellx").Append(e);
            rtf.Append(' ');
            foreach (var cell in rows[i])
                rtf.Append(@"\pard\intbl ").Append(i == 0 ? @"\b " : "").Append(RtfEsc(cell)).Append(i == 0 ? @"\b0" : "").Append(@"\cell ");
            rtf.Append(@"\row ");
        }
        rtf.Append(@"\pard\par}");
        return new ClipOut(plain, CfHtml(html.ToString()), rtf.ToString());
    }

    // ───────────────────────── helpers ─────────────────────────

    public static IEnumerable<string> Lines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');

    static string Esc(string s) => System.Net.WebUtility.HtmlEncode(s);

    static string RtfEsc(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (c is '\\' or '{' or '}') sb.Append('\\').Append(c);
            else if (c < 128) sb.Append(c);
            else sb.Append(@"\u").Append((short)c).Append('?');
        }
        return sb.ToString();
    }

    /// <summary>The Windows "HTML Format" clipboard text: a header with byte offsets around the fragment.</summary>
    static string CfHtml(string fragment)
    {
        const string head = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        string pre = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        string post = "<!--EndFragment--></body></html>";
        int headLen = string.Format(head, 0, 0, 0, 0).Length;
        var utf8 = Encoding.UTF8;
        int startHtml = headLen;
        int startFrag = startHtml + utf8.GetByteCount(pre);
        int endFrag = startFrag + utf8.GetByteCount(fragment);
        int endHtml = endFrag + utf8.GetByteCount(post);
        return string.Format(head, startHtml, endHtml, startFrag, endFrag) + pre + fragment + post;
    }
}
