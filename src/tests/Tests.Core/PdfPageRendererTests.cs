using FileSurfer.Core.Services.FileInformation;

namespace Tests.Core;

public class PdfPageRendererTests
{
    [Fact]
    public void Page_count_comes_from_pdfinfo_output()
    {
        const string output = "Title:          Report\nProducer:       LibreOffice\nPages:          12\nEncrypted:      no\n";
        Assert.Equal(12, PdfPageRenderer.ParsePageCount(output));
        Assert.Equal(0, PdfPageRenderer.ParsePageCount("Syntax Error: not a PDF"));
    }

    [Fact]
    public void Only_pdfs_are_rendered_page_by_page()
    {
        Assert.True(PdfPageRenderer.IsPdf("/docs/Report.PDF"));
        Assert.False(PdfPageRenderer.IsPdf("/docs/report.docx"));
    }
}
