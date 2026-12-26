namespace Serios.Core
{
    /// <summary>
    /// When a column takes part in optimistic-concurrency checking - that is,
    /// when its last-loaded value is added to the WHERE clause of an UPDATE or
    /// DELETE, so the statement only succeeds if nobody else has changed that
    /// column in the meantime. Mirrors LINQ-to-SQL's UpdateCheck.
    /// </summary>
    public enum UpdateCheck
    {
        /// <summary>Always check the column. This is the default.</summary>
        Always,

        /// <summary>Never check the column.</summary>
        Never,

        /// <summary>Check the column only when this entity has changed it.</summary>
        WhenChanged
    }

    /// <summary>
    /// Sets when a column takes part in optimistic-concurrency checking. A
    /// column without this attribute is checked <see cref="Serios.Core.UpdateCheck.Always"/>,
    /// as in LINQ to SQL.
    ///
    /// The setting is ignored on an entity that has a [Timestamp] (version)
    /// property: there, only the key and the version are checked.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class UpdateCheckAttribute : Attribute
    {
        /// <summary>When the column is checked.</summary>
        public UpdateCheck UpdateCheck { get; }

        /// <summary>Initializes the attribute with the given setting.</summary>
        /// <param name="updateCheck">When the column is checked.</param>
        public UpdateCheckAttribute(UpdateCheck updateCheck) => UpdateCheck = updateCheck;
    }
}
