namespace Serios.Core
{
    /// <summary>
    /// Thrown when an entity is attached to (or tracked by) a DataContext that
    /// already tracks a different object with the same key. A context keeps
    /// exactly one object per row, so the second one is refused rather than
    /// tracked alongside the first. Mirrors LINQ-to-SQL's DuplicateKeyException.
    /// </summary>
    public sealed class DuplicateKeyException : InvalidOperationException
    {
        /// <summary>Initializes the exception for the given duplicate, with the standard message.</summary>
        /// <param name="duplicate">The object that was refused.</param>
        public DuplicateKeyException(object duplicate)
            : this(duplicate, "Cannot add an entity with a key that is already in use.")
        {
        }

        /// <summary>Initializes the exception for the given duplicate, with a message.</summary>
        /// <param name="duplicate">The object that was refused.</param>
        /// <param name="message">The message that describes the error.</param>
        public DuplicateKeyException(object duplicate, string message)
            : base(message)
        {
            Object = duplicate;
        }

        /// <summary>Initializes the exception for the given duplicate, with a message and an inner exception.</summary>
        /// <param name="duplicate">The object that was refused.</param>
        /// <param name="message">The message that describes the error.</param>
        /// <param name="innerException">The exception that caused this one.</param>
        public DuplicateKeyException(object duplicate, string message, Exception innerException)
            : base(message, innerException)
        {
            Object = duplicate;
        }

        /// <summary>Gets the object that was refused because its key is already in use.</summary>
        public object Object { get; }
    }
}
