using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class PkexecElevationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-pkexec-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string P(string name) => Path.Combine(_root, name);

    private static readonly PkexecElevation Fake = new(program => "/usr/bin/" + program);

    [Fact]
    public void Commands_are_fixed_coreutils_with_paths_after_double_dash()
    {
        Assert.Equal("/usr/bin/rm -r --interactive=never -- /opt/a /opt/-b",
            Unpack(Fake.Command(new ElevatedOperation(ElevatedKind.Delete, ["/opt/a", "/opt/-b"]))));
        Assert.Equal("/usr/bin/mkdir -- /opt/new",
            Unpack(Fake.Command(new ElevatedOperation(ElevatedKind.CreateDirectory, ["/opt/new"]))));
        Assert.Equal("/usr/bin/mv -n -T -- /opt/a /opt/b",
            Unpack(Fake.Command(new ElevatedOperation(ElevatedKind.Rename, ["/opt/a"], "/opt/b"))));
        Assert.Equal("/usr/bin/cp -a -n -t /opt -- /home/u/f",
            Unpack(Fake.Command(new ElevatedOperation(ElevatedKind.Copy, ["/home/u/f"], "/opt"))));
        Assert.Equal("/usr/bin/mv -n -t /opt -- /home/u/f",
            Unpack(Fake.Command(new ElevatedOperation(ElevatedKind.Move, ["/home/u/f"], "/opt"))));
    }

    [Fact]
    public void Malformed_operations_build_no_command() =>
        Assert.Null(Fake.Command(new ElevatedOperation(ElevatedKind.Delete, ["relative"])));

    // Lists compare by reference inside tuples, so flatten to one string.
    private static string Unpack((string Program, List<string> Args)? command) =>
        string.Join(' ', [command!.Value.Program, .. command.Value.Args]);

    // The command lines are run for real (without pkexec, in a temporary folder the test owns),
    // so the coreutils flags (-n, -T, -t, --interactive=never) are checked against the actual
    // tools. pkexec itself needs a polkit daemon, which test containers don't have.
    [Fact]
    public void The_commands_work_with_the_real_coreutils()
    {
        if (OperatingSystem.IsWindows())
            return;

        PkexecElevation direct = new(program => new[] { "/usr/bin", "/bin" }.Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists));
        void Run(ElevatedOperation op)
        {
            (string program, List<string> args) = direct.Command(op)!.Value;
            System.Diagnostics.ProcessStartInfo psi = new(program) { UseShellExecute = false, RedirectStandardError = true };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            using System.Diagnostics.Process process = System.Diagnostics.Process.Start(psi)!;
            process.WaitForExit();
        }

        File.WriteAllText(P("a.txt"), "a");
        File.WriteAllText(P("-dash.txt"), "d");
        Directory.CreateDirectory(P("dest"));
        File.WriteAllText(Path.Combine(P("dest"), "a.txt"), "mine");

        Run(new ElevatedOperation(ElevatedKind.CreateDirectory, [P("made")]));
        Assert.True(Directory.Exists(P("made")));

        Run(new ElevatedOperation(ElevatedKind.Copy, [P("a.txt")], P("dest"))); // no clobber
        Assert.Equal("mine", File.ReadAllText(Path.Combine(P("dest"), "a.txt")));

        Run(new ElevatedOperation(ElevatedKind.Rename, [P("a.txt")], P("b.txt")));
        Run(new ElevatedOperation(ElevatedKind.Move, [P("b.txt"), P("-dash.txt")], P("made")));
        Assert.True(File.Exists(Path.Combine(P("made"), "b.txt")));
        Assert.True(File.Exists(Path.Combine(P("made"), "-dash.txt")));

        Run(new ElevatedOperation(ElevatedKind.Delete, [P("made")]));
        Assert.False(Directory.Exists(P("made")));
    }
}
