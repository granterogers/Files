namespace Files.RightDrag.Spike;

[Flags]
internal enum DropEffect { None = 0, Copy = 1, Move = 2, Link = 4 }

// One request per valid drop. No default effect, no mutation on dismissal,
// and no repeating a command even when the underlying operation fails.
internal sealed class DropChoice
{
    private readonly DropEffect allowed;
    private int closed;

    public DropChoice(DropEffect allowed) => this.allowed = allowed;

    public void Cancel() => Interlocked.Exchange(ref closed, 1);

    public async Task<bool> TryExecuteAsync(DropEffect chosen, Func<DropEffect, Task> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        if (chosen is not (DropEffect.Copy or DropEffect.Move or DropEffect.Link) ||
            (allowed & chosen) != chosen)
            return false;
        if (Interlocked.CompareExchange(ref closed, 1, 0) != 0)
            return false;
        await execute(chosen);
        return true;
    }
}
