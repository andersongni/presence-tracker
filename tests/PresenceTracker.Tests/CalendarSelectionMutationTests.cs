using PresenceTracker.Application;

namespace PresenceTracker.Tests;

public sealed class CalendarSelectionMutationTests
{
    private static DateOnly D(int day) => new(2026, 6, day);

    [Fact]
    public void ShiftClickWithSameAnchorAndDateSelectsSingleDay()
    {
        var selected = new HashSet<DateOnly>();
        DateOnly? anchor = null;
        CalendarSelection.Apply(selected, ref anchor, D(5), control: false, shift: false);

        CalendarSelection.Apply(selected, ref anchor, D(5), control: false, shift: true);

        Assert.Equal([D(5)], selected);
        Assert.Equal(D(5), anchor);
    }

    [Fact]
    public void ControlClickAddFailurePathRemovesOnlyToggledDay()
    {
        var selected = new HashSet<DateOnly> { D(1), D(2), D(3) };
        DateOnly? anchor = D(2);

        CalendarSelection.Apply(selected, ref anchor, D(2), control: true, shift: false);

        Assert.Equal(new[] { D(1), D(3) }, selected.OrderBy(d => d));
        Assert.Equal(D(2), anchor);
    }
}