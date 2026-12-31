using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Tests;

public sealed class TextBlockClustererTests
{
    private static PdfPageObjectInfo MakeRun(
        int idx, double x, double y, double w, double h, string text,
        double fontSize = 11.0, string fontFamily = "Times New Roman", bool isBold = false) =>
        new(
            ObjectIndex: idx,
            ObjectType: PdfPageObjectType.Text,
            PdfBounds: new Rect2D(x, y, w, h),
            Text: text,
            FontSize: fontSize,
            FontFamily: fontFamily,
            IsBold: isBold,
            FillColor: PdfColor.Black);

    [Fact]
    public void Cluster_ContinuousWrappedParagraphs_GroupsEachParagraphIntoSingleBlock()
    {
        // Two continuous prose paragraphs (lines wrap to x=530) separated by a blank paragraph gap
        var objs = new List<PdfPageObjectInfo>
        {
            // Paragraph 1 (3 wrapped lines, y = 700, 685, 670, height = 11, verticalGap = 4)
            MakeRun(0, 72, 700, 456, 11, "It is a pleasure to inform you that Asif A Khuda of the Department of"),
            MakeRun(1, 72, 685, 458, 11, "Computer Science and Engineering recently worked under my supervision"),
            MakeRun(2, 72, 670, 290, 11, "to present this research at the aforementioned conference."),

            // Paragraph 2 after a blank line gap (y = 640, 625)
            MakeRun(3, 72, 640, 455, 11, "I also confirm that all attached supporting documents submitted with this"),
            MakeRun(4, 72, 625, 220, 11, "application are accurate and authentic.")
        };

        var blocks = new TextBlockClusterer().Cluster(objs);

        Assert.Equal(2, blocks.Count);
        Assert.Contains("aforementioned conference.", blocks[0].Text);
        Assert.Contains("It is a pleasure", blocks[0].Text);
        Assert.Contains("I also confirm", blocks[1].Text);
        Assert.Contains("accurate and authentic.", blocks[1].Text);
    }

    [Fact]
    public void Cluster_StandaloneContactBlock_KeepsEachLineSeparate()
    {
        // Page has a wide body paragraph (right margin ~530) plus a 5-line signature/contact block
        var objs = new List<PdfPageObjectInfo>
        {
            MakeRun(0, 72, 700, 458, 11, "I also confirm that all attached supporting documents submitted with this"),
            MakeRun(1, 72, 685, 220, 11, "application are accurate and authentic."),

            // Signature / contact lines (none wrap to the 530 right margin; Email/Phone are key-value rows)
            MakeRun(2, 72, 610, 58, 11, "Saha Reno"),
            MakeRun(3, 72, 594, 330, 11, "Assistant Professor, Department of Computer Science & Engineering"),
            MakeRun(4, 72, 578, 295, 11, "Ahsanullah University of Science and Technology (AUST)"),
            MakeRun(5, 72, 562, 130, 11, "Email: reno.cse@aust.edu"),
            MakeRun(6, 72, 546, 135, 11, "Phone: +8801706364326")
        };

        var blocks = new TextBlockClusterer().Cluster(objs);

        // 1 prose paragraph + 5 individual signature/contact lines = 6 blocks
        Assert.Equal(6, blocks.Count);
        Assert.Equal("Saha Reno", blocks[1].Text);
        Assert.Equal("Assistant Professor, Department of Computer Science & Engineering", blocks[2].Text);
        Assert.Equal("Ahsanullah University of Science and Technology (AUST)", blocks[3].Text);
        Assert.Equal("Email: reno.cse@aust.edu", blocks[4].Text);
        Assert.Equal("Phone: +8801706364326", blocks[5].Text);
    }

    [Fact]
    public void Cluster_TwoColumnTicketTable_KeepsEveryCellSeparate()
    {
        var objs = new List<PdfPageObjectInfo>
        {
            // Row 1
            MakeRun(0, 60, 700, 40, 11, "PNR :", fontFamily: "Helvetica", isBold: true),
            MakeRun(1, 115, 700, 95, 11, "6509J7E47128B", fontFamily: "Helvetica", isBold: true),
            MakeRun(2, 310, 700, 65, 11, "Trip Date:", fontFamily: "Helvetica", isBold: true),
            MakeRun(3, 390, 700, 75, 11, "21 Dec 2026", fontFamily: "Helvetica", isBold: true),

            // Row 2
            MakeRun(4, 55, 682, 45, 11, "From :", fontFamily: "Helvetica", isBold: true),
            MakeRun(5, 115, 682, 70, 11, "Cox's Bazar", fontFamily: "Helvetica"),
            MakeRun(6, 350, 682, 25, 11, "To :", fontFamily: "Helvetica", isBold: true),
            MakeRun(7, 390, 682, 40, 11, "Dhaka", fontFamily: "Helvetica")
        };

        var blocks = new TextBlockClusterer().Cluster(objs);

        Assert.Equal(8, blocks.Count);
    }
}
