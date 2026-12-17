namespace Glint.Core;

public enum HudPositionPreference
{
    /// <summary>Below the candidate bar unless the candidate bar sits above the input line.</summary>
    Auto,

    /// <summary>Always prefer above the candidate bar.</summary>
    Above,
}

/// <summary>
/// Pure placement rules for the HUD, in physical screen pixels. Simplified port of
/// HUDGeometryResolver: vertical candidate lists go to the side, horizontal ones go
/// above/below, flipping when the preferred side does not fit the work area.
/// </summary>
public static class HudPlacement
{
    public readonly record struct Result(double X, double Y, bool Flipped);

    public static Result Resolve(
        ScreenRect candidateWindow,
        ScreenRect selectedItem,
        bool candidatesVertical,
        double hudWidth,
        double hudHeight,
        ScreenRect workArea,
        ScreenRect? caret,
        HudPositionPreference preference,
        double gap)
    {
        if (candidatesVertical)
        {
            var y = Clamp(selectedItem.Y + selectedItem.Height / 2 - hudHeight / 2, workArea.Y, workArea.Bottom - hudHeight);
            var right = candidateWindow.Right + gap;
            if (right + hudWidth <= workArea.Right)
            {
                return new Result(right, y, false);
            }
            var left = candidateWindow.X - gap - hudWidth;
            if (left >= workArea.X)
            {
                return new Result(left, y, true);
            }
            // Neither side fits: fall through to the horizontal rules.
        }

        var preferAbove = preference == HudPositionPreference.Above
            || (caret is { } c && candidateWindow.Bottom <= c.Y + 1);
        var x = Clamp(candidateWindow.X, workArea.X, workArea.Right - hudWidth);
        var below = candidateWindow.Bottom + gap;
        var above = candidateWindow.Y - gap - hudHeight;
        var fitsBelow = below + hudHeight <= workArea.Bottom;
        var fitsAbove = above >= workArea.Y;

        if (preferAbove)
        {
            return fitsAbove || !fitsBelow
                ? new Result(x, Math.Max(workArea.Y, above), false)
                : new Result(x, below, true);
        }
        return fitsBelow || !fitsAbove
            ? new Result(x, Math.Min(below, workArea.Bottom - hudHeight), false)
            : new Result(x, above, true);
    }

    private static double Clamp(double value, double min, double max) =>
        max < min ? min : Math.Min(Math.Max(value, min), max);
}
