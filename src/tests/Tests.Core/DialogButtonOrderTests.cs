using System.Xml.Linq;

namespace Tests.Core;

/// <summary>
/// Dialogs put OK (Yes, Save, Continue...) before Cancel, as on Windows, not Cancel first as GTK
/// does. Checked in every window's layout: a Cancel button comes after every button beside it
/// that confirms or answers.
/// </summary>
public class DialogButtonOrderTests
{
    private static readonly HashSet<string> Answers = ["OK", "Ok", "Yes", "No", "Save", "Continue", "Extract", "Open"];
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string ViewsDir()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string views = Path.Combine(dir.FullName, "FileSurfer.Core", "Views");
            if (Directory.Exists(views))
                return views;
            views = Path.Combine(dir.FullName, "src", "FileSurfer.Core", "Views");
            if (Directory.Exists(views))
                return views;
        }
        throw new DirectoryNotFoundException("FileSurfer.Core/Views");
    }

    private static string Label(XElement button) =>
        (string?)button.Attribute("Content")
        ?? ((string?)button.Attribute(X + "Name"))?.Replace("Button", "")
        ?? "";

    /// <summary>Where a button shows in its row: its Grid.Column in a grid, else its place in the panel.</summary>
    private static int Place(XElement button, int index) =>
        button.Parent?.Name.LocalName == "Grid"
            ? int.Parse((string?)button.Attribute("Grid.Column") ?? "0")
            : index;

    public static IEnumerable<object[]> Layouts() =>
        Directory.EnumerateFiles(ViewsDir(), "*.axaml", SearchOption.AllDirectories)
            .Select(f => new object[] { Path.GetFileName(f) });

    [Theory]
    [MemberData(nameof(Layouts))]
    public void CancelComesAfterTheAnswers(string file)
    {
        string path = Directory.EnumerateFiles(ViewsDir(), file, SearchOption.AllDirectories).First();
        XDocument doc = XDocument.Load(path);
        foreach (XElement row in doc.Descendants().Where(e => e.Elements().Any(b => b.Name.LocalName == "Button")))
        {
            var buttons = row.Elements().Where(b => b.Name.LocalName == "Button")
                .Select((b, i) => (Label: Label(b), Place: Place(b, i))).ToList();
            foreach (var cancel in buttons.Where(b => b.Label == "Cancel"))
            {
                foreach (var answer in buttons.Where(b => Answers.Contains(b.Label)))
                    Assert.True(answer.Place < cancel.Place,
                        $"{file}: \"{answer.Label}\" should come before \"Cancel\"");
            }
        }
    }

    [Fact]
    public void TheLayoutsAreFound()
    {
        Assert.Contains(Layouts(), l => (string)l[0] == "ConfirmationDialogWindow.axaml");
    }
}
