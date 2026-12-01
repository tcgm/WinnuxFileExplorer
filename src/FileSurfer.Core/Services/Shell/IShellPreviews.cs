using System;
using Avalonia.Controls;

namespace FileSurfer.Core.Services.Shell;

/// <summary>
/// Document previews drawn by the system for the preview pane, as Explorer shows them
/// (Windows preview handlers for PDFs, Office documents, code...).
/// </summary>
public interface IShellPreviews
{
    /// <summary>
    /// Gets whether a previewer is registered for the file's type.
    /// </summary>
    public bool CanPreview(string path);

    /// <summary>
    /// Creates a control showing the file's preview. It raises <see cref="IShellPreviewView.Failed"/>
    /// if the previewer can't be started; it is released when removed from the window.
    /// </summary>
    public IShellPreviewView CreateView(string path);
}

/// <summary>
/// A preview pane view drawn by a system previewer.
/// </summary>
public interface IShellPreviewView
{
    /// <summary>
    /// Gets the control to place in the preview pane.
    /// </summary>
    public Control Control { get; }

    /// <summary>
    /// Raised (on the UI thread) when the previewer couldn't show the file.
    /// </summary>
    public event Action? Failed;
}
