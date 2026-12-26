namespace Serios.Core
{
    /// <summary>
    /// How an entity's in-memory values are reconciled with the values now in
    /// the database, when it is refreshed or a conflict on it is resolved. In
    /// every mode the entity's record of "what the database holds" is brought
    /// up to date, so the next SubmitChanges checks against the current row.
    /// Mirrors LINQ-to-SQL's RefreshMode.
    /// </summary>
    public enum RefreshMode
    {
        /// <summary>
        /// Keep every current value. The next SubmitChanges writes them over
        /// whatever is in the database ("this client wins").
        /// </summary>
        KeepCurrentValues,

        /// <summary>
        /// Keep the values this entity has changed; take the database's value
        /// for everything else (a merge).
        /// </summary>
        KeepChanges,

        /// <summary>
        /// Replace every current value with the database's ("the database
        /// wins"); unsaved changes are discarded.
        /// </summary>
        OverwriteCurrentValues
    }
}
