namespace Serios.Core
{
    /// <summary>
    /// What DataContext.SubmitChanges does when an UPDATE or DELETE runs into
    /// an optimistic-concurrency conflict. Either way the call ends by
    /// throwing <see cref="ChangeConflictException"/> and nothing is saved;
    /// the mode decides how many conflicts are collected first. Mirrors
    /// LINQ-to-SQL's ConflictMode.
    /// </summary>
    public enum ConflictMode
    {
        /// <summary>Stop at the first conflict. This is the default.</summary>
        FailOnFirstConflict,

        /// <summary>
        /// Attempt every change, so that DataContext.ChangeConflicts lists
        /// all the conflicts rather than just the first.
        /// </summary>
        ContinueOnConflict
    }
}
