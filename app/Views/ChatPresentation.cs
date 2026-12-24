using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Aetherin.Views;

/// <summary>One rendered chat turn in the native chat surface.</summary>
public sealed class ChatRow : INotifyPropertyChanged
{
    public string Role { get; init; } = "user";

    private string _content = "";
    public string Content
    {
        get => _content;
        set
        {
            if (_content == value) return;
            _content = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Provenance line under assistant turns (backend · model ·
    /// policy · via · why). Empty for user turns.</summary>
    private string _provenance = "";
    public string Provenance
    {
        get => _provenance;
        set
        {
            if (_provenance == value) return;
            _provenance = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowProvenance));
        }
    }

    public bool IsUser => Role == "user";

    /// <summary>Provenance is only shown when present (assistant turns).</summary>
    public Microsoft.UI.Xaml.Visibility ShowProvenance =>
        string.IsNullOrEmpty(Provenance) ? Microsoft.UI.Xaml.Visibility.Collapsed
                                         : Microsoft.UI.Xaml.Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Pure presentation for the chat composer: whether the Send button is
/// enabled, whether Stop is visible, and the empty-state hint. Kept
/// UI-free and unit-testable; <see cref="ChatWindow"/> binds to it.
/// </summary>
public static class ChatPresentation
{
    public static bool CanSend(string? text, bool busy) =>
        !busy && !string.IsNullOrWhiteSpace(text);

    public static bool ShowStop(bool busy) => busy;

    public static string EmptyState(bool serverRunning, bool anyModelLoaded) =>
        !serverRunning ? "The llama server is not running yet."
        : !anyModelLoaded ? "No model is loaded. Load one from the flyout first."
        : "Ask anything — the routing policy decides where it goes.";

    /// <summary>Converts a stored thread into rows for the list, preserving
    /// provenance on assistant turns.</summary>
    public static IReadOnlyList<ChatRow> ToRows(ChatThread thread) =>
        thread.Messages.Select(m => new ChatRow
        {
            Role = m.Role,
            Content = m.Content,
            Provenance = m.Provenance,
        }).ToList();
}
