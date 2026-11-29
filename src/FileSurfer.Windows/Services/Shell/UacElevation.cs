using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using FileSurfer.Core.Models;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Runs <see cref="ElevatedOperation"/>s through UAC: the app starts itself elevated in a helper
/// mode (<c>--elevated-op FILE SHA256</c>) that performs that one operation and exits. The
/// operation is passed in a file whose hash is checked by the elevated process, so nothing
/// running without administrator rights can change what gets done between writing and reading.
/// </summary>
public sealed class UacElevation : IElevation
{
    public const string HelperFlag = "--elevated-op";

    public IResult Run(ElevatedOperation operation)
    {
        if (!operation.IsValid())
            return SimpleResult.Error("This operation can't be run with administrator permission.");
        if (Environment.ProcessPath is not { } exe)
            return SimpleResult.Error("The app's location couldn't be determined.");

        (string json, string hash) = ElevatedOperationRunner.Serialize(operation);
        string file = Path.Combine(Path.GetTempPath(), $"winnux-elevated-{Guid.NewGuid():N}.json");
        string resultFile = file + ".result";
        try
        {
            File.WriteAllText(file, json);
            ProcessStartInfo psi = new(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{HelperFlag} \"{file}\" {hash}",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using Process process = Process.Start(psi)!;
            process.WaitForExit();
            if (process.ExitCode == 0)
                return SimpleResult.Ok();

            string message = File.Exists(resultFile) ? File.ReadAllText(resultFile) : $"The operation failed (exit code {process.ExitCode}).";
            return SimpleResult.Error(message);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return SimpleResult.Error("Administrator permission wasn't given.");
        }
        catch (Exception ex)
        {
            return SimpleResult.Error(ex.Message);
        }
        finally
        {
            TryDelete(file);
            TryDelete(resultFile);
        }
    }

    /// <summary>
    /// The elevated side: performs the operation in <paramref name="file"/> if its hash matches,
    /// writes any error next to it and returns the process exit code.
    /// </summary>
    public static int RunHelper(string file, string hash)
    {
        string? error;
        try
        {
            ElevatedOperation? op = ElevatedOperationRunner.Deserialize(File.ReadAllText(file), hash);
            error = op is null ? "The operation was rejected (it changed after it was requested)." : ElevatedOperationRunner.Execute(op);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (error is null)
            return 0;
        try
        {
            File.WriteAllText(file + ".result", error);
        }
        catch (Exception)
        {
            // The caller reports a generic failure.
        }
        return 1;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception)
        {
            // Temp file; best effort.
        }
    }
}
