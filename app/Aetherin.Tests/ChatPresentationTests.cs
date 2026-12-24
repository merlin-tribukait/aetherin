using Aetherin.Views;
using Xunit;

namespace Aetherin.Tests;

/// <summary>Composer enable/stop rules and thread → row mapping.</summary>
public class ChatPresentationTests
{
    [Fact]
    public void CanSend_RequiresTextAndNotBusy()
    {
        Assert.True(ChatPresentation.CanSend("hello", busy: false));
        Assert.False(ChatPresentation.CanSend("  ", busy: false));
        Assert.False(ChatPresentation.CanSend("", busy: false));
        Assert.False(ChatPresentation.CanSend("hello", busy: true));
    }

    [Fact]
    public void ShowStop_OnlyWhileBusy()
    {
        Assert.True(ChatPresentation.ShowStop(true));
        Assert.False(ChatPresentation.ShowStop(false));
    }

    [Fact]
    public void EmptyState_AdvisesByServerState()
    {
        Assert.Contains("not running", ChatPresentation.EmptyState(false, false));
        Assert.Contains("No model", ChatPresentation.EmptyState(true, false));
        Assert.Contains("Ask anything", ChatPresentation.EmptyState(true, true));
    }

    [Fact]
    public void ToRows_PreservesProvenance()
    {
        var thread = new ChatThread("t1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
        [
            new ChatMessage("user", "hi"),
            new ChatMessage("assistant", "Hello!", "local · router · auto"),
        ]);
        var rows = ChatPresentation.ToRows(thread);
        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].IsUser);
        Assert.False(rows[1].IsUser);
        Assert.Equal("local · router · auto", rows[1].Provenance);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Visible, rows[1].ShowProvenance);
        Assert.Equal(Microsoft.UI.Xaml.Visibility.Collapsed, rows[0].ShowProvenance);
    }
}
