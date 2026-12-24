using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Aetherin.Engine;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Windows.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace Aetherin.Views;

/// <summary>
/// Native chat surface: a real window that decides where each prompt goes
/// via <see cref="FleetService"/> (forced keywords → LLM classifier →
/// heuristic, then a backend pick under the active policy) and streams the
/// reply from the chosen backend — local llama-server or a cloud provider.
/// Every assistant turn carries its provenance line (backend · model ·
/// policy · via · why), and threads persist in
/// <see cref="ChatHistory"/>. The Alt+Space overlay still uses the
/// llama.cpp WebUI; this window is the decision-driven path.
/// </summary>
public sealed partial class ChatWindow : Window
{
    private const double WindowWidthDips = 760;
    private const double WindowHeightDips = 560;

    private readonly ObservableCollection<ChatRow> _rows = [];
    private ChatThread? _thread;
    private CancellationTokenSource? _streamCancel;

    public ChatWindow()
    {
        InitializeComponent();
        Title = "Chat";
        ConfigureWindow();
        ThreadList.ItemsSource = _rows;
        LoadThread();
        RefreshChrome();
    }

    private void ConfigureWindow()
    {
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsResizable = true;
        presenter.IsMaximizable = true;
        presenter.IsMinimizable = true;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Size on the cursor monitor (DIPs → physical pixels at that DPI).
        var hmon = GetMonitorAtCursor();
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (hmon != IntPtr.Zero && GetMonitorInfo(hmon, ref mi))
        {
            GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, out var dpiX, out _);
            var workWidth = mi.rcWork.Right - mi.rcWork.Left;
            var workHeight = mi.rcWork.Bottom - mi.rcWork.Top;
            var width = (int)Math.Min(Math.Round(WindowWidthDips * dpiX / 96.0), workWidth * 0.9);
            var height = (int)Math.Min(Math.Round(WindowHeightDips * dpiX / 96.0), workHeight * 0.9);
            AppWindow.Resize(new SizeInt32(width, height));
            AppWindow.Move(new PointInt32(
                mi.rcWork.Left + (workWidth - width) / 2,
                mi.rcWork.Top + (workHeight - height) / 2));
        }
        else
        {
            AppWindow.Resize(new SizeInt32(760, 560));
        }
    }

    private void LoadThread()
    {
        _thread = ChatHistory.Load().FirstOrDefault() ?? ChatHistory.NewThread();
        _rows.Clear();
        foreach (var row in ChatPresentation.ToRows(_thread)) _rows.Add(row);
        RefreshChrome();
    }

    private void RefreshChrome()
    {
        PolicyChip.Text = $"policy: {Settings.Current.RoutingPolicy}";
        var running = LlamaManager.Shared.ServerStatus == LlamaManager.ServerState.Running;
        var loaded = LlamaManager.Shared.LoadedModelId is not null;
        EmptyHint.Text = ChatPresentation.EmptyState(running, loaded);
        EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateComposerState();
    }

    private void UpdateComposerState()
    {
        var busy = _streamCancel is not null;
        SendButton.IsEnabled = ChatPresentation.CanSend(Composer.Text, busy);
        StopButton.Visibility = ChatPresentation.ShowStop(busy) ? Visibility.Visible : Visibility.Collapsed;
        Composer.IsEnabled = !busy;
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        _thread = ChatHistory.NewThread();
        _rows.Clear();
        RefreshChrome();
        Composer.Focus(FocusState.Programmatic);
    }

    private void Composer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SendAsync();
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

    private void Stop_Click(object sender, RoutedEventArgs e) => _streamCancel?.Cancel();

    private async Task SendAsync()
    {
        var text = Composer.Text.Trim();
        if (!ChatPresentation.CanSend(text, _streamCancel is not null) || _thread is null) return;
        Composer.Text = "";
        _streamCancel = new CancellationTokenSource();
        var cancel = _streamCancel.Token;
        var thread = _thread;
        thread = ChatHistory.Append(thread, new ChatMessage("user", text));
        _thread = thread;
        _rows.Add(new ChatRow { Role = "user", Content = text });
        UpdateComposerState();
        RefreshChrome();

        var assistant = new ChatRow { Role = "assistant" };
        _rows.Add(assistant);
        try
        {
            var decision = await FleetService.Instance.DecideAsync(
                text, Settings.Current.RoutingPolicy, cancel: cancel).ConfigureAwait(false);
            if (decision.Blocked.Length > 0)
            {
                assistant.Content = $"Blocked: {decision.Blocked}";
                assistant.Provenance = decision.Provenance;
                _thread = ChatHistory.Append(thread, new ChatMessage("assistant", assistant.Content, decision.Provenance));
                return;
            }
            assistant.Provenance = decision.Provenance;
            var history = thread.Messages
                .Select(m => (m.Role, m.Content)).ToList();
            var reply = new System.Text.StringBuilder();
            if (decision.Backend.StartsWith("cloud:", StringComparison.Ordinal))
            {
                // Cloud goes through FleetService's catalog path.
                await foreach (var chunk in FleetService.Instance.StreamAsync(decision, text, cancel)
                    .WithCancellation(cancel).ConfigureAwait(false))
                {
                    reply.Append(chunk);
                    assistant.Content = reply.ToString();
                }
            }
            else
            {
                await foreach (var chunk in LlamaManager.Shared.StreamChatAsync(history, decision.Model, cancel)
                    .WithCancellation(cancel).ConfigureAwait(false))
                {
                    reply.Append(chunk);
                    assistant.Content = reply.ToString();
                }
            }
            _thread = ChatHistory.Append(thread,
                new ChatMessage("assistant", reply.ToString(), decision.Provenance));
        }
        catch (OperationCanceledException)
        {
            // Persist the partial reply — Stop must not lose what arrived.
            // Cancellation during DecideAsync (no content yet) persists nothing.
            if (!string.IsNullOrEmpty(assistant.Content))
            {
                assistant.Content += " [stopped]";
                _thread = ChatHistory.Append(thread,
                    new ChatMessage("assistant", assistant.Content, assistant.Provenance));
            }
        }
        catch (Exception ex)
        {
            assistant.Content = $"Error: {ex.Message}";
        }
        finally
        {
            _streamCancel.Dispose();
            _streamCancel = null;
            UpdateComposerState();
            RefreshChrome();
        }
    }

    // ---- Win32 helpers (same shape as SettingsWindow) ----
    private const uint MDT_EFFECTIVE_DPI = 0;
    private const int MONITOR_DEFAULTTONEAREST = 2;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromPoint(long x, long y, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForMonitor(IntPtr hmon, uint dpiType, out uint dpiX, out uint dpiY);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private IntPtr GetMonitorAtCursor()
    {
        return GetCursorPos(out var pt) ? MonitorFromPoint(pt.X, pt.Y, MONITOR_DEFAULTTONEAREST)
                                       : IntPtr.Zero;
    }
}
