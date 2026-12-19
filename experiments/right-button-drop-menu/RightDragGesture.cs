namespace Files.RightDrag.Spike;

// Pure state for an item-scoped mouse gesture; the WinUI adapter must release
// its pointer capture and suppress RightTapped only after StartDrag is returned.
internal sealed class RightDragGesture
{
    private uint? pointer;
    private double originX, originY;
    private bool started;

    public bool Arm(uint pointerId, double x, double y, bool rightOnly, bool eligible)
    {
        if (pointer.HasValue || !rightOnly || !eligible || !double.IsFinite(x) || !double.IsFinite(y))
            return false;
        pointer = pointerId;
        originX = x;
        originY = y;
        started = false;
        return true;
    }

    public bool TryStartDrag(uint pointerId, double x, double y, bool rightStillDown,
        double dragThresholdX, double dragThresholdY)
    {
        if (pointer != pointerId || started)
            return false;
        if (!rightStillDown)
        {
            Reset();
            return false;
        }
        if (!double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(dragThresholdX) || !double.IsFinite(dragThresholdY) ||
            dragThresholdX <= 0 || dragThresholdY <= 0)
            return false;
        if (Math.Abs(x - originX) < dragThresholdX && Math.Abs(y - originY) < dragThresholdY)
            return false;
        started = true;
        return true;
    }

    // Returns whether the gesture became a drag, rather than a normal right click.
    public bool Release(uint pointerId)
    {
        if (pointer != pointerId)
            return false;
        var wasDrag = started;
        Reset();
        return wasDrag;
    }

    public void Reset()
    {
        pointer = null;
        started = false;
    }
}
