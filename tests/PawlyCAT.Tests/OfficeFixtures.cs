using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using P = DocumentFormat.OpenXml.Presentation;
using A = DocumentFormat.OpenXml.Drawing;

namespace PawlyCAT.Tests;

internal static class OfficeFixtures
{
    public static byte[] Create(string format)
    {
        using var stream = new MemoryStream();
        switch (format)
        {
            case "docx": Word(stream); break;
            case "xlsx": Spreadsheet(stream); break;
            case "pptx": Presentation(stream); break;
            default: throw new ArgumentException(nameof(format));
        }
        return stream.ToArray();
    }

    public static byte[] WithOptionalParts(string format)
    {
        using var stream = new MemoryStream();
        var bytes = Create(format);
        stream.Write(bytes);
        if (format == "docx")
        {
            using var document = WordprocessingDocument.Open(stream, true);
            var main = document.MainDocumentPart!;
            var footer = main.AddNewPart<FooterPart>();
            footer.Footer = new W.Footer(new W.Paragraph(new W.Run(new W.Text("Footer text"))));
            var comments = main.AddNewPart<WordprocessingCommentsPart>();
            comments.Comments = new W.Comments(new W.Comment(new W.Paragraph(new W.Run(new W.Text("Comment text")))) { Id = "0", Author = "Tester" });
            var footnotes = main.AddNewPart<FootnotesPart>();
            footnotes.Footnotes = new W.Footnotes(new W.Footnote(new W.Paragraph(new W.Run(new W.Text("Footnote text")))) { Id = 1 });
            var endnotes = main.AddNewPart<EndnotesPart>();
            endnotes.Endnotes = new W.Endnotes(new W.Endnote(new W.Paragraph(new W.Run(new W.Text("Endnote text")))) { Id = 1 });
        }
        else
        {
            using var document = SpreadsheetDocument.Open(stream, true);
            var workbook = document.WorkbookPart!;
            var sheets = workbook.Workbook!.Sheets!;
            foreach (var (name, state, id) in new[] { ("Hidden", S.SheetStateValues.Hidden, 2U), ("Very hidden", S.SheetStateValues.VeryHidden, 3U) })
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                part.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(new S.Cell { CellReference = "A1", DataType = S.CellValues.InlineString, InlineString = new S.InlineString(new S.Text(name + " text")) })));
                sheets.Append(new S.Sheet { Name = name, Id = workbook.GetIdOfPart(part), SheetId = id, State = state });
            }
        }
        return stream.ToArray();
    }

    private static void Word(Stream stream)
    {
        using var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        var link = main.AddHyperlinkRelationship(new Uri("https://example.com"), true);
        var paragraph = new W.Paragraph(new W.ParagraphProperties(new W.Justification { Val = W.JustificationValues.Center }),
            new W.Run(new W.RunProperties(new W.Bold()), new W.Text("Bold")),
            new W.Run(new W.RunProperties(new W.Italic(), new W.Color { Val = "FF0000" }), new W.Text("Italic")),
            new W.Run(new W.TabChar(), new W.Break()),
            new W.Hyperlink(new W.Run(new W.Text("Link"))) { Id = link.Id });
        var table = new W.Table(new W.TableProperties(new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Dxa }),
            new W.TableGrid(new W.GridColumn { Width = "5000" }),
            new W.TableRow(new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Table text"))))));
        var header = main.AddNewPart<HeaderPart>();
        header.Header = new W.Header(new W.Paragraph(new W.Run(new W.Text("Header text"))));
        var styles = main.AddNewPart<StyleDefinitionsPart>();
        styles.Styles = new W.Styles(new W.Style(new W.Name { Val = "Normal" }) { Type = W.StyleValues.Paragraph, StyleId = "Normal", Default = true });
        var image = main.AddImagePart(ImagePartType.Png);
        using (var imageStream = new MemoryStream(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jD1sAAAAASUVORK5CYII=")))
            image.FeedData(imageStream);
        main.Document = new W.Document(new W.Body(paragraph, table,
            new W.SectionProperties(new W.HeaderReference { Id = main.GetIdOfPart(header), Type = W.HeaderFooterValues.Default })));
    }

    private static void Spreadsheet(Stream stream)
    {
        using var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook);
        var workbook = document.AddWorkbookPart();
        var worksheet = workbook.AddNewPart<WorksheetPart>();
        var shared = workbook.AddNewPart<SharedStringTablePart>();
        shared.SharedStringTable = new S.SharedStringTable(new S.SharedStringItem(
            new S.Run(new S.RunProperties(new S.Bold()), new S.Text("Shared bold")),
            new S.Run(new S.RunProperties(new S.Italic(), new S.Color { Rgb = "FFFF0000" }), new S.Text("shared italic"))));
        worksheet.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(
            new S.Cell { CellReference = "A1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0"), StyleIndex = 0 },
            new S.Cell { CellReference = "B1", DataType = S.CellValues.InlineString, InlineString = new S.InlineString(new S.Text("Inline text")) },
            new S.Cell { CellReference = "C1", CellValue = new S.CellValue("42") },
            new S.Cell { CellReference = "D1", CellFormula = new S.CellFormula("C1*2"), CellValue = new S.CellValue("84") },
            new S.Cell { CellReference = "E1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") },
            new S.Cell { CellReference = "F1", DataType = S.CellValues.String, CellValue = new S.CellValue("Cached string") }) { RowIndex = 1 }));
        var styles = workbook.AddNewPart<WorkbookStylesPart>();
        styles.Stylesheet = new S.Stylesheet(new S.Fonts(new S.Font()), new S.Fills(new S.Fill(new S.PatternFill { PatternType = S.PatternValues.None })),
            new S.Borders(new S.Border()), new S.CellStyleFormats(new S.CellFormat()), new S.CellFormats(new S.CellFormat()));
        workbook.Workbook = new S.Workbook(new S.Sheets(new S.Sheet { Id = workbook.GetIdOfPart(worksheet), SheetId = 1, Name = "Sheet1" }));
    }

    private static P.ShapeTree EmptyShapeTree() => new(
        new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" },
            new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()), new P.GroupShapeProperties());

    private static void Presentation(Stream stream)
    {
        using var document = PresentationDocument.Create(stream, PresentationDocumentType.Presentation);
        var presentation = document.AddPresentationPart();
        var master = presentation.AddNewPart<SlideMasterPart>();
        var layout = master.AddNewPart<SlideLayoutPart>();
        layout.AddPart(master);
        layout.SlideLayout = new P.SlideLayout(new P.CommonSlideData(EmptyShapeTree()), new P.ColorMapOverride(new A.MasterColorMapping()));
        var theme = master.AddNewPart<ThemePart>();
        theme.Theme = new A.Theme(new A.ThemeElements(
            new A.ColorScheme(
                new A.Dark1Color(new A.RgbColorModelHex { Val = "000000" }), new A.Light1Color(new A.RgbColorModelHex { Val = "FFFFFF" }),
                new A.Dark2Color(new A.RgbColorModelHex { Val = "000000" }), new A.Light2Color(new A.RgbColorModelHex { Val = "FFFFFF" }),
                new A.Accent1Color(new A.RgbColorModelHex { Val = "FF0000" }), new A.Accent2Color(new A.RgbColorModelHex { Val = "00FF00" }),
                new A.Accent3Color(new A.RgbColorModelHex { Val = "0000FF" }), new A.Accent4Color(new A.RgbColorModelHex { Val = "FFFF00" }),
                new A.Accent5Color(new A.RgbColorModelHex { Val = "FF00FF" }), new A.Accent6Color(new A.RgbColorModelHex { Val = "00FFFF" }),
                new A.Hyperlink(new A.RgbColorModelHex { Val = "0000FF" }), new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "800080" })) { Name = "PawlyCAT" },
            new A.FontScheme(new A.MajorFont(new A.LatinFont { Typeface = "Arial" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }),
                new A.MinorFont(new A.LatinFont { Typeface = "Arial" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" })) { Name = "PawlyCAT" },
            new A.FormatScheme(
                new A.FillStyleList(new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }), new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }), new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" })),
                new A.LineStyleList(new A.Outline(), new A.Outline(), new A.Outline()),
                new A.EffectStyleList(new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList()), new A.EffectStyle(new A.EffectList())),
                new A.BackgroundFillStyleList(new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }), new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }), new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }))) { Name = "PawlyCAT" })) { Name = "PawlyCAT" };
        master.SlideMaster = new P.SlideMaster(new P.CommonSlideData(EmptyShapeTree()),
            new P.ColorMap { Background1 = A.ColorSchemeIndexValues.Light1, Text1 = A.ColorSchemeIndexValues.Dark1,
                Background2 = A.ColorSchemeIndexValues.Light2, Text2 = A.ColorSchemeIndexValues.Dark2,
                Accent1 = A.ColorSchemeIndexValues.Accent1, Accent2 = A.ColorSchemeIndexValues.Accent2, Accent3 = A.ColorSchemeIndexValues.Accent3,
                Accent4 = A.ColorSchemeIndexValues.Accent4, Accent5 = A.ColorSchemeIndexValues.Accent5, Accent6 = A.ColorSchemeIndexValues.Accent6,
                Hyperlink = A.ColorSchemeIndexValues.Hyperlink, FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink },
            new P.SlideLayoutIdList(new P.SlideLayoutId { Id = 2147483649, RelationshipId = master.GetIdOfPart(layout) }));
        var slides = new P.SlideIdList();
        for (var number = 1; number <= 2; number++)
        {
            var slide = presentation.AddNewPart<SlidePart>();
            slide.AddPart(layout);
            var shape = new P.Shape(
                new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = 2, Name = "Text box" },
                    new P.NonVisualShapeDrawingProperties { TextBox = true }, new P.ApplicationNonVisualDrawingProperties()),
                new P.ShapeProperties(), new P.TextBody(new A.BodyProperties(), new A.ListStyle(),
                    new A.Paragraph(new A.Run(new A.RunProperties { Bold = true }, new A.Text($"Slide {number} bold")),
                        new A.Break(), new A.Run(new A.RunProperties { Italic = true }, new A.Text("italic")))));
            slide.Slide = new P.Slide(new P.CommonSlideData(new P.ShapeTree(
                new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                    new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties(), shape)));
            if (number == 1)
            {
                var table = new A.Table(new A.TableProperties(), new A.TableGrid(new A.GridColumn { Width = 2000000 }),
                    new A.TableRow(new A.TableCell(new A.TextBody(new A.BodyProperties(), new A.ListStyle(),
                        new A.Paragraph(new A.Run(new A.Text("PPT table")))), new A.TableCellProperties())) { Height = 500000 });
                var frame = new P.GraphicFrame(
                    new P.NonVisualGraphicFrameProperties(new P.NonVisualDrawingProperties { Id = 3, Name = "Table" },
                        new P.NonVisualGraphicFrameDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                    new P.Transform(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = 2000000, Cy = 500000 }),
                    new A.Graphic(new A.GraphicData(table) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/table" }));
                slide.Slide.CommonSlideData!.ShapeTree!.Append(frame);
            }
            slides.Append(new P.SlideId { Id = (uint)(256 + number), RelationshipId = presentation.GetIdOfPart(slide) });
        }
        presentation.Presentation = new P.Presentation(new P.SlideMasterIdList(new P.SlideMasterId { Id = 2147483648, RelationshipId = presentation.GetIdOfPart(master) }), slides,
            new P.SlideSize { Cx = 9144000, Cy = 6858000 }, new P.NotesSize { Cx = 6858000, Cy = 9144000 });
    }
}
