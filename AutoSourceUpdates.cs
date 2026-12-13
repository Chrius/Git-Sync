namespace GitSync;

/// <summary>
/// Update All's "Accept source code updates automatically" (user's request).
/// Ticked, a repository whose only update is its source code — nothing to
/// choose — is updated without stopping, but only once the user has clicked
/// Update in this window with the box ticked: opening Update All never starts
/// anything on its own, even with the box ticked since an earlier time.
/// Releases always stop, for their files to be chosen. Unticking stops it;
/// ticked again, it waits for the next Update.
/// </summary>
/// <param name="ticked">The box as saved (<see cref="PreferenceStore.AutoAcceptSource"/>): one setting for every repository.</param>
internal sealed class AutoSourceUpdates(bool ticked)
{
    internal bool Ticked { get; private set; } = ticked;

    /// <summary>Update was clicked with the box ticked, in this window.</summary>
    internal bool Started { get; private set; }

    internal void SetTicked(bool ticked)
    {
        Ticked = ticked;

        if (!ticked)
        {
            Started = false;
        }
    }

    /// <summary>The user clicked Update: with the box ticked, the source code updates after it are taken.</summary>
    internal void UpdateClicked()
    {
        if (Ticked)
        {
            Started = true;
        }
    }

    /// <summary>Whether an item is updated without stopping at it.</summary>
    /// <param name="sourceOnly">Its only update is the source code: no files to choose.</param>
    /// <param name="canUpdate">Its Update would work (its site is still there).</param>
    internal bool Takes(bool sourceOnly, bool canUpdate) => Ticked && Started && sourceOnly && canUpdate;
}
