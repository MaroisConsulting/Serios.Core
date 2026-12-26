namespace Serios.Core
{
    /// <summary>
    /// Thrown by an entity's foreign key property when it is changed while
    /// the navigation property that uses it already holds a loaded or
    /// assigned entity: the two would disagree, so the navigation property
    /// has to be changed instead. Generated entity code throws it, as LINQ to
    /// SQL's generated code throws LINQ to SQL's exception of the same name:
    /// <code>
    /// set
    /// {
    ///     if (_parentRef.HasLoadedOrAssignedValue)
    ///         throw new ForeignKeyReferenceAlreadyHasValueException();
    ///     _parentId = value;
    /// }
    /// </code>
    /// </summary>
    public class ForeignKeyReferenceAlreadyHasValueException : InvalidOperationException
    {
        /// <summary>Initializes the exception with the standard message.</summary>
        public ForeignKeyReferenceAlreadyHasValueException()
            : base("Operation is not valid due to the current state of the object.")
        {
        }

        /// <summary>Initializes the exception with a message.</summary>
        /// <param name="message">The message that describes the error.</param>
        public ForeignKeyReferenceAlreadyHasValueException(string message)
            : base(message)
        {
        }

        /// <summary>Initializes the exception with a message and an inner exception.</summary>
        /// <param name="message">The message that describes the error.</param>
        /// <param name="innerException">The exception that caused this one.</param>
        public ForeignKeyReferenceAlreadyHasValueException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
