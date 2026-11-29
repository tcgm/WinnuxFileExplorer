using FileSurfer.Core.Services.Shell;
using FileSurfer.Linux.Services.Shell;

namespace Tests.Linux;

public sealed class GioMounterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("winnux-gio-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("smb://nas/media", true)]
    [InlineData("SFTP://ana@box:2222/home", true)]
    [InlineData("ftp://ftp.example.com", true)]
    [InlineData("davs://cloud.example.com/remote.php/webdav", true)]
    [InlineData("  smb://nas/media  ", true)]
    [InlineData("file:///home/ana", false)]
    [InlineData("/home/ana", false)]
    [InlineData("C:\\Users", false)]
    [InlineData("http://example.com", false)]
    [InlineData("smb://", false)]
    public void Recognizes_network_locations(string text, bool expected) =>
        Assert.Equal(expected, NetworkUri.IsNetwork(text));

    [Fact]
    public void Parses_gio_prompts()
    {
        Assert.Equal(new GioMounter.Prompt(GioMounter.PromptKind.User, "ana"), GioMounter.ParsePrompt("User [ana]: "));
        Assert.Equal(new GioMounter.Prompt(GioMounter.PromptKind.Domain, "WORKGROUP"), GioMounter.ParsePrompt("Domain [WORKGROUP]: "));
        Assert.Equal(new GioMounter.Prompt(GioMounter.PromptKind.Password, ""), GioMounter.ParsePrompt("Password: "));
        Assert.Null(GioMounter.ParsePrompt("User [ana]:"));
        Assert.Null(GioMounter.ParsePrompt("Enter password for share “media” on “nas”:"));
    }

    [Fact]
    public void Reads_the_local_path_from_gio_info()
    {
        const string info = "display name: media on nas\nname: media\ntype: directory\nuri: smb://nas/media/\nlocal path: /run/user/1000/gvfs/smb-share:server=nas,share=media\nunix mount: gvfsd-fuse\n";
        Assert.Equal("/run/user/1000/gvfs/smb-share:server=nas,share=media", GioMounter.LocalPathFromInfo(info));
        Assert.Null(GioMounter.LocalPathFromInfo("display name: x\n"));
    }

    // A stand-in gio: "mount" prompts like gvfs does for an SMB share and accepts one password;
    // "info" reports a local path. What it read from stdin is written to a file to check that
    // the answers went there (and not to its arguments).
    private string FakeGio(string mountPoint, string password)
    {
        string script = Path.Combine(_root, "gio");
        string log = Path.Combine(_root, "answers");
        File.WriteAllText(script, $$"""
            #!/bin/sh
            echo "$@" >> '{{_root}}/args'
            if [ "$1" = info ]; then
              printf 'display name: media on nas\nlocal path: {{mountPoint}}\n'
              exit 0
            fi
            echo "Enter password for share “media” on “nas”:"
            while :; do
              printf 'User [nobody]: '; read u
              printf 'Domain [WORKGROUP]: '; read d
              printf 'Password: '; read p
              echo "$u|$d|$p" >> '{{log}}'
              if [ "$p" = '{{password}}' ]; then exit 0; fi
              echo "Enter password for share “media” on “nas”:"
            done
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return script;
    }

    [Fact]
    public async Task Answers_the_login_prompts_through_stdin_and_retries_a_refused_password()
    {
        if (OperatingSystem.IsWindows())
            return;
        string mountPoint = Directory.CreateDirectory(Path.Combine(_root, "smb-share:server=nas,share=media")).FullName;
        GioMounter mounter = new(FakeGio(mountPoint, "s3cret"));
        List<NetworkAuthRequest> asked = [];
        Queue<string> passwords = new(["wrong", "s3cret"]);

        var result = await mounter.MountAsync(
            "smb://nas/media",
            request =>
            {
                asked.Add(request);
                return Task.FromResult<NetworkCredentials?>(new NetworkCredentials("ana", "HOME", passwords.Dequeue()));
            },
            CancellationToken.None
        );

        Assert.True(result.IsOk, string.Join(", ", result.Errors));
        Assert.Equal(mountPoint, result.Value);
        Assert.Equal(2, asked.Count);
        Assert.False(asked[0].Retry);
        Assert.True(asked[1].Retry);
        Assert.True(asked[0].NeedsUser);
        Assert.True(asked[0].NeedsDomain);
        Assert.Equal("Enter password for share “media” on “nas”:", asked[0].Message);
        Assert.Equal(["ana|HOME|wrong", "ana|HOME|s3cret"], File.ReadAllLines(Path.Combine(_root, "answers")));
        Assert.DoesNotContain("s3cret", File.ReadAllText(Path.Combine(_root, "args")));
    }

    [Fact]
    public async Task Cancelling_the_dialog_stops_gio()
    {
        if (OperatingSystem.IsWindows())
            return;
        GioMounter mounter = new(FakeGio(_root, "s3cret"));

        var result = await mounter.MountAsync(
            "smb://nas/media",
            _ => Task.FromResult<NetworkCredentials?>(null),
            CancellationToken.None
        );

        Assert.False(result.IsOk);
        Assert.False(File.Exists(Path.Combine(_root, "answers")));
    }
}
