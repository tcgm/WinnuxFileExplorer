using System;
using System.Collections.Generic;
using System.Data.OleDb;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Windows.Services.Shell;

/// <summary>
/// Searches through Windows Search's index (the same one Explorer uses), so results show at
/// once. Folders outside the index simply return nothing from it; the search's folder crawl
/// still covers them.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSearchIndex : ISearchIndex
{
    private const string ConnectionString = "Provider=Search.CollatorDSO;Extended Properties='Application=Windows';";

    /// <summary>
    /// The most results taken from the index for one search.
    /// </summary>
    public const int MaxResults = 20000;

    public string Name => "Windows Search";

    public Task<IReadOnlyList<string>?> FindAsync(IReadOnlyList<string> words, string root, bool recursive, CancellationToken ct) =>
        Task.Run<IReadOnlyList<string>?>(
            () =>
            {
                if (words.Count == 0)
                    return null;
                // The index keeps final paths (a folder reached through a junction or a
                // relocated profile is indexed under its real location): ask about that, and
                // give the results back under the path being browsed.
                string shown = root.TrimEnd('\\');
                string real = FinalPath(shown) ?? shown;
                try
                {
                    using OleDbConnection connection = new(ConnectionString);
                    connection.Open();
                    using OleDbCommand command = new(Query(words, real, recursive), connection);
                    using CancellationTokenRegistration cancel = ct.Register(command.Cancel);
                    using OleDbDataReader reader = command.ExecuteReader();
                    List<string> paths = [];
                    while (reader.Read() && !ct.IsCancellationRequested)
                        if (reader[0] is string path && MapBack(path, real, shown) is { } mapped)
                            paths.Add(mapped);
                    return paths;
                }
                catch (Exception ex) when (ex is OleDbException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    return null; // Windows Search off or unavailable: the crawl alone is used
                }
            },
            ct
        );

    /// <summary>
    /// The Windows Search SQL for names containing every word under <paramref name="root"/>
    /// (SCOPE: subfolders too; DIRECTORY: the folder itself only).
    /// </summary>
    public static string Query(IReadOnlyList<string> words, string root, bool recursive)
    {
        StringBuilder sql = new();
        sql.Append("SELECT TOP ").Append(MaxResults).Append(" System.ItemPathDisplay FROM SystemIndex WHERE ");
        sql.Append(recursive ? "SCOPE='file:" : "DIRECTORY='file:").Append(Quote(root.TrimEnd('\\'))).Append('\'');
        foreach (string word in words)
            sql.Append(" AND System.FileName LIKE '%").Append(Quote(EscapeLike(word))).Append("%'");
        return sql.ToString();
    }

    /// <summary>
    /// Puts an indexed path under the folder as it is browsed; null if it isn't under it.
    /// </summary>
    public static string? MapBack(string indexed, string real, string shown)
    {
        if (indexed.Length > real.Length
            && indexed.StartsWith(real, StringComparison.OrdinalIgnoreCase)
            && indexed[real.Length] == '\\')
            return shown + indexed[real.Length..];
        return null;
    }

    // The folder's final path (junctions, subst drives and relocated folders resolved).
    private static string? FinalPath(string dir)
    {
        const uint FileShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000;
        using Microsoft.Win32.SafeHandles.SafeFileHandle handle = CreateFileW(dir, 0, FileShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;
        char[] buffer = new char[1024];
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
            return null;
        string path = new(buffer, 0, (int)length);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
            return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file, char[] path, uint length, uint flags);

    private static string Quote(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    // LIKE wildcards in a word are matched literally.
    private static string EscapeLike(string word) =>
        word.Replace("[", "[[]", StringComparison.Ordinal)
            .Replace("%", "[%]", StringComparison.Ordinal)
            .Replace("_", "[_]", StringComparison.Ordinal);
}
