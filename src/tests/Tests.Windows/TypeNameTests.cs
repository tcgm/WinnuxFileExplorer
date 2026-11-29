using FileSurfer.Windows.Models.FileInformation;

namespace Tests.Windows;

public class TypeNameTests
{
    [Fact]
    public void Shell_type_names_are_used()
    {
        // .exe is "Application" (localized) whatever is installed; .txt depends on the
        // association (it can legitimately be "TXT File").
        string? name = new WindowsFileInfoProvider().GetTypeName(".exe");

        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.NotEqual("EXE File", name);
    }

    [Fact]
    public void No_extension_falls_back() => Assert.Null(new WindowsFileInfoProvider().GetTypeName(""));
}
