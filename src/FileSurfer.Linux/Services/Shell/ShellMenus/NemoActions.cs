using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileSurfer.Core.Services.Shell;

namespace FileSurfer.Linux.Services.Shell.ShellMenus;

/// <summary>
/// Nemo (Cinnamon) actions: <c>.nemo_action</c> files in <c>nemo/actions</c>, with
/// <c>Selection</c>, <c>Extensions</c> / <c>Mimetypes</c>, <c>Dependencies</c> and
/// <c>Conditions</c> deciding where they show, and an <c>Exec</c> whose <c>&lt;script&gt;</c>
/// part is a script next to the action file.
/// </summary>
public sealed class NemoActions(IReadOnlyList<string> dirs, IReadOnlyList<string> languages) : IActionSource
{
    private const string Group = "Nemo Action";

    public static NemoActions ForCurrentUser(IReadOnlyList<string> languages) =>
        new(XdgDirs.Data().Select(d => Path.Combine(d.Dir, "nemo", "actions")).ToList(), languages);

    public IReadOnlyList<ShellMenuItem> Items(ActionContext context)
    {
        List<ShellMenuItem> items = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string dir in dirs)
            foreach (string file in ActionFiles.List(dir, "*.nemo_action", recursive: false))
                if (seen.Add(Path.GetFileName(file)) && ActionFiles.Read(file) is { } text && FromFile(KeyFile.Parse(text), file, context) is { } item)
                    items.Add(item);
        return items;
    }

    /// <summary>
    /// The entry one action file gives for the context, or null.
    /// </summary>
    public ShellMenuItem? FromFile(KeyFile file, string path, ActionContext context)
    {
        if (!file.HasGroup(Group) || !file.GetBool(Group, "Active", true))
            return null;
        if (file.Get(Group, "Exec") is not { Length: > 0 } exec)
            return null;
        if (!SelectionAllowed(file.Get(Group, "Selection") ?? "s", context))
            return null;
        if (!context.Request.IsBackground && !TypesAllowed(file, context))
            return null;
        if (!DependenciesMet(file.GetList(Group, "Dependencies")) || !ConditionsMet(file.GetList(Group, "Conditions")))
            return null;

        string? template = file.Get(Group, "Name", languages) ?? file.Get(Group, "_Name", languages);
        if (string.IsNullOrEmpty(template))
            return null;
        IReadOnlyList<ActionTarget> targets = context.Request.IsBackground ? [] : context.Targets;
        string folder = context.Request.Folder;
        string name = template
            .Replace("%N", targets.FirstOrDefault()?.Name ?? "", StringComparison.Ordinal)
            .Replace("%f", targets.FirstOrDefault()?.Name ?? "", StringComparison.Ordinal);
        string? icon = file.Get(Group, "Icon-Name");
        bool terminal = file.GetBool(Group, "Terminal", false);
        string actionDir = Path.GetDirectoryName(path) ?? "/";
        return ShellMenuItem.Command(name, icon, () => ActionRunner.Start(Argv(exec, actionDir, targets, folder), folder, terminal));
    }

    /// <summary>
    /// Expands the Exec line: <c>&lt;x&gt;</c> is a path next to the action file; <c>%F</c> /
    /// <c>%U</c> every item's path / URI, <c>%P</c> the open folder, <c>%f</c> / <c>%N</c> the first
    /// item's name, <c>%e</c> that name without its extension, <c>%p</c> the folder's name,
    /// <c>%%</c> a "%".
    /// </summary>
    public static IReadOnlyList<string> Argv(string exec, string actionDir, IReadOnlyList<ActionTarget> targets, string folder)
    {
        int open = exec.IndexOf('<');
        int close = exec.LastIndexOf('>');
        if (open >= 0 && close > open)
            exec = exec[..open] + exec[(open + 1)..close] + exec[(close + 1)..];
        List<string> tokens = DesktopExec.Tokenize(exec);
        if (open >= 0 && close > open && tokens.Count > 0 && !tokens[0].StartsWith('/'))
            tokens[0] = Path.Combine(actionDir, tokens[0]);

        ActionTarget? first = targets.FirstOrDefault();
        List<string> argv = new();
        foreach (string token in tokens)
        {
            if (token == "%F")
            {
                argv.AddRange(targets.Select(t => t.Path));
                continue;
            }
            if (token == "%U")
            {
                argv.AddRange(targets.Select(t => ActionRunner.Uri(t.Path)));
                continue;
            }
            StringBuilder sb = new();
            for (int i = 0; i < token.Length; i++)
            {
                if (token[i] != '%' || i + 1 >= token.Length)
                {
                    sb.Append(token[i]);
                    continue;
                }
                switch (token[++i])
                {
                    case '%': sb.Append('%'); break;
                    case 'F': sb.Append(string.Join(' ', targets.Select(t => t.Path))); break;
                    case 'U': sb.Append(string.Join(' ', targets.Select(t => ActionRunner.Uri(t.Path)))); break;
                    case 'P': sb.Append(folder); break;
                    case 'p': sb.Append(Path.GetFileName(folder.TrimEnd('/'))); break;
                    case 'f' or 'N': sb.Append(first?.Name); break;
                    case 'e': sb.Append(first is null ? "" : Path.GetFileNameWithoutExtension(first.Name)); break;
                    default: break;
                }
            }
            if (sb.Length > 0)
                argv.Add(sb.ToString());
        }
        return argv;
    }

    // s: one item; m: several; any; none: the background only; notnone: any selection; N: exactly N.
    private static bool SelectionAllowed(string selection, ActionContext context)
    {
        int count = context.Request.IsBackground ? 0 : context.Targets.Count;
        return selection.Trim().ToLowerInvariant() switch
        {
            "s" or "single" => count == 1,
            "m" or "multiple" => count > 1,
            "any" => true,
            "none" => count == 0,
            "notnone" => count > 0,
            string n when int.TryParse(n, out int exact) => count == exact,
            _ => false,
        };
    }

    // Each item must match Extensions (any, dir, nodirs, or extensions) or Mimetypes.
    private static bool TypesAllowed(KeyFile file, ActionContext context)
    {
        IReadOnlyList<string> extensions = file.GetList(Group, "Extensions");
        IReadOnlyList<string> mimes = file.GetList(Group, "Mimetypes");
        if (extensions.Count == 0 && mimes.Count == 0)
            return false; // Nemo requires one of them
        return context.Targets.All(t =>
            extensions.Any(e => ExtensionMatches(t, e)) || (mimes.Count > 0 && mimes.Any(m => !m.StartsWith('!') && context.Mimes.Matches(t.Mime, m))))
            && !context.Targets.Any(t => mimes.Any(m => m.StartsWith('!') && context.Mimes.Matches(t.Mime, m[1..])));
    }

    private static bool ExtensionMatches(ActionTarget target, string extension) =>
        extension.ToLowerInvariant() switch
        {
            "any" => true,
            "dir" => target.IsDirectory,
            "nodirs" => !target.IsDirectory,
            "none" => !target.IsDirectory && !target.Name.Contains('.'),
            string ext => !target.IsDirectory && target.Name.EndsWith("." + ext.TrimStart('.'), StringComparison.OrdinalIgnoreCase),
        };

    // Programs that must (or, with "!", must not) be installed.
    private static bool DependenciesMet(IReadOnlyList<string> dependencies) =>
        dependencies.All(d => d.StartsWith('!') ? !ActionRunner.OnPath(d[1..]) : ActionRunner.OnPath(d));

    // "exec <program>" runs it (shown when it succeeds); conditions about the desktop, removable
    // media, gsettings or D-Bus aren't evaluated, so actions that need them aren't shown.
    private static bool ConditionsMet(IReadOnlyList<string> conditions)
    {
        foreach (string condition in conditions)
        {
            if (!condition.StartsWith("exec ", StringComparison.Ordinal))
                return false;
            if (!ExitsZero(condition["exec ".Length..].Trim()))
                return false;
        }
        return true;
    }

    private static bool ExitsZero(string command)
    {
        try
        {
            ProcessStartInfo psi = new("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
            using Process? process = Process.Start(psi);
            if (process is null)
                return false;
            if (!process.WaitForExit(1000))
            {
                process.Kill(entireProcessTree: true);
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
