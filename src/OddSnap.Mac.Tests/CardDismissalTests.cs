using OddSnap.Mac.UI;
using Xunit;

namespace OddSnap.Mac.Tests;

public sealed class CardDismissalTests
{
    [Theory]
    [InlineData("menu")]
    [InlineData("picker")]
    [InlineData("drag")]
    public void ActiveInteractionOutlivesTheTimerAndThenGetsSevenSeconds(string interaction)
    {
        var clock = new Clock();
        clock.Card.Show(false);
        clock.Advance(6);
        var hold = clock.Card.Hold();
        clock.Card.Hover(false); // Pointer leaves the card into a menu/picker/drag target.
        clock.Advance(100);
        Assert.False(clock.Dismissed);
        hold.Dispose();
        hold.Dispose(); // Completion/cancellation paths may both dispose the scope.
        clock.Advance(6);
        Assert.False(clock.Dismissed);
        clock.Advance(1);
        Assert.True(clock.Dismissed, interaction);
    }

    [Fact]
    public void UploadCompletionDoesNotDismissAHoveredCard()
    {
        var clock = new Clock();
        clock.Card.Show(true);
        clock.Card.Refresh();
        clock.Advance(100);
        Assert.False(clock.Dismissed);
        clock.Card.Hover(false);
        clock.Advance(7);
        Assert.True(clock.Dismissed);
    }

    [Fact]
    public void NestedMenusAndPickerResumeOnlyAfterBothComplete()
    {
        var clock = new Clock();
        clock.Card.Show(false);
        var menu = clock.Card.Hold();
        var picker = clock.Card.Hold();
        menu.Dispose();
        clock.Advance(100);
        Assert.False(clock.Dismissed);
        picker.Dispose();
        clock.Advance(7);
        Assert.True(clock.Dismissed);
    }

    [Fact]
    public void ClosingDuringAnUploadOrPickerCannotRestartTheTimer()
    {
        var clock = new Clock();
        clock.Card.Show(false);
        var picker = clock.Card.Hold();
        clock.Card.Close();
        picker.Dispose();
        clock.Card.Refresh();
        Assert.Null(clock.Deadline);
    }

    [Fact]
    public void BackgroundUploadDoesNotHoldTheCardIndefinitely()
    {
        var clock = new Clock();
        clock.Card.Show(false);
        clock.Advance(7);
        Assert.True(clock.Dismissed);
    }

    private sealed class Clock
    {
        private int _now;
        public int? Deadline;
        public bool Dismissed;
        public CardDismissal Card { get; }
        public Clock() => Card = new(() => Deadline = null, () => Deadline = _now + 7);
        public void Advance(int seconds)
        {
            _now += seconds;
            if (Deadline <= _now && Card.CanDismiss) Dismissed = true;
        }
    }
}
