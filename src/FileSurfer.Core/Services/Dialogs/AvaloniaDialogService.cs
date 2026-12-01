using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using FileSurfer.Core.Views.Dialogs;

namespace FileSurfer.Core.Services.Dialogs;

/// <summary>
/// Avalonia-based implementation of <see cref="IDialogService"/> that presents informational,
/// confirmation, and input dialogs, and wraps long-running operations in progress dialogs.
/// </summary>
public sealed class AvaloniaDialogService : IDialogService
{
    private const int ShowOpDialogDelayMs = 750;

    private readonly Window _parentWindow;

    /// <summary>
    /// Initializes a new instance of the <see cref="AvaloniaDialogService"/> class.
    /// </summary>
    /// <param name="parentWindow">
    /// Parent window used as the owner for modal dialogs and as the lock target for blocking flows.
    /// </param>
    public AvaloniaDialogService(Window parentWindow) => _parentWindow = parentWindow;

    public void InfoDialog(string title, string info) =>
        Dispatcher.UIThread.Post(() =>
        {
            new InfoDialogWindow { Title = title, Message = info }.ShowDialog(_parentWindow);
        });

    private async Task<T> ProgressDialogInternal<T>(
        string title,
        Task<T> opTask,
        ProgressReporter reporter,
        CancellationTokenSource? cts
    )
    {
        Task waitTask = Task.Delay(ShowOpDialogDelayMs);
        await Task.WhenAny(opTask, waitTask);
        if (opTask.IsCompleted)
        {
            cts?.Dispose();
            return await opTask;
        }

        // A conflict question asked before the progress window appeared stays in front: the
        // progress window waits until it's answered.
        while (_questionsOpen > 0 && !opTask.IsCompleted)
            await Task.WhenAny(opTask, Task.Delay(100));
        if (opTask.IsCompleted)
        {
            cts?.Dispose();
            return await opTask;
        }

        bool dialogClosedByUser = false;
        ProgressDialogWindow dialog = new()
        {
            Title = title,
            Reporter = reporter,
            Cts = cts,
        };
        dialog.Closed += (_, _) =>
        {
            dialogClosedByUser = true;
            if (ReferenceEquals(_openProgress, dialog))
                _openProgress = null;
        };

        await Dispatcher.UIThread.InvokeAsync(dialog.Show);
        _openProgress = dialog;

        try
        {
            return await opTask;
        }
        finally
        {
            if (ReferenceEquals(_openProgress, dialog))
                _openProgress = null;
            if (!dialogClosedByUser)
                await Dispatcher.UIThread.InvokeAsync(dialog.Close);
            cts?.Dispose();
        }
    }

    private async Task<T> LockWindowWithDialog<T>(
        string title,
        Task<T> opTask,
        ProgressReporter reporter,
        CancellationTokenSource? cts
    )
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _parentWindow.IsHitTestVisible = false;
        });

        try
        {
            return await ProgressDialogInternal(title, opTask, reporter, cts);
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _parentWindow.IsHitTestVisible = true;
            });
        }
    }

    public Task<T> BlockingDialogAsync<T>(string title, AsyncOperation<T> operation)
    {
        Task<T> opTask = operation();
        return LockWindowWithDialog(title, opTask, ProgressReporter.None, null);
    }

    public Task<T> BlockingDialogAsync<T>(string title, CancellableOperation<T> operation)
    {
        CancellationTokenSource cts = new();
        Task<T> opTask = operation(cts.Token);
        return LockWindowWithDialog(title, opTask, ProgressReporter.None, cts);
    }

    public Task<T> BlockingDialogAsync<T>(string title, ReportingOperation<T> operation)
    {
        ProgressReporter reporter = new();
        CancellationTokenSource cts = new();
        Task<T> opTask = operation(reporter, cts.Token);
        return LockWindowWithDialog(title, opTask, reporter, cts);
    }

    public Task<T> BackgroundDialogAsync<T>(string title, AsyncOperation<T> operation)
    {
        Task<T> opTask = operation();
        return ProgressDialogInternal(title, opTask, ProgressReporter.None, null);
    }

    public Task<T> BackgroundDialogAsync<T>(string title, CancellableOperation<T> operation)
    {
        CancellationTokenSource cts = new();
        Task<T> opTask = operation(cts.Token);
        return ProgressDialogInternal(title, opTask, ProgressReporter.None, cts);
    }

    public Task<T> BackgroundDialogAsync<T>(string title, ReportingOperation<T> operation)
    {
        ProgressReporter reporter = new();
        CancellationTokenSource cts = new();
        Task<T> opTask = operation(reporter, cts.Token);
        return ProgressDialogInternal(title, opTask, reporter, cts);
    }

    public async Task<bool> ConfirmationDialogAsync(string title, string question)
    {
        bool? result = await Dispatcher.UIThread.InvokeAsync(async () =>
            await new ConfirmationDialogWindow
            {
                Title = title,
                Question = question,
            }.ShowDialog<bool?>(_parentWindow)
        );
        return result is true;
    }

    public Task<bool?> ChoiceDialogAsync(
        string title,
        string question,
        string yesText,
        string noText,
        string? cancelText = null
    ) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
            await new ConfirmationDialogWindow
            {
                Title = title,
                Question = question,
                YesText = yesText,
                NoText = noText,
                CancelText = cancelText,
            }.ShowDialog<bool?>(_parentWindow)
        );

    public Task<ExtractAllChoice?> ExtractAllDialogAsync(string suggestedDestination) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
            await new ExtractAllWindow { SuggestedDestination = suggestedDestination }.ShowDialog<ExtractAllChoice?>(
                _parentWindow
            )
        );

    public Task<string?> InputDialogAsync(string title, string context, bool secret) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            InputDialogWindow dialog = new() { Title = title, Context = context };
            dialog.HideInput(secret);

            string? result = await dialog.ShowDialog<string?>(_parentWindow);
            return string.IsNullOrEmpty(result) ? null : result;
        });

    public Task<Shell.NetworkCredentials?> CredentialsDialogAsync(Shell.NetworkAuthRequest request) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
            await new CredentialsWindow { Request = request }.ShowDialog<Shell.NetworkCredentials?>(_parentWindow)
        );

    // The progress window of the operation in progress, which conflict questions sit on top of.
    private volatile ProgressDialogWindow? _openProgress;

    private int _questionsOpen;

    private async Task<T> AskConflict<T>(Func<Window, Task<T>> show)
    {
        Interlocked.Increment(ref _questionsOpen);
        try
        {
            return await show(ConflictOwner);
        }
        finally
        {
            Interlocked.Decrement(ref _questionsOpen);
        }
    }

    private Window ConflictOwner => _openProgress is { IsVisible: true } progress ? progress : _parentWindow;

    public Task<FileOperations.ConflictAnswer<FileOperations.FileConflictChoice>> FileConflictDialogAsync(
        FileOperations.FileConflict conflict
    ) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            ConflictDialogWindow dialog = new() { Topmost = true };
            dialog.ShowFile(conflict);
            (int Choice, bool ForAll)? answer = await AskConflict(owner => dialog.ShowDialog<(int, bool)?>(owner));
            return answer switch
            {
                null => new FileOperations.ConflictAnswer<FileOperations.FileConflictChoice>(FileOperations.FileConflictChoice.Cancel, false),
                { Choice: 0 } a => new(FileOperations.FileConflictChoice.Replace, a.ForAll),
                { Choice: 2 } => new(FileOperations.FileConflictChoice.DecideEach, false),
                { } a => new(FileOperations.FileConflictChoice.Skip, a.ForAll),
            };
        });

    public Task<System.Collections.Generic.IReadOnlyDictionary<string, FileOperations.KeepChoice>?> DecideEachDialogAsync(
        System.Collections.Generic.IReadOnlyList<FileOperations.FileConflict> conflicts
    ) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            DecideEachWindow dialog = new(conflicts) { Topmost = true };
            return await AskConflict(owner => dialog.ShowDialog<System.Collections.Generic.IReadOnlyDictionary<string, FileOperations.KeepChoice>?>(owner));
        });

    public Task<FileOperations.ConflictAnswer<FileOperations.FolderConflictChoice>> FolderConflictDialogAsync(
        FileOperations.FolderConflict conflict
    ) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            ConflictDialogWindow dialog = new() { Topmost = true };
            dialog.ShowFolder(conflict);
            (int Choice, bool ForAll)? answer = await AskConflict(owner => dialog.ShowDialog<(int, bool)?>(owner));
            return answer switch
            {
                null => new FileOperations.ConflictAnswer<FileOperations.FolderConflictChoice>(FileOperations.FolderConflictChoice.Cancel, false),
                { Choice: 0 } a => new(FileOperations.FolderConflictChoice.Merge, a.ForAll),
                { } a => new(FileOperations.FolderConflictChoice.Skip, a.ForAll),
            };
        });

    public Task<string?> SuggestInputDialogAsync(
        string title,
        string context,
        string suggestionLabel,
        IEnumerable<string> options
    ) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            SuggestInputDialogWindow dialog = new()
            {
                Title = title,
                Context = context,
                Options = options,
                SuggestionLabel = suggestionLabel,
            };
            string? result = await dialog.ShowDialog<string?>(_parentWindow);
            return string.IsNullOrEmpty(result) ? null : result;
        });
}
