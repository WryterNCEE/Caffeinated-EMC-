using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Caffeinated.App.Help;

/// <summary>
/// A small markdown → FlowDocument renderer for the user guide in the app. It has no dependencies.
/// It supports headings (#/##/###), paragraphs, bullet (-) and numbered (1.) lists,
/// blockquote callouts (&gt;), and inline **bold** and `code`. It is minimal on purpose:
/// it is sufficient to write operator docs that are easy to read, and nothing more.
/// </summary>
public static class HelpMarkdown
{
    private static Brush Accent => Res("AccentBrush", Color.FromRgb(0x1F, 0x6F, 0xB2));
    private static Brush Text => Res("TextBrush", Color.FromRgb(0x22, 0x28, 0x2F));
    private static Brush Dim => Res("TextDimBrush", Color.FromRgb(0x5A, 0x64, 0x70));
    private static Brush CodeBg => Res("PanelBrush", Color.FromRgb(0xEE, 0xF1, 0xF5));
    private static Brush NoteBg => Res("WarnSoftBrush", Color.FromRgb(0xFC, 0xF6, 0xE7));
    private static Brush NoteEdge => Res("WarnBrush", Color.FromRgb(0xD9, 0xB8, 0x5C));

    private static Brush Res(string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        var s = new SolidColorBrush(fallback); s.Freeze(); return s;
    }

    public static FlowDocument Render(string markdown)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13.5,
            Foreground = Text,
            PagePadding = new Thickness(24, 18, 24, 24),
            LineHeight = 20,
        };

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.Length == 0) { i++; continue; }

            if (trimmed.StartsWith("### ")) { doc.Blocks.Add(Heading(trimmed[4..], 14.5, Text, 14, 4)); i++; continue; }
            if (trimmed.StartsWith("## ")) { doc.Blocks.Add(Heading(trimmed[3..], 17, Accent, 18, 6)); i++; continue; }
            if (trimmed.StartsWith("# ")) { doc.Blocks.Add(Heading(trimmed[2..], 21, Accent, 6, 8)); i++; continue; }

            if (trimmed.StartsWith("> "))
            {
                var note = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith("> ")) { note.Add(lines[i].TrimStart()[2..]); i++; }
                doc.Blocks.Add(Callout(string.Join(" ", note)));
                continue;
            }

            if (trimmed.StartsWith("- ") || IsNumbered(trimmed))
            {
                var numbered = IsNumbered(trimmed);
                var list = new List
                {
                    MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 2, 0, 8),
                    Padding = new Thickness(22, 0, 0, 0),
                };
                while (i < lines.Length)
                {
                    var t = lines[i].TrimStart();
                    string text;
                    if (t.StartsWith("- ")) text = t[2..];
                    else if (IsNumbered(t)) text = t[(t.IndexOf('.') + 1)..].TrimStart();
                    else break;
                    i++;
                    // The wrapped continuation lines are a part of this item. (They have an indent, and are not a new item or blank.)
                    while (i < lines.Length && lines[i].Length > 0 && char.IsWhiteSpace(lines[i][0]))
                    {
                        var cont = lines[i].TrimStart();
                        if (cont.Length == 0 || cont.StartsWith("- ") || IsNumbered(cont)) break;
                        text += " " + cont;
                        i++;
                    }
                    list.ListItems.Add(new ListItem(Line(text)));
                }
                doc.Blocks.Add(list);
                continue;
            }

            // a paragraph: collect the consecutive plain lines
            var para = new List<string>();
            while (i < lines.Length)
            {
                var t = lines[i].TrimStart();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith("- ") || t.StartsWith("> ") || IsNumbered(t)) break;
                para.Add(lines[i]);
                i++;
            }
            var p = Line(string.Join(" ", para));
            p.Margin = new Thickness(0, 0, 0, 8);
            doc.Blocks.Add(p);
        }

        return doc;
    }

    /// <summary>
    /// "1. text" — a number, a dot and a SPACE. Without the space, a wrapped line that starts with a
    /// decimal or a clause number ("0.2 dB window", "6.3.1 needs…") became a list item of its own. The
    /// guide then showed "inside a" / "1. 2 dB window".
    /// </summary>
    public static bool IsNumbered(string t)
    {
        var dot = t.IndexOf('.');
        return dot is > 0 and < 4 && dot + 1 < t.Length && t[dot + 1] == ' ' && t[..dot].All(char.IsAsciiDigit);
    }

    private static Paragraph Heading(string text, double size, Brush color, double top, double bottom)
    {
        var p = Line(text);
        p.FontSize = size;
        p.FontWeight = FontWeights.SemiBold;
        p.Foreground = color;
        p.Margin = new Thickness(0, top, 0, bottom);
        return p;
    }

    private static Block Callout(string text)
    {
        var p = Line(text);
        p.Foreground = Dim;
        return new Section(p)
        {
            Background = NoteBg,
            BorderBrush = NoteEdge,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 2, 0, 10),
        };
    }

    /// <summary>One paragraph. The parser changes inline **bold** and `code` into runs.</summary>
    private static Paragraph Line(string text)
    {
        var p = new Paragraph { Margin = new Thickness(0) };
        int idx = 0;
        while (idx < text.Length)
        {
            if (text[idx] == '*' && idx + 1 < text.Length && text[idx + 1] == '*')
            {
                var end = text.IndexOf("**", idx + 2, StringComparison.Ordinal);
                if (end > 0)
                {
                    p.Inlines.Add(new Run(text[(idx + 2)..end]) { FontWeight = FontWeights.SemiBold });
                    idx = end + 2; continue;
                }
            }
            if (text[idx] == '`')
            {
                var end = text.IndexOf('`', idx + 1);
                if (end > 0)
                {
                    p.Inlines.Add(new Run(text[(idx + 1)..end])
                    {
                        FontFamily = new FontFamily("Consolas"),
                        Background = CodeBg,
                        FontSize = 12.5,
                    });
                    idx = end + 1; continue;
                }
            }
            var next = NextSpecial(text, idx);
            p.Inlines.Add(new Run(text[idx..next]));
            idx = next;
        }
        return p;
    }

    private static int NextSpecial(string text, int from)
    {
        // Start at from+1. Then an UNMATCHED `*` or ` at `from` goes out as a literal, and the parser
        // continues to move forward. Never return `from` itself: the loop would then never stop.
        for (var i = from + 1; i < text.Length; i++)
            if (text[i] == '`' || (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')) return i;
        return text.Length;
    }
}
