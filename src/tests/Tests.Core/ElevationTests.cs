using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace Tests.Core;

public sealed class ElevationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-elev-" + Guid.NewGuid().ToString("N"));

    public ElevationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    private string P(string name) => Path.Combine(_root, name);

    [Fact]
    public void Operations_must_be_well_formed()
    {
        Assert.True(new ElevatedOperation(ElevatedKind.Delete, [P("a")]).IsValid());
        Assert.False(new ElevatedOperation(ElevatedKind.Delete, []).IsValid());
        Assert.False(new ElevatedOperation(ElevatedKind.Delete, ["relative/path"]).IsValid());
        Assert.False(new ElevatedOperation(ElevatedKind.Copy, [P("a")]).IsValid()); // no target
        Assert.False(new ElevatedOperation(ElevatedKind.Rename, [P("a"), P("b")], P("c")).IsValid());
        Assert.False(new ElevatedOperation(ElevatedKind.Delete, [P("a\0b")]).IsValid());
    }

    [Fact]
    public void A_changed_operation_file_is_rejected()
    {
        (string json, string hash) = ElevatedOperationRunner.Serialize(new ElevatedOperation(ElevatedKind.Delete, [P("harmless")]));

        Assert.NotNull(ElevatedOperationRunner.Deserialize(json, hash));
        string tampered = json.Replace("harmless", "important", StringComparison.Ordinal);
        Assert.Null(ElevatedOperationRunner.Deserialize(tampered, hash));
    }

    [Fact]
    public void The_runner_never_overwrites()
    {
        File.WriteAllText(P("a.txt"), "new");
        Directory.CreateDirectory(P("dest"));
        File.WriteAllText(Path.Combine(P("dest"), "a.txt"), "mine");
        File.WriteAllText(P("b.txt"), "b");

        Assert.NotNull(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Copy, [P("a.txt")], P("dest"))));
        Assert.NotNull(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Rename, [P("b.txt")], P("a.txt"))));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(P("dest"), "a.txt")));
        Assert.Equal("new", File.ReadAllText(P("a.txt")));
    }

    [Fact]
    public void The_runner_performs_each_kind()
    {
        File.WriteAllText(P("f.txt"), "f");
        Directory.CreateDirectory(P("dir/sub"));
        Directory.CreateDirectory(P("dest"));

        Assert.Null(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.CreateDirectory, [P("made")])));
        Assert.Null(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Copy, [P("f.txt"), P("dir")], P("dest"))));
        Assert.Null(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Rename, [P("f.txt")], P("g.txt"))));
        Assert.Null(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Move, [P("g.txt")], P("made"))));
        Assert.Null(ElevatedOperationRunner.Execute(new ElevatedOperation(ElevatedKind.Delete, [P("dir")])));

        Assert.True(File.Exists(Path.Combine(P("dest"), "f.txt")));
        Assert.True(Directory.Exists(Path.Combine(P("dest"), "dir", "sub")));
        Assert.True(File.Exists(Path.Combine(P("made"), "g.txt")));
        Assert.False(Directory.Exists(P("dir")));
    }

    [Theory]
    [InlineData("Access to the path '/opt/x' is denied.", true)]
    [InlineData("mv: cannot move 'a' to 'b': Permission denied", true)]
    [InlineData("Operation not permitted", true)]
    [InlineData("\"a\" already exists.", false)]
    public void Recognizes_permission_errors(string message, bool expected) =>
        Assert.Equal(expected, PermissionErrors.IsPermissionDenied(SimpleResult.Error(message)));
}
