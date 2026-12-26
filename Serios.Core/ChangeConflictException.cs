namespace Serios.Core
{
    /// <summary>
    /// Thrown by DataContext.SubmitChanges when an UPDATE or DELETE affects
    /// zero rows because a concurrency-checked column no longer matches
    /// what was loaded - someone else changed the row (or, for an update,
    /// deleted it) first. Nothing has been saved when it is thrown;
    /// DataContext.ChangeConflicts lists the entities concerned and lets
    /// the conflicts be resolved. Mirrors LINQ-to-SQL's
    /// ChangeConflictException.
    /// </summary>
    public sealed class ChangeConflictException : Exception
    {
        /// <summary>The message of a single conflict, before any hint is added.</summary>
        internal const string StandardMessage = "Row was not found or was changed by another process since it was loaded.";

        /// <summary>Initializes the exception with the standard single-conflict message.</summary>
        public ChangeConflictException()
            : base(StandardMessage)
        {
        }

        /// <summary>Initializes the exception with the given message.</summary>
        /// <param name="message">The message that describes the conflict.</param>
        public ChangeConflictException(string message) : base(message)
        {
        }
    }
}
