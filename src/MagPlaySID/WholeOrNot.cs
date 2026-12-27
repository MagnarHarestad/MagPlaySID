using Avalonia;
using Avalonia.Controls;

namespace MagPlaySid;

/// <summary>
/// Something on a line, and a little more after it that is there whole or not at all: where there is not room for
/// both, only the first is shown, and cut short if it must be.
/// </summary>
internal sealed class WholeOrNot : Panel
{
    private readonly Control _first, _more;

    public WholeOrNot(Control first, Control more)
    {
        (_first, _more) = (first, more);
        // Without room it is given none, and must not be drawn outside it.
        _more.ClipToBounds = true;
        Children.AddRange([first, more]);
    }

    protected override Size MeasureOverride(Size room)
    {
        _more.Measure(Size.Infinity);
        _first.Measure(room);
        var (first, more) = (_first.DesiredSize, _more.DesiredSize);
        return new Size(Math.Min(room.Width, first.Width + more.Width), Math.Max(first.Height, more.Height));
    }

    protected override Size ArrangeOverride(Size room)
    {
        double first = Math.Min(_first.DesiredSize.Width, room.Width), more = _more.DesiredSize.Width;
        bool both = first + more <= room.Width + 0.01;
        _first.Arrange(new Rect(0, 0, both ? first : room.Width, room.Height));
        _more.Arrange(new Rect(both ? first : 0, 0, both ? more : 0, both ? room.Height : 0));
        return room;
    }
}
