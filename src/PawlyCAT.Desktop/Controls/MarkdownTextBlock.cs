using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace PawlyCAT.Desktop.Controls;

/// <summary>
/// Lightweight, zero-dependency Markdown renderer for Avalonia 11.
/// Safely handles incomplete/streaming Markdown without throwing on unclosed delimiters.
/// </summary>
public sealed class MarkdownTextBlock : StackPanel
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownTextBlock, string?>(nameof(Markdown));

    public static readonly StyledProperty<double> BodyFontSizeProperty =
        AvaloniaProperty.Register<MarkdownTextBlock, double>(nameof(BodyFontSize), 13.0);

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public double BodyFontSize
    {
        get => GetValue(BodyFontSizeProperty);
        set => SetValue(BodyFontSizeProperty, value);
    }

    static MarkdownTextBlock()
    {
        MarkdownProperty.Changed.AddClassHandler<MarkdownTextBlock>((x, _) => x.Rebuild());
        BodyFontSizeProperty.Changed.AddClassHandler<MarkdownTextBlock>((x, _) => x.Rebuild());
    }

    public MarkdownTextBlock()
    {
        Spacing = 6;
        Orientation = Orientation.Vertical;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private void Rebuild()
    {
        Children.Clear();
        var text = Markdown;
        if (string.IsNullOrEmpty(text))
            return;

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var bodySize = BodyFontSize > 0 ? BodyFontSize : 13.0;

        var i = 0;
        var paragraph = new StringBuilder();

        void FlushParagraph()
        {
            if (paragraph.Length == 0)
                return;

            var pText = paragraph.ToString().TrimEnd('\n');
            paragraph.Clear();
            if (!string.IsNullOrEmpty(pText))
                Children.Add(CreateFormattedTextBlock(pText, bodySize, bodySize + 7));
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            // Fenced code block ```
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                var codeBuilder = new StringBuilder();
                i++;
                while (i < lines.Length)
                {
                    if (lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        i++;
                        break;
                    }

                    if (codeBuilder.Length > 0)
                        codeBuilder.Append('\n');
                    codeBuilder.Append(lines[i]);
                    i++;
                }

                Children.Add(CreateCodeBlock(codeBuilder.ToString(), Math.Max(11.5, bodySize - 1)));
                continue;
            }

            // Blank line separates paragraphs
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                i++;
                continue;
            }

            // Horizontal rule --- / *** / ___
            if (IsHorizontalRule(trimmed))
            {
                FlushParagraph();
                var hr = new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 4)
                };
                hr.Bind(Border.BackgroundProperty, this.GetResourceObservable("PawlyBorderBrush"));
                Children.Add(hr);
                i++;
                continue;
            }

            // Headings # .. ####
            var headingLevel = CountHeadingLevel(trimmed);
            if (headingLevel > 0)
            {
                FlushParagraph();
                var content = trimmed[headingLevel..].TrimStart();
                var sizeOffset = headingLevel switch
                {
                    1 => 4.0,
                    2 => 2.5,
                    3 => 1.5,
                    _ => 0.5
                };
                var heading = CreateFormattedTextBlock(content, bodySize + sizeOffset, bodySize + sizeOffset + 6);
                heading.FontWeight = FontWeight.SemiBold;
                heading.Margin = new Thickness(0, 2, 0, 0);
                Children.Add(heading);
                i++;
                continue;
            }

            // Blockquote > ...
            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                FlushParagraph();
                var quoteBuilder = new StringBuilder();
                while (i < lines.Length)
                {
                    var qTrim = lines[i].TrimStart();
                    if (!qTrim.StartsWith('>'))
                        break;

                    var qContent = qTrim.Length > 1 && qTrim[1] == ' ' ? qTrim[2..] : qTrim[1..];
                    if (quoteBuilder.Length > 0)
                        quoteBuilder.Append('\n');
                    quoteBuilder.Append(qContent);
                    i++;
                }

                var quoteText = CreateFormattedTextBlock(quoteBuilder.ToString(), bodySize, bodySize + 6);
                quoteText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("PawlyTextSecondary"));
                var quoteBorder = new Border
                {
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Child = quoteText
                };
                quoteBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("PawlyBorderVariantBrush"));
                Children.Add(quoteBorder);
                continue;
            }

            // Bullet list (- or *) or numbered list (1. )
            if (TryParseListItem(trimmed, out var marker, out var itemText))
            {
                FlushParagraph();
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 7
                };
                var markerBlock = new TextBlock
                {
                    Text = marker,
                    FontSize = bodySize,
                    LineHeight = bodySize + 7,
                    VerticalAlignment = VerticalAlignment.Top
                };
                markerBlock.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("PawlyTextMuted"));
                Grid.SetColumn(markerBlock, 0);

                var itemBlock = CreateFormattedTextBlock(itemText, bodySize, bodySize + 7);
                Grid.SetColumn(itemBlock, 1);

                row.Children.Add(markerBlock);
                row.Children.Add(itemBlock);
                Children.Add(row);
                i++;
                continue;
            }

            if (paragraph.Length > 0)
                paragraph.Append('\n');
            paragraph.Append(line);
            i++;
        }

        FlushParagraph();
    }

    private Border CreateCodeBlock(string code, double fontSize)
    {
        var codeText = new SelectableTextBlock
        {
            Text = code,
            FontSize = fontSize,
            LineHeight = fontSize + 6,
            TextWrapping = TextWrapping.WrapWithOverflow
        };
        codeText.Bind(TextBlock.FontFamilyProperty, this.GetResourceObservable("PawlyMonoFontFamily"));
        codeText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("PawlyTextPrimary"));

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = codeText
        };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("PawlySurfaceBackground"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("PawlyBorderBrush"));
        return border;
    }

    private SelectableTextBlock CreateFormattedTextBlock(string text, double fontSize, double lineHeight)
    {
        var block = new SelectableTextBlock
        {
            FontSize = fontSize,
            LineHeight = lineHeight,
            TextWrapping = TextWrapping.WrapWithOverflow,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        block.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("PawlyTextPrimary"));

        var inlines = block.Inlines ??= [];
        AppendInlines(inlines, text);
        return block;
    }

    private void AppendInlines(InlineCollection inlines, string text)
    {
        var i = 0;
        var plain = new StringBuilder();

        void FlushPlain()
        {
            if (plain.Length == 0)
                return;
            inlines.Add(new Run(plain.ToString()));
            plain.Clear();
        }

        while (i < text.Length)
        {
            // Inline code `...`
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    FlushPlain();
                    var codeRun = new Run(text[(i + 1)..end]);
                    if (Application.Current?.TryFindResource("PawlyMonoFontFamily", out var monoObj) == true &&
                        monoObj is FontFamily monoFamily)
                    {
                        codeRun.FontFamily = monoFamily;
                    }
                    else
                    {
                        codeRun.FontFamily = new FontFamily("Consolas, monospace");
                    }

                    if (Application.Current?.TryFindResource("PawlyInfoBrush", ActualThemeVariant, out var infoBrushObj) == true &&
                        infoBrushObj is IBrush infoBrush)
                    {
                        codeRun.Foreground = infoBrush;
                    }

                    inlines.Add(codeRun);
                    i = end + 1;
                    continue;
                }
            }

            // Bold+Italic ***...***
            if (i + 2 < text.Length && text[i] == '*' && text[i + 1] == '*' && text[i + 2] == '*')
            {
                var end = text.IndexOf("***", i + 3, StringComparison.Ordinal);
                if (end > i + 3)
                {
                    FlushPlain();
                    inlines.Add(new Run(text[(i + 3)..end])
                    {
                        FontWeight = FontWeight.Bold,
                        FontStyle = FontStyle.Italic
                    });
                    i = end + 3;
                    continue;
                }
            }

            // Bold **...** or __...__
            if (i + 1 < text.Length &&
                ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                var delim = text.Substring(i, 2);
                var end = text.IndexOf(delim, i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    FlushPlain();
                    inlines.Add(new Run(text[(i + 2)..end])
                    {
                        FontWeight = FontWeight.Bold
                    });
                    i = end + 2;
                    continue;
                }
            }

            // Italic *...* (avoid matching lone * followed by space)
            if (text[i] == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]))
                {
                    FlushPlain();
                    inlines.Add(new Run(text[(i + 1)..end])
                    {
                        FontStyle = FontStyle.Italic
                    });
                    i = end + 1;
                    continue;
                }
            }

            plain.Append(text[i]);
            i++;
        }

        FlushPlain();
    }

    private static int CountHeadingLevel(string trimmed)
    {
        var count = 0;
        while (count < trimmed.Length && count < 4 && trimmed[count] == '#')
            count++;

        return count > 0 && count < trimmed.Length && trimmed[count] == ' '
            ? count
            : 0;
    }

    private static bool IsHorizontalRule(string trimmed)
    {
        if (trimmed.Length < 3)
            return false;

        var ch = trimmed[0];
        if (ch is not ('-' or '*' or '_'))
            return false;

        foreach (var c in trimmed)
        {
            if (c != ch && c != ' ')
                return false;
        }

        return trimmed.Count(c => c == ch) >= 3;
    }

    private static bool TryParseListItem(string trimmed, out string marker, out string content)
    {
        marker = string.Empty;
        content = string.Empty;

        if ((trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal)) &&
            trimmed.Length > 2)
        {
            marker = "•";
            content = trimmed[2..];
            return true;
        }

        var dotIndex = trimmed.IndexOf(". ", StringComparison.Ordinal);
        if (dotIndex is > 0 and <= 3)
        {
            var allDigits = true;
            for (var j = 0; j < dotIndex; j++)
            {
                if (!char.IsDigit(trimmed[j]))
                {
                    allDigits = false;
                    break;
                }
            }

            if (allDigits && trimmed.Length > dotIndex + 2)
            {
                marker = trimmed[..(dotIndex + 1)];
                content = trimmed[(dotIndex + 2)..];
                return true;
            }
        }

        return false;
    }
}
