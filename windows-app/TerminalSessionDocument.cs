using System.Globalization;

namespace NexaRemote.App;

internal enum TerminalDocumentState
{
    Starting,
    Running,
    Exited,
    Closed,
    Error,
    Disconnected,
}

/// <summary>
/// A single Controller-side terminal session tracked by the Remote terminal
/// manager. The shell process lives on the Host; this object keeps the
/// Controller protocol endpoint, display metadata, and UI references together.
/// </summary>
internal sealed class TerminalSessionDocument
{
    public TerminalSessionDocument(string name, TerminalShell shell)
    {
        Id = Guid.NewGuid();
        Name = name;
        Shell = shell;
        CreatedAt = DateTime.Now;
    }

    public Guid Id { get; }

    public string Name { get; set; }

    public TerminalShell Shell { get; }

    public DateTime CreatedAt { get; }

    public TerminalDocumentState State { get; set; } = TerminalDocumentState.Starting;

    public string? StatusMessage { get; set; }

    public TerminalSession? Session { get; set; }

    public TerminalPane? Pane { get; set; }

    public bool Removed { get; set; }

    public bool IsLive => State is TerminalDocumentState.Starting or TerminalDocumentState.Running;

    public string ShellDisplay =>
        Shell == TerminalShell.PowerShell ? "Windows PowerShell" : "Command Prompt";

    public string Prompt =>
        Shell == TerminalShell.PowerShell ? "PS>" : "cmd>";

    public string StateDisplay => State switch
    {
        TerminalDocumentState.Starting => "Starting",
        TerminalDocumentState.Running => "Running",
        TerminalDocumentState.Exited => "Exited",
        TerminalDocumentState.Closed => "Closed",
        TerminalDocumentState.Error => "Error",
        TerminalDocumentState.Disconnected => "Disconnected",
        _ => "Closed",
    };

    public string Timestamp => CreatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
