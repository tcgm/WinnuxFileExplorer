using System.Text;
using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

public class RecycleBinFilesTests
{
    private static readonly DateTime Deleted = new(2026, 11, 28, 17, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void ParsesVersion2()
    {
        byte[] data = RecycleBinFiles.CreateInfoV2(@"C:\Users\me\Documents\report.docx", 1234, Deleted);

        RecycleBinFiles.Info? info = RecycleBinFiles.ParseInfo(data);

        Assert.NotNull(info);
        Assert.Equal(@"C:\Users\me\Documents\report.docx", info.OriginalPath);
        Assert.Equal(1234, info.Size);
        Assert.Equal(Deleted, info.DeletedAtUtc);
    }

    [Fact]
    public void ParsesVersion1FixedField()
    {
        byte[] data = new byte[24 + 520];
        BitConverter.GetBytes(1L).CopyTo(data, 0);
        BitConverter.GetBytes(10L).CopyTo(data, 8);
        BitConverter.GetBytes(Deleted.ToFileTimeUtc()).CopyTo(data, 16);
        Encoding.Unicode.GetBytes(@"D:\old\file.txt").CopyTo(data, 24);

        Assert.Equal(@"D:\old\file.txt", RecycleBinFiles.ParseInfo(data)?.OriginalPath);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void RejectsTruncatedOrUnknownData(int length) =>
        Assert.Null(RecycleBinFiles.ParseInfo(new byte[length]));

    [Fact]
    public void ListRestoreAndPurge_OnAFakeBinFolder()
    {
        string root = Directory.CreateTempSubdirectory("winnux-recycle-").FullName;
        try
        {
            string bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            string original = Path.Combine(root, "docs", "a.txt");
            File.WriteAllText(Path.Combine(bin, "$RABC123.txt"), "content");
            File.WriteAllBytes(Path.Combine(bin, "$IABC123.txt"), RecycleBinFiles.CreateInfoV2(original, 7, Deleted));
            File.WriteAllText(Path.Combine(bin, "$RXYZ.txt"), "gone");
            File.WriteAllBytes(Path.Combine(bin, "$IXYZ.txt"), RecycleBinFiles.CreateInfoV2(Path.Combine(root, "b.txt"), 4, Deleted.AddHours(-1)));

            var items = RecycleBinFiles.List([bin]);
            Assert.Equal(["a.txt", "b.txt"], items.Select(i => i.Name));

            Assert.True(RecycleBinFiles.Restore(items[0]).IsOk);
            Assert.Equal("content", File.ReadAllText(original));
            Assert.False(File.Exists(Path.Combine(bin, "$IABC123.txt")));

            Assert.True(RecycleBinFiles.Purge(items[1]).IsOk);
            Assert.Empty(Directory.GetFiles(bin));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
