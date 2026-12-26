namespace Serios.Core
{
    /// <summary>
    /// Concrete unit-of-work implementation that wraps a <see cref="DataContext"/>
    /// and coordinates transactions and change persistence.
    /// </summary>
    public class UnitOfWork : IUnitOfWork
    {
        /// <summary>
        /// Gets the <see cref="DataContext"/> managed by this unit of work.
        /// </summary>
        public DataContext DataContext { get; }

        /// <summary>
        /// Initializes a new instance of <see cref="UnitOfWork"/> with the
        /// given <see cref="DataContext"/>.
        /// </summary>
        /// <param name="dc">The data context to wrap.</param>
        public UnitOfWork(DataContext dc)
        {
            DataContext = dc;
        }

        /// <inheritdoc/>
        public void BeginTransaction() => DataContext.BeginTransaction();

        /// <inheritdoc/>
        public void Commit() => DataContext.Commit();

        /// <inheritdoc/>
        /// <remarks>
        /// Begins a transaction, awaits the operation, then calls
        /// <see cref="DataContext.SubmitChanges()"/> and commits. If the operation
        /// throws, the transaction is rolled back and the exception is rethrown.
        /// 
        /// Example:
        ///     await ExecuteInTransactionAsync(async () =>
        ///     {
        ///         // your transactional work here
        ///         DataContext.SomeTable.InsertOnSubmit(newRecord);
        ///         DataContext.SomeTable.DeleteOnSubmit(oldRecord);
        ///     });
        /// 
        /// </remarks>
        public async Task ExecuteInTransactionAsync(Func<Task> operation)
        {
            DataContext.BeginTransaction();
            try
            {
                await operation();
                DataContext.SubmitChanges();
                DataContext.Commit();
            }
            catch
            {
                try { DataContext.Rollback(); }
                catch { /* keep the original exception */ }
                throw;
            }
        }

        /// <inheritdoc/>
        public void Rollback() => DataContext.Rollback();

        /// <inheritdoc/>
        public void SaveChanges() => DataContext.SubmitChanges();
    }
}