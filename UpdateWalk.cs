namespace GitSync;

/// <summary>Where a repository of Update All or Download All is.</summary>
internal enum UpdateStep
{
    /// <summary>Not gone through yet, or left with Back for later.</summary>
    Pending,

    /// <summary>On screen, its files being chosen.</summary>
    Choosing,

    /// <summary>Chosen, its download not started.</summary>
    Waiting,

    Downloading,
    Updated,

    /// <summary>Skipped this time.</summary>
    Ignored,

    /// <summary>Ignored, and kept on the version on disk for good: pinned there.</summary>
    Kept,

    /// <summary>Its files could not be loaded, or its download failed.</summary>
    Failed
}

/// <summary>What going through the list needs to know of a repository.</summary>
internal interface IUpdateItem
{
    UpdateStep Step { get; }

    /// <summary>Its download has started, whatever came of it: running, done or failed.</summary>
    bool Started { get; }

    /// <summary>Taken by "Accept source code updates automatically": the user never stopped at it.</summary>
    bool Auto { get; }
}

/// <summary>
/// Which repository of Update All and Download All comes next, and which one
/// Back returns to, apart from the window so the console tests can reach it.
/// </summary>
internal static class UpdateWalk
{
    /// <summary>
    /// The repository Back returns to, or -1 when there is none and the
    /// button is greyed out: the last one the user stopped at, only when its
    /// download has not started (the user's rule: one that started and failed
    /// is out too, and comes back with the next Update All). The ones taken automatically are
    /// passed over, with no choice made there to fix. None once every
    /// repository has been gone through, as the user asked.
    /// </summary>
    internal static int Previous(IReadOnlyList<IUpdateItem> items, int index)
    {
        if (index >= items.Count)
        {
            return -1;
        }

        for (int i = index - 1; i >= 0; i--)
        {
            if (!items[i].Auto)
            {
                return items[i].Started ? -1 : i;
            }
        }

        return -1;
    }

    /// <summary>The next repository not gone through yet, or the count when there is none: after Back, some ahead already are.</summary>
    internal static int Next(IReadOnlyList<IUpdateItem> items, int index)
    {
        do
        {
            index++;
        }
        while (index < items.Count && items[index].Step != UpdateStep.Pending);

        return index;
    }
}
