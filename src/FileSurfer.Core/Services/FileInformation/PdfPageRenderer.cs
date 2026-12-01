using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FileSurfer.Core.Services.FileInformation;

/// <summary>
/// Renders the pages of a PDF for the preview pane, so it can be scrolled through as in
/// Explorer. Uses poppler's <c>pdfinfo</c> and <c>pdftoppm</c> (poppler-utils), found on most
/// Linux desktops; without them the preview pane shows the first page as before.
/// </summary>
public static partial class PdfPageRenderer
{
    private static readonly Lazy<bool> Tools = new(() => IsOnPath("pdftoppm") && IsOnPath("pdfinfo"));

    /// <summary>
    /// Gets whether PDFs can be rendered page by page.
    /// </summary>
    public static bool IsAvailable => Tools.Value;

    public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static bool IsOnPath(string program)
    {
        string[] names = OperatingSystem.IsWindows() ? [program + ".exe"] : [program];
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => names.Any(name => File.Exists(Path.Combine(dir, name))));
    }

    [GeneratedRegex(@"^Pages:\s+(\d+)", RegexOptions.Multiline)]
    private static partial Regex PagesLine();

    /// <summary>
    /// Parses the page count from <c>pdfinfo</c>'s output; 0 when missing.
    /// </summary>
    public static int ParsePageCount(string pdfinfoOutput) =>
        PagesLine().Match(pdfinfoOutput) is { Success: true } m && int.TryParse(m.Groups[1].Value, out int pages) ? pages : 0;

    /// <summary>
    /// Gets the number of pages; 0 when the file can't be read.
    /// </summary>
    public static async Task<int> PageCountAsync(string path, CancellationToken ct)
    {
        string? output = await RunAsync("pdfinfo", [path], ct);
        return output is null ? 0 : ParsePageCount(output);
    }

    /// <summary>
    /// Renders page <paramref name="page"/> (from 1) <paramref name="width"/> pixels wide, as
    /// PNG bytes; <see langword="null"/> on failure.
    /// </summary>
    public static async Task<byte[]?> RenderPageAsync(string path, int page, int width, CancellationToken ct)
    {
        string prefix = Path.Combine(Path.GetTempPath(), "winnux-pdf-" + Guid.NewGuid().ToString("N"));
        string png = prefix + ".png";
        try
        {
            string p = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string w = width.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string? done = await RunAsync(
                "pdftoppm",
                ["-f", p, "-l", p, "-singlefile", "-png", "-scale-to-x", w, "-scale-to-y", "-1", path, prefix],
                ct
            );
            return done is not null && File.Exists(png) ? await File.ReadAllBytesAsync(png, ct) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(png);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // a leftover temp file
            }
        }
    }

    // Runs a tool and returns its output, or null if it failed, timed out or was cancelled.
    private static async Task<string?> RunAsync(string program, string[] args, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            using Process process = Process.Start(psi)!;
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
