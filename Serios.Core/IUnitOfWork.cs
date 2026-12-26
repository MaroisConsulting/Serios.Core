namespace Serios.Core
{
    /// <summary>
    /// Defines a unit-of-work contract for managing database transactions
    /// and persisting changes atomically.
    /// </summary>
    public interface IUnitOfWork
    {
        DataContext DataContext { get; }

        /// <summary>
        /// Begins an explicit database transaction. All subsequent operations
        /// will participate in this transaction until <see cref="Commit"/> or
        /// <see cref="Rollback"/> is called.
        /// </summary>
        void BeginTransaction();

        /// <summary>
        /// Commits the active transaction, persisting all changes to the database.
        /// </summary>
        void Commit();

        /// <summary>
        /// Executes the given asynchronous operation within a transaction,
        /// committing on success and rolling back on failure.
        /// </summary>
        /// <param name="operation">The asynchronous operation to execute.</param>
        Task ExecuteInTransactionAsync(Func<Task> operation);

        /// <summary>
        /// Rolls back the active transaction, discarding all pending changes.
        /// </summary>
        void Rollback();

        /// <summary>
        /// Persists all pending inserts, updates, and deletes to the database.
        /// </summary>
        void SaveChanges();
    }
}