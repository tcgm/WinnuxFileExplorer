using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace FileSurfer.Core.Services.Dialogs;

/// <summary>
/// Represents an asynchronous operation with no cancellation token or progress reporting.
/// </summary>
/// <typeparam name="T">
/// Result type produced by the operation.
/// </typeparam>
/// <returns>
/// A task that resolves to the operation result.
/// </returns>
public delegate Task<T> AsyncOperation<T>();

/// <summary>
/// Represents an asynchronous operation that supports cancellation.
/// </summary>
/// <typeparam name="T">
/// Result type produced by the operation.
/// </typeparam>
/// <param name="ct">
/// Cancellation token used to stop the operation.
/// </param>
/// <returns>
/// A task that resolves to the operation result.
/// </returns>
public delegate Task<T> CancellableOperation<T>(CancellationToken ct);

/// <summary>
/// Represents an asynchronous operation that supports progress reporting and cancellation.
/// </summary>
/// <typeparam name="T">
/// Result type produced by the operation.
/// </typeparam>
/// <param name="reporter">
/// Progress reporter used to emit status updates.
/// </param>
/// <param name="ct">
/// Cancellation token used to stop the operation.
/// </param>
/// <returns>
/// A task that resolves to the operation result.
/// </returns>
public delegate Task<T> ReportingOperation<T>(ProgressReporter reporter, CancellationToken ct);

/// <summary>
/// The answer to the Extract all dialog.
/// </summary>
/// <param name="Destination">Folder to extract into (created if missing).</param>
/// <param name="ShowWhenDone">Open the folder in a new window afterwards.</param>
public sealed record ExtractAllChoice(string Destination, bool ShowWhenDone);

/// <summary>
/// Defines dialog workflows for informational prompts, confirmations, input collection, and
/// execution wrappers for long-running asynchronous operations.
/// </summary>
[SuppressMessage(
    "ReSharper",
    "UnusedMember.Global",
    Justification = "Methods are included for parity."
)]
public interface IDialogService
{
    /// <summary>
    /// Shows a non-blocking informational dialog.
    /// </summary>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="info">
    /// Informational message text to display.
    /// </param>
    public void InfoDialog(string title, string info);

    /// <summary>
    /// Runs an asynchronous operation inside a blocking dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Operation to execute while the dialog remains active.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BlockingDialogAsync<T>(string title, AsyncOperation<T> operation);

    /// <summary>
    /// Runs a cancellable asynchronous operation inside a blocking dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Cancellable operation to execute while the dialog remains active.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BlockingDialogAsync<T>(string title, CancellableOperation<T> operation);

    /// <summary>
    /// Runs a progress-reporting, cancellable operation inside a blocking dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Operation that reports progress and supports cancellation.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BlockingDialogAsync<T>(string title, ReportingOperation<T> operation);

    /// <summary>
    /// Runs an asynchronous operation with a non-blocking progress dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Operation to execute in the background dialog context.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BackgroundDialogAsync<T>(string title, AsyncOperation<T> operation);

    /// <summary>
    /// Runs a cancellable asynchronous operation with a non-blocking progress dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Cancellable operation to execute in the background dialog context.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BackgroundDialogAsync<T>(string title, CancellableOperation<T> operation);

    /// <summary>
    /// Runs a progress-reporting, cancellable operation with a non-blocking progress dialog.
    /// </summary>
    /// <typeparam name="T">
    /// Result type returned by the wrapped operation.
    /// </typeparam>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="operation">
    /// Operation that reports progress and supports cancellation.
    /// </param>
    /// <returns>
    /// A task that resolves to the operation result.
    /// </returns>
    public Task<T> BackgroundDialogAsync<T>(string title, ReportingOperation<T> operation);

    /// <summary>
    /// Shows a confirmation dialog and returns the user's yes/no decision.
    /// </summary>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="question">
    /// Confirmation question shown to the user.
    /// </param>
    /// <returns>
    /// A task that returns <see langword="true"/> when confirmed, otherwise <see langword="false"/>.
    /// </returns>
    public Task<bool> ConfirmationDialogAsync(string title, string question);

    /// <summary>
    /// Shows a two-choice dialog with custom button labels.
    /// </summary>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="question">
    /// Question shown to the user.
    /// </param>
    /// <param name="yesText">
    /// Label of the affirmative button.
    /// </param>
    /// <param name="noText">
    /// Label of the alternative button. Enter selects this choice.
    /// </param>
    /// <returns>
    /// <see langword="true"/> for <paramref name="yesText"/>, <see langword="false"/> for
    /// <paramref name="noText"/>, or <see langword="null"/> when the dialog was cancelled
    /// (Escape or closing the window).
    /// </returns>
    /// <summary>
    /// Shows Explorer's Extract all dialog with <paramref name="suggestedDestination"/> filled
    /// in. Returns <see langword="null"/> when cancelled.
    /// </summary>
    public Task<ExtractAllChoice?> ExtractAllDialogAsync(string suggestedDestination);

    /// <summary>
    /// Asks a question with two answers (true / false), and optionally a third
    /// <paramref name="cancelText"/> button; Cancel, Esc or closing the window give null.
    /// </summary>
    public Task<bool?> ChoiceDialogAsync(string title, string question, string yesText, string noText, string? cancelText = null);

    /// <summary>
    /// Shows an input dialog and returns user-entered text.
    /// </summary>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="context">
    /// Context message displayed above the input field.
    /// </param>
    /// <param name="secret">
    /// Indicates whether input should be masked (for sensitive values).
    /// </param>
    /// <returns>
    /// A task that returns the entered text, or <see langword="null"/> when the dialog is canceled.
    /// </returns>
    public Task<string?> InputDialogAsync(string title, string context, bool secret);

    /// <summary>
    /// Shows "Enter network credentials" for a network location that wants a login.
    /// </summary>
    /// <returns>The answers (used once, never stored), or null when cancelled.</returns>
    public Task<Shell.NetworkCredentials?> CredentialsDialogAsync(Shell.NetworkAuthRequest request);

    /// <summary>
    /// Shows "Replace or Skip Files" for one file conflict.
    /// </summary>
    public Task<FileOperations.ConflictAnswer<FileOperations.FileConflictChoice>> FileConflictDialogAsync(
        FileOperations.FileConflict conflict
    );

    /// <summary>
    /// Shows "Confirm Folder Replace" (merge?) for one folder conflict.
    /// </summary>
    /// <summary>
    /// Explorer's "Let me decide for each file" list: which version(s) of each clashing file to
    /// keep (by destination path); null on Cancel.
    /// </summary>
    public Task<System.Collections.Generic.IReadOnlyDictionary<string, FileOperations.KeepChoice>?> DecideEachDialogAsync(
        System.Collections.Generic.IReadOnlyList<FileOperations.FileConflict> conflicts
    );

    public Task<FileOperations.ConflictAnswer<FileOperations.FolderConflictChoice>> FolderConflictDialogAsync(
        FileOperations.FolderConflict conflict
    );

    /// <summary>
    /// Shows an input dialog with suggested options and returns user-entered or selected text.
    /// </summary>
    /// <param name="title">
    /// Dialog window title.
    /// </param>
    /// <param name="context">
    /// Context message displayed above the input field.
    /// </param>
    /// <param name="suggestionLabel">
    /// Label shown next to the suggestions list.
    /// </param>
    /// <param name="options">
    /// Suggested input values available for quick selection.
    /// </param>
    /// <returns>
    /// A task that returns the entered/selected text, or <see langword="null"/> when canceled.
    /// </returns>
    public Task<string?> SuggestInputDialogAsync(
        string title,
        string context,
        string suggestionLabel,
        IEnumerable<string> options
    );
}
