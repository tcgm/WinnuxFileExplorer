using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileSurfer.Core.Models;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// The file operations that can be retried with administrator rights after failing with
/// "access denied" (Explorer's "You'll need to provide administrator permission"). A fixed,
/// small set: nothing else ever runs elevated.
/// </summary>
public enum ElevatedKind
{
    Delete,
    CreateDirectory,
    Rename,
    Copy,
    Move,
}

/// <summary>
/// One elevated operation: <see cref="Sources"/> are the items acted on; <see cref="Target"/> is
/// the destination folder (Copy, Move) or the new full path (Rename).
/// </summary>
public sealed record ElevatedOperation(ElevatedKind Kind, IReadOnlyList<string> Sources, string? Target = null)
{
    /// <summary>
    /// Checks the operation is well-formed: absolute paths, a target where one is needed.
    /// </summary>
    public bool IsValid() =>
        Sources.Count > 0
        && Sources.All(p => Path.IsPathRooted(p) && !p.Contains('\0'))
        && (Kind is ElevatedKind.Delete or ElevatedKind.CreateDirectory
            ? Target is null
            : Target is not null && Path.IsPathRooted(Target) && !Target.Contains('\0'))
        && (Kind is not (ElevatedKind.CreateDirectory or ElevatedKind.Rename) || Sources.Count == 1);
}

/// <summary>
/// Runs <see cref="ElevatedOperation"/>s with administrator rights (pkexec on Linux, UAC on
/// Windows). The user is asked by the system for every operation.
/// </summary>
public interface IElevation
{
    public IResult Run(ElevatedOperation operation);
}

/// <summary>
/// Recognizes failures that administrator rights could fix.
/// </summary>
public static class PermissionErrors
{
    private static readonly string[] Markers =
    [
        "Access to the path",
        "is denied",
        "Permission denied",
        "Operation not permitted",
        "Access is denied",
        "UnauthorizedAccess",
    ];

    public static bool IsPermissionDenied(IResult result) =>
        !result.IsOk && result.Errors.Any(e => Markers.Any(m => e.Contains(m, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// Performs an <see cref="ElevatedOperation"/> with .NET file APIs (used by the elevated helper
/// process on Windows). Never overwrites: existing destinations are refused, as everywhere else
/// in the app.
/// </summary>
public static class ElevatedOperationRunner
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Serializes an operation for the helper, and the hash the helper checks it against (so a
    /// non-elevated process can't swap the file between writing and the elevated read).
    /// </summary>
    public static (string Json, string Sha256) Serialize(ElevatedOperation operation)
    {
        string json = JsonSerializer.Serialize(operation, Json);
        return (json, Hash(json));
    }

    /// <summary>
    /// Reads an operation back, refusing it unless the hash matches and it is well-formed.
    /// </summary>
    public static ElevatedOperation? Deserialize(string json, string expectedSha256)
    {
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(json)), Encoding.ASCII.GetBytes(expectedSha256)))
            return null;
        try
        {
            ElevatedOperation? op = JsonSerializer.Deserialize<ElevatedOperation>(json, Json);
            return op is not null && op.IsValid() ? op : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Performs the operation; returns null on success or an error message.
    /// </summary>
    public static string? Execute(ElevatedOperation op)
    {
        if (!op.IsValid())
            return "Invalid operation.";
        try
        {
            switch (op.Kind)
            {
                case ElevatedKind.Delete:
                    foreach (string path in op.Sources)
                        if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
                            Directory.Delete(path, recursive: true);
                        else
                            File.Delete(path);
                    break;
                case ElevatedKind.CreateDirectory:
                    if (Exists(op.Sources[0]))
                        return $"\"{op.Sources[0]}\" already exists.";
                    Directory.CreateDirectory(op.Sources[0]);
                    break;
                case ElevatedKind.Rename:
                    if (Exists(op.Target!))
                        return $"\"{op.Target}\" already exists.";
                    MoveOne(op.Sources[0], op.Target!);
                    break;
                case ElevatedKind.Copy or ElevatedKind.Move:
                    foreach (string source in op.Sources)
                    {
                        string target = Path.Combine(op.Target!, Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
                        if (Exists(target))
                            return $"\"{target}\" already exists.";
                        if (op.Kind == ElevatedKind.Move)
                            MoveOne(source, target);
                        else if (Directory.Exists(source))
                            Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, target, overwrite: false);
                        else
                            File.Copy(source, target, overwrite: false);
                    }
                    break;
            }
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void MoveOne(string source, string target)
    {
        if (Directory.Exists(source))
            Directory.Move(source, target);
        else
            File.Move(source, target, overwrite: false);
    }
}
