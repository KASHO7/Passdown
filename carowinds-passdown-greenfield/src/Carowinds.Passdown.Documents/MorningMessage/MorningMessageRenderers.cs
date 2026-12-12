using System.Net;
using System.Text;

namespace Carowinds.Passdown.Documents.MorningMessage;

/// <summary>
/// Phase 39: the Morning Message as plain text (Copy Plain Text, the plain half of Copy Formatted, and the preview).
/// CRLF line breaks; sections a blank line apart; bullets as "• " and sub-bullets as "    ◦ ".
/// </summary>
public static class MorningMessagePlainTextRenderer
{
    private const string LineBreak = "\r\n";

    public static string Render(MorningMessageDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sections = document.Sections.Select(RenderSection).Where(text => text.Length > 0);
        return string.Join(LineBreak + LineBreak, sections);
    }

    private static string RenderSection(MorningMessageSection section)
    {
        var lines = new List<string>();
        if (section.Heading is { } heading)
        {
            lines.Add(heading);
        }

        for (var i = 0; i < section.Blocks.Count; i++)
        {
            switch (section.Blocks[i])
            {
                case MorningMessageSubheading subheading:
                    if (i > 0)
                    {
                        lines.Add(string.Empty);
                    }

                    lines.Add(subheading.Text);
                    break;
                case MorningMessageLine line:
                    lines.Add(line.Label is null ? line.Text : $"{line.Label}: {line.Text}");
                    break;
                case MorningMessageBullet bullet:
                    lines.Add(bullet.Level > 1 ? $"    ◦ {bullet.Text}" : $"• {bullet.Text}");
                    break;
                case MorningMessagePlacementPicture:
                    break; // plain text cannot carry a picture (spec §24A.6); the preview notice says so.
            }
        }

        return string.Join(LineBreak, lines);
    }
}

/// <summary>
/// Phase 39: the Morning Message as an HTML fragment for Copy Formatted. Uses only tags Teams keeps on paste
/// (<c>p, br, b, i, span, ul, li</c>, and since Phase 40 one <c>img</c> for the placement picture as a PNG data URI) with inline colours; every piece of
/// text is HTML-encoded. Teams drops paragraph margins on paste, so sections are separated by an empty paragraph
/// (Phase 40 fix). The Desktop clipboard writer wraps this fragment in the platform's clipboard format.
/// </summary>
public static class MorningMessageHtmlRenderer
{
    public static string Render(MorningMessageDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var html = new StringBuilder();
        for (var i = 0; i < document.Sections.Count; i++)
        {
            if (i > 0)
            {
                html.Append(SectionGap);
            }

            RenderSection(html, document.Sections[i]);
        }

        return html.ToString();
    }

    /// <summary>The blank line between sections (Teams keeps an empty paragraph that holds a non-breaking space).</summary>
    public const string SectionGap = "<p>&nbsp;</p>";

    /// <summary>Display width of the placement picture (CSS pixels); the PNG has twice the pixels for crisp text.</summary>
    public const int PlacementPictureWidth = 760; // Phase 40C (D8): the landscape board stays readable in Teams

    public static string? ColorOf(MorningMessageAccent accent) => accent switch
    {
        MorningMessageAccent.Blue => "#4A90D9",
        MorningMessageAccent.Pink => "#D24C9A",
        MorningMessageAccent.Orange => "#E08A2E",
        MorningMessageAccent.Green => "#6AAF3D",
        _ => null,
    };

    private static void RenderSection(StringBuilder html, MorningMessageSection section)
    {
        if (section.Kind == MorningMessageSectionKind.Greeting)
        {
            html.Append("<p><b><span style=\"font-size:18pt\">").Append(Encode(section.Heading ?? string.Empty)).Append("</span></b></p>");
            return;
        }

        var paragraph = new List<string>();
        if (section.Heading is { } heading)
        {
            paragraph.Add(Bold(heading, section.HeadingAccent));
        }

        var bullets = new List<MorningMessageBullet>();
        foreach (var block in section.Blocks)
        {
            if (block is MorningMessageBullet bullet)
            {
                FlushParagraph(html, paragraph);
                bullets.Add(bullet);
                continue;
            }

            FlushBullets(html, bullets);
            switch (block)
            {
                case MorningMessagePlacementPicture picture:
                    FlushParagraph(html, paragraph);
                    html.Append("<p><img src=\"data:image/png;base64,").Append(Convert.ToBase64String(picture.Png))
                        .Append("\" width=\"").Append(PlacementPictureWidth).Append("\" alt=\"Admissions Placement\"></p>");
                    break;
                case MorningMessageSubheading subheading:
                    FlushParagraph(html, paragraph);
                    paragraph.Add(Bold(subheading.Text, MorningMessageAccent.None));
                    break;
                case MorningMessageLine line:
                    var text = line.IsItalic ? $"<i>{Encode(line.Text)}</i>" : Encode(line.Text);
                    paragraph.Add(line.Label is null ? text : $"{Bold(line.Label + ":", line.LabelAccent)} {text}");
                    break;
            }
        }

        FlushParagraph(html, paragraph);
        FlushBullets(html, bullets);
    }

    private static void FlushParagraph(StringBuilder html, List<string> paragraph)
    {
        if (paragraph.Count == 0)
        {
            return;
        }

        html.Append("<p>").Append(string.Join("<br>", paragraph)).Append("</p>");
        paragraph.Clear();
    }

    private static void FlushBullets(StringBuilder html, List<MorningMessageBullet> bullets)
    {
        if (bullets.Count == 0)
        {
            return;
        }

        html.Append("<ul>");
        var openItem = false;
        var inSubList = false;
        foreach (var bullet in bullets)
        {
            if (bullet.Level > 1 && openItem)
            {
                if (!inSubList)
                {
                    html.Append("<ul>");
                    inSubList = true;
                }

                html.Append("<li>").Append(Encode(bullet.Text)).Append("</li>");
                continue;
            }

            if (inSubList)
            {
                html.Append("</ul>");
                inSubList = false;
            }

            if (openItem)
            {
                html.Append("</li>");
            }

            html.Append("<li>").Append(Encode(bullet.Text));
            openItem = true;
        }

        if (inSubList)
        {
            html.Append("</ul>");
        }

        if (openItem)
        {
            html.Append("</li>");
        }

        html.Append("</ul>");
        bullets.Clear();
    }

    private static string Bold(string text, MorningMessageAccent accent) => ColorOf(accent) is { } color
        ? $"<b><span style=\"color:{color}\">{Encode(text)}</span></b>"
        : $"<b>{Encode(text)}</b>";

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
