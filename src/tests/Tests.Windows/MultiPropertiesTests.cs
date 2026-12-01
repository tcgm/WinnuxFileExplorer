using System.Runtime.InteropServices;
using FileSurfer.Windows.Services.Shell;

namespace Tests.Windows;

/// <summary>
/// The shell data object behind the several-items Properties sheet (SHMultiFileProperties).
/// The sheet itself isn't opened here.
/// </summary>
public sealed class MultiPropertiesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winnux-multiprops-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_data_object_is_made_for_several_items()
    {
        string a = Path.Combine(_dir, "a.txt");
        string sub = Path.Combine(_dir, "sub");
        File.WriteAllText(a, "a");
        Directory.CreateDirectory(sub);

        nint dataObject = WindowsFileProperties.CreateShellDataObject([a, sub], out string? error);

        Assert.NotEqual(0, dataObject);
        Assert.Null(error);
        Marshal.Release(dataObject);
    }

    [Fact]
    public void A_missing_item_is_reported()
    {
        nint dataObject = WindowsFileProperties.CreateShellDataObject([Path.Combine(_dir, "gone.txt")], out string? error);
        Assert.Equal(0, dataObject);
        Assert.Contains("gone.txt", error);
    }
}

/// <summary>
/// Opens the real several-items Properties sheet and closes it again. It shows a window, so it
/// only runs when WINNUX_UI_CHECK=1.
/// </summary>
public sealed class MultiPropertiesSheetCheck
{
    [DllImport("shell32.dll")]
    private static extern int SHMultiFileProperties(nint dataObject, uint flags);

    private delegate bool EnumProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hwnd, uint msg, nint w, nint l);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out Msg msg, nint hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref Msg msg);

    [Fact]
    public void The_sheet_opens_for_several_items()
    {
        if (Environment.GetEnvironmentVariable("WINNUX_UI_CHECK") != "1")
            return;
        string dir = Directory.CreateTempSubdirectory("winnux-sheet-").FullName;
        string first = Path.Combine(dir, "first.txt");
        string second = Path.Combine(dir, "second.txt");
        File.WriteAllText(first, "hello");
        File.WriteAllText(second, "world");

        int hr = -1;
        ManualResetEventSlim called = new();
        bool stop = false;
        // The sheet lives on the calling thread (the UI thread in the app), so this thread keeps
        // pumping messages until the check is done.
        Thread sta = new(() =>
        {
            nint obj = WindowsFileProperties.CreateShellDataObject([first, second], out _);
            hr = SHMultiFileProperties(obj, 0);
            Marshal.Release(obj);
            called.Set();
            while (!Volatile.Read(ref stop))
            {
                while (PeekMessage(out Msg msg, 0, 0, 0, 1))
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                Thread.Sleep(20);
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        called.Wait(TimeSpan.FromSeconds(10));
        Assert.True(hr >= 0, $"HRESULT {hr:X}");

        nint found = 0;
        string title = "";
        HashSet<string> seen = [];
        for (int i = 0; i < 40 && found == 0; i++)
        {
            Thread.Sleep(250);
            EnumWindows((h, _) =>
            {
                System.Text.StringBuilder sb = new(256);
                GetWindowText(h, sb, 256);
                if (sb.ToString().Contains("Properties") || sb.ToString().Contains("first"))
                    seen.Add($"{(IsWindowVisible(h) ? "visible" : "hidden")}: {sb}");
                if (IsWindowVisible(h) && sb.ToString().Contains("first.txt") && sb.ToString().Contains("Properties"))
                {
                    found = h;
                    title = sb.ToString();
                }
                return true;
            }, 0);
        }
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "winnux-sheet-title.txt"), title + Environment.NewLine + string.Join(Environment.NewLine, seen));
        if (found != 0)
            PostMessage(found, 0x0010, 0, 0); // WM_CLOSE
        Thread.Sleep(700);
        Volatile.Write(ref stop, true);
        sta.Join();
        Directory.Delete(dir, true);
        Assert.NotEqual(0, found);
    }
}
