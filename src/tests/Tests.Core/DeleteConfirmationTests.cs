using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Dialogs;

namespace Tests.Core;

public class DeleteConfirmationTests
{
    private static readonly string Dir = Path.GetTempPath();

    [Fact]
    public void SingleFile_NamesTheFile()
    {
        FileEntry file = new(Path.Combine(Dir, "report.docx"), LocalPathTools.Instance);

        (string title, string question) = DeleteConfirmation.ForPermanentDelete([file]);

        Assert.Equal("Delete File", title);
        Assert.Contains("permanently delete this file", question);
        Assert.Contains("report.docx", question);
    }

    [Fact]
    public void SingleFolder_SaysFolder()
    {
        DirectoryEntry dir = new(Path.Combine(Dir, "Photos"), LocalPathTools.Instance);

        (string title, string question) = DeleteConfirmation.ForPermanentDelete([dir]);

        Assert.Equal("Delete Folder", title);
        Assert.Contains("this folder", question);
        Assert.Contains("Photos", question);
    }

    [Fact]
    public void MultipleItems_GivesCount()
    {
        IFileSystemEntry[] entries =
        [
            new FileEntry(Path.Combine(Dir, "a.txt"), LocalPathTools.Instance),
            new FileEntry(Path.Combine(Dir, "b.txt"), LocalPathTools.Instance),
            new DirectoryEntry(Path.Combine(Dir, "c"), LocalPathTools.Instance),
        ];

        (string title, string question) = DeleteConfirmation.ForPermanentDelete(entries);

        Assert.Equal("Delete Multiple Items", title);
        Assert.Contains("these 3 items", question);
    }

    [Fact]
    public void Recycle_questions_name_the_recycle_bin()
    {
        (string title, string question) = DeleteConfirmation.ForRecycle(
            [new FileEntry(Path.Combine(Dir, "a.txt"), LocalPathTools.Instance)]
        );
        Assert.Equal("Delete File", title);
        Assert.StartsWith("Are you sure you want to move this file to the Recycle Bin?", question);

        (title, question) = DeleteConfirmation.ForRecycle(
            [
                new FileEntry(Path.Combine(Dir, "a.txt"), LocalPathTools.Instance),
                new DirectoryEntry(Path.Combine(Dir, "c"), LocalPathTools.Instance),
            ]
        );
        Assert.Equal("Delete Multiple Items", title);
        Assert.Equal("Are you sure you want to move these 2 items to the Recycle Bin?", question);
    }
}
