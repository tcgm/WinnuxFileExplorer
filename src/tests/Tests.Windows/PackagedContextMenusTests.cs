using System.Xml.Linq;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

/// <summary>
/// File Explorer entries declared in app package manifests (as Photos declares "Edit with
/// Photos").
/// </summary>
public class PackagedContextMenusTests
{
    // From Microsoft.Windows.Photos' AppxManifest.xml, trimmed.
    private const string Manifest = """
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                 xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4"
                 xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5">
          <Applications><Application Id="App"><Extensions>
            <desktop4:Extension Category="windows.fileExplorerContextMenus">
              <desktop4:FileExplorerContextMenus>
                <desktop5:ItemType Type=".bmp"><desktop5:Verb Id="AShellEdit" Clsid="BFE0E2A4-C70C-4AD7-AC3D-10D1ECEBB5B4" /></desktop5:ItemType>
                <desktop5:ItemType Type="Directory\Background"><desktop5:Verb Id="Here" Clsid="{11111111-2222-3333-4444-555555555555}" /></desktop5:ItemType>
              </desktop4:FileExplorerContextMenus>
            </desktop4:Extension>
            <uap:Extension xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" Category="windows.fileTypeAssociation" />
          </Extensions></Application></Applications>
        </Package>
        """;

    [Fact]
    public void Manifest_entries_are_read_with_their_types()
    {
        Assert.Equal(
            [(".bmp", "{BFE0E2A4-C70C-4AD7-AC3D-10D1ECEBB5B4}"), (@"Directory\Background", "{11111111-2222-3333-4444-555555555555}")],
            PackagedContextMenus.FromXml(XDocument.Parse(Manifest))
        );
    }

    private sealed class NoClasses : IClassesRegistry
    {
        public string? Value(string key, string name = "") => key == ".jpg" ? "jpegfile" : null;
        public IReadOnlyList<string> Subkeys(string key) => [];
    }

    [Fact]
    public void Item_types_match_files_and_folders()
    {
        NoClasses registry = new();
        Assert.True(PackagedContextMenus.Applies(registry, ".bmp", new VerbTarget(@"C:\a.BMP", false)));
        Assert.True(PackagedContextMenus.Applies(registry, "*", new VerbTarget(@"C:\a.txt", false)));
        Assert.True(PackagedContextMenus.Applies(registry, "jpegfile", new VerbTarget(@"C:\a.jpg", false)));
        Assert.True(PackagedContextMenus.Applies(registry, "Directory", new VerbTarget(@"C:\dir", true)));
        Assert.False(PackagedContextMenus.Applies(registry, "*", new VerbTarget(@"C:\dir", true)));
        Assert.False(PackagedContextMenus.Applies(registry, ".bmp", new VerbTarget(@"C:\a.png", false)));
    }
}
