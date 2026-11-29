using FileSurfer.Core.Services.Shell;
using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

// The elevated helper's side, run directly (no UAC prompt in tests).
public sealed class UacElevationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winnux-uac-" + Guid.NewGuid().ToString("N"));

    public UacElevationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void Helper_runs_a_matching_operation()
    {
        string target = Path.Combine(_root, "made");
        (string json, string hash) = ElevatedOperationRunner.Serialize(new ElevatedOperation(ElevatedKind.CreateDirectory, [target]));
        string file = Path.Combine(_root, "op.json");
        File.WriteAllText(file, json);

        Assert.Equal(0, UacElevation.RunHelper(file, hash));
        Assert.True(Directory.Exists(target));
    }

    [Fact]
    public void Helper_refuses_a_changed_operation_and_says_why()
    {
        string target = Path.Combine(_root, "made");
        (string json, string hash) = ElevatedOperationRunner.Serialize(new ElevatedOperation(ElevatedKind.CreateDirectory, [target]));
        string file = Path.Combine(_root, "op.json");
        File.WriteAllText(file, json.Replace("made", "other", StringComparison.Ordinal));

        Assert.Equal(1, UacElevation.RunHelper(file, hash));
        Assert.False(Directory.Exists(Path.Combine(_root, "other")));
        Assert.Contains("rejected", File.ReadAllText(file + ".result"));
    }
}
