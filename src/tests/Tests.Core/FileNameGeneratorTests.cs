using FileSurfer.Core.Models;
using FileSurfer.Core.Models.FileInformation;
using Mocks;
using Mocks.Models;

namespace Tests.Core;

public sealed class InMemoryExistsFileInfoProvider : MockFileInfoProvider
{
    private readonly HashSet<string> _existingPaths = [];

    public void AddExisting(string directory, IEnumerable<string> names)
    {
        foreach (string name in names)
            _existingPaths.Add(LocalPathTools.Combine(directory, name));
    }

    public override ExistsInfo Exists(string path)
    {
        RecordCall(nameof(Exists), path);
        return _existingPaths.Contains(path)
            ? ExistsInfo.ExistsAsFile()
            : ExistsInfo.DoesNotExist();
    }

    public override Task<ExistsInfo> ExistsAsync(string path)
    {
        RecordCall(nameof(ExistsAsync), path);
        return Task.FromResult(Exists(path));
    }
}

public class FileNameGeneratorTests
{
    public static TheoryData<string, string[]> AvailableNameCases =>
        new()
        {
            { "report.txt", [] },
            { "report.txt", ["report.txt"] },
            { "report.txt", ["report.txt", "report (2).txt"] },
            { "archive.tar.gz", ["archive.tar.gz", "archive.tar (2).gz"] },
        };

    [Theory]
    [MemberData(nameof(AvailableNameCases))]
    public void GetAvailableName_GeneratesExpectedSuffixes(
        string inputName,
        string[] existingInDirectory
    )
    {
        const string dir = "/work";
        InMemoryExistsFileInfoProvider provider = new();
        provider.AddExisting(dir, existingInDirectory);

        string actual = FileNameGenerator.GetAvailableName(provider, dir, inputName);

        string expected = inputName;
        int suffix = 1; // Explorer-style: the unnumbered name is the first, then (2), (3)...
        while (existingInDirectory.Contains(expected))
        {
            suffix++;
            string noExt = Path.GetFileNameWithoutExtension(inputName);
            string ext = Path.GetExtension(inputName);
            expected = $"{noExt} ({suffix}){ext}";
        }
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(AvailableNameCases))]
    public async Task GetAvailableNameAsync_MatchesSyncBehavior(
        string inputName,
        string[] existingInDirectory
    )
    {
        const string dir = "/work";
        InMemoryExistsFileInfoProvider provider = new();
        provider.AddExisting(dir, existingInDirectory);

        string syncResult = FileNameGenerator.GetAvailableName(provider, dir, inputName);
        string asyncResult = await FileNameGenerator.GetAvailableNameAsync(
            provider,
            dir,
            inputName
        );

        Assert.Equal(syncResult, asyncResult);
    }

    [Theory]
    [InlineData(new string[0], "New folder")]
    [InlineData(new[] { "New folder" }, "New folder (2)")]
    [InlineData(new[] { "New folder", "New folder (2)" }, "New folder (3)")]
    public void GetAvailableName_NumbersLikeExplorer(string[] existing, string expected)
    {
        InMemoryExistsFileInfoProvider provider = new();
        provider.AddExisting("/work", existing);

        Assert.Equal(expected, FileNameGenerator.GetAvailableName(provider, "/work", "New folder"));
    }

    [Fact]
    public void GetNameMultipleDirs_EnsuresNameIsAvailableInAllDirectories()
    {
        const string name = "file.txt";
        const string dirA = "/a";
        const string dirB = "/b";
        const string dirC = "/c";
        InMemoryExistsFileInfoProvider provider = new();
        provider.AddExisting(dirA, [name, "file (1).txt"]);
        provider.AddExisting(dirB, [name]);
        provider.AddExisting(dirC, []);

        string actual = FileNameGenerator.GetNameMultipleDirs(provider, name, dirA, dirB, dirC);

        Assert.Equal("file (2).txt", actual);
    }

    public static TheoryData<string, string, string> CopyNameCases =>
        new()
        {
            { "/src/file.txt", "/dst", "file - Copy.txt" },
            { "/src/archive.tar.gz", "/dst", "archive.tar - Copy.gz" },
            { "/src/folder", "/dst", "folder - Copy" },
        };

    [Theory]
    [MemberData(nameof(CopyNameCases))]
    public void GetCopyName_GeneratesCopyNameForFilesAndDirectories(
        string entryPath,
        string targetDir,
        string expectedBaseName
    )
    {
        InMemoryExistsFileInfoProvider provider = new();
        IPathTools pathTools = provider.PathTools;
        IFileSystemEntry entry = Path.HasExtension(entryPath)
            ? new FileEntry(entryPath, pathTools)
            : new DirectoryEntry(entryPath, pathTools);

        string actual = FileNameGenerator.GetCopyName(provider, targetDir, entry);

        Assert.Equal(expectedBaseName, actual);
    }

    [Fact]
    public void GetAvailableNames_ReturnsEmptyArray_WhenNoEntries()
    {
        InMemoryExistsFileInfoProvider provider = new();

        string[] result = FileNameGenerator.GetAvailableNames(provider, [], "renamed.txt");

        Assert.Empty(result);
    }

    [Fact]
    public void GetAvailableNames_Throws_WhenFirstEntryHasNoParentDirectory()
    {
        InMemoryExistsFileInfoProvider provider = new();
        IPathTools pathTools = provider.PathTools;
        List<IFileSystemEntry> entries = [new FileEntry("just-a-file.txt", pathTools)];

        Assert.Throws<ArgumentException>(() =>
            FileNameGenerator.GetAvailableNames(provider, entries, "renamed.txt")
        );
    }

    [Fact]
    public void GetAvailableNames_GeneratesSequentialUniqueNames()
    {
        const string dir = "/work";
        InMemoryExistsFileInfoProvider provider = new();
        provider.AddExisting(dir, ["renamed (1).txt", "renamed (3).txt"]);
        IPathTools pathTools = provider.PathTools;

        List<IFileSystemEntry> entries =
        [
            new FileEntry("/work/old-a.txt", pathTools),
            new FileEntry("/work/old-b.txt", pathTools),
            new FileEntry("/work/old-c.txt", pathTools),
        ];

        string[] result = FileNameGenerator.GetAvailableNames(provider, entries, "renamed.txt");

        Assert.Equal(["renamed (2).txt", "renamed (4).txt", "renamed (5).txt"], result);
    }

    [Theory]
    [InlineData("report.txt", "report.md", true)]
    [InlineData("report.txt", "report", true)]
    [InlineData("report", "report.txt", true)]
    [InlineData("report.txt", "summary.txt", false)]
    [InlineData("report.txt", "report.TXT", false)]
    [InlineData("archive.tar.gz", "backup.tar.gz", false)]
    public void ExtensionChanges_DetectsAddedRemovedAndReplacedExtensions(string oldName, string newName, bool expected) =>
        Assert.Equal(expected, FileNameGenerator.ExtensionChanges(oldName, newName));

    [Theory]
    [InlineData("Vacation.jpg")]
    [InlineData("Vacation")]
    public void GetAvailableNames_KeepsEachItemsOwnExtension(string typed)
    {
        InMemoryExistsFileInfoProvider provider = new();
        IPathTools pathTools = provider.PathTools;
        List<IFileSystemEntry> entries =
        [
            new FileEntry("/work/IMG_1.jpg", pathTools),
            new FileEntry("/work/IMG_2.png", pathTools),
            new DirectoryEntry("/work/Raw", pathTools),
        ];

        Assert.Equal(
            ["Vacation (1).jpg", "Vacation (2).png", "Vacation (3)"],
            FileNameGenerator.GetAvailableNames(provider, entries, typed)
        );
    }

    [Fact]
    public void GetAvailableNames_KeepsADotThatIsNotAnExtensionOfTheSelection()
    {
        InMemoryExistsFileInfoProvider provider = new();
        IPathTools pathTools = provider.PathTools;
        List<IFileSystemEntry> entries = [new FileEntry("/work/a.txt", pathTools), new FileEntry("/work/b.txt", pathTools)];

        Assert.Equal(
            ["Report v1.2 (1).txt", "Report v1.2 (2).txt"],
            FileNameGenerator.GetAvailableNames(provider, entries, "Report v1.2")
        );
    }
}
