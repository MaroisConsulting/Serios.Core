using System.Data;
using System.Data.Common;
using System.Linq.Expressions;

namespace Serios.Core
{
    /// <summary>
    /// The async side of the context: queries that wait for the database without holding a thread.
    ///
    /// How it works: the SQL is built by the same code as the synchronous methods. The command runs with the
    /// provider's async methods (ExecuteReaderAsync, ExecuteScalarAsync, OpenAsync), every row is read with
    /// ReadAsync into memory, and the same synchronous code that turns rows into entities then runs on the
    /// buffered rows. A provider whose commands have no async methods is run synchronously instead.
    ///
    /// Things to know:
    ///  - A context is not thread-safe: do not start a second operation on it before the first has finished.
    ///  - Related rows that load options (LoadWith, AssociateWith) fetch, and navigation properties that load
    ///    lazily, are still loaded synchronously.
    ///  - To use a TransactionScope across an await, create it with TransactionScopeAsyncFlowOption.Enabled.
    /// </summary>
    public partial class DataContext
    {
        /// <summary>
        /// The async twin of <see cref="UseConnection"/>: opens the connection without blocking, if it is
        /// closed, and starts the lease.
        /// </summary>
        /// <param name="cancellationToken">Cancels opening the connection.</param>
        private async Task<ConnectionLease> UseConnectionAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            // Read before the first await: after one, the ambient transaction is only there if the caller
            // created its TransactionScope with async flow enabled.
            var ambient = System.Transactions.Transaction.Current;

            if (_conn.State == ConnectionState.Closed)
            {
                if (_conn is DbConnection dbConnection)
                    await dbConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                else
                    _conn.Open();

                _autoClose = true;
                _enlistedIn = null;
            }

            return BeginLease(ambient);
        }

        /// <summary>
        /// Runs a command that returns rows and reads all of them into memory, holding the connection only
        /// for as long as that takes.
        /// </summary>
        /// <param name="cmd">The command.</param>
        /// <param name="cancellationToken">Cancels the command.</param>
        private async Task<BufferedDataReader> ExecuteBufferedAsync(IDbCommand cmd, CancellationToken cancellationToken)
        {
            using (await UseConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                LogCommand(cmd);

                if (cmd is DbCommand dbCommand)
                {
                    using var reader = await dbCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    return await BufferedDataReader.LoadAsync(reader, cancellationToken).ConfigureAwait(false);
                }

                using var syncReader = cmd.ExecuteReader();
                return BufferedDataReader.Load(syncReader);
            }
        }

        /// <summary>The async twin of <see cref="ReadQuery{T}"/>.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="query">The translated query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal async Task<List<T>> ReadQueryAsync<T>(QueryCommand query, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            using var cmd = CreateQueryCommand(query);
            var buffered = await ExecuteBufferedAsync(cmd, cancellationToken).ConfigureAwait(false);

            return FinishQuery(ReadQueryRows<T>(buffered, query), query);
        }

        /// <summary>The async twin of <see cref="ExecuteQueryScalar"/>.</summary>
        /// <param name="query">The translated query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal async Task<object?> ExecuteQueryScalarAsync(QueryCommand query, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            using var cmd = CreateQueryCommand(query);
            using (await UseConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                LogCommand(cmd);

                var result = cmd is DbCommand dbCommand
                    ? await dbCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                    : cmd.ExecuteScalar();

                _hasQueried = true;
                return result;
            }
        }

        /// <summary>The async twin of <see cref="ReadEntities{T}"/>.</summary>
        /// <typeparam name="T">The entity type.</typeparam>
        /// <param name="cmd">The command.</param>
        /// <param name="cancellationToken">Cancels the command.</param>
        private async Task<List<T>> ReadEntitiesAsync<T>(IDbCommand cmd, CancellationToken cancellationToken) where T : BaseEntity, new()
        {
            var buffered = await ExecuteBufferedAsync(cmd, cancellationToken).ConfigureAwait(false);
            var entities = MaterializeAll<T>(buffered);

            // Related rows are loaded once the reader is closed.
            ApplyLoadOptions(entities);
            return entities;
        }

        /// <summary>
        /// Finds one entity by its primary key, as <see cref="Find{T}"/> does: a row this context already
        /// tracks is returned without a query, otherwise the row is loaded with one SELECT. Returns null if
        /// there is no such row.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="keyValues">The key value(s), in the order the [Key] properties are declared.</param>
        public Task<T?> FindAsync<T>(params object[] keyValues) where T : BaseEntity, new() =>
            FindAsync<T>(keyValues, CancellationToken.None);

        /// <summary>
        /// Finds one entity by its primary key, as <see cref="Find{T}"/> does, and lets the query be cancelled.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="keyValues">The key value(s), in the order the [Key] properties are declared.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public async Task<T?> FindAsync<T>(object[] keyValues, CancellationToken cancellationToken) where T : BaseEntity, new()
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var cmd = BuildFindCommand<T>(keyValues, out var tracked);
            if (cmd is null)
                return tracked;

            var entities = await ReadEntitiesAsync<T>(cmd, cancellationToken).ConfigureAwait(false);
            return entities.FirstOrDefault();
        }

        /// <summary>
        /// Loads the entities that match a C# condition, as <see cref="Where{T}"/> does, without blocking the thread.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="predicate">The condition each returned row must satisfy.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public Task<List<T>> WhereAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default)
            where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            if (predicate is null) throw new ArgumentNullException(nameof(predicate));

            return GetTable<T>().Where(predicate).ToListAsync(cancellationToken);
        }

        /// <summary>
        /// Runs a SQL query with <c>{0}</c>, <c>{1}</c>, ... placeholders and returns the rows as
        /// <typeparamref name="TResult"/>, as <see cref="ExecuteQuery{TResult}"/> does, without blocking the thread.
        /// </summary>
        /// <typeparam name="TResult">The type each row is turned into.</typeparam>
        /// <param name="query">The SQL query, with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        public Task<List<TResult>> ExecuteQueryAsync<TResult>(string query, params object?[] parameters) =>
            ExecuteQueryAsync<TResult>(query, parameters, CancellationToken.None);

        /// <summary>
        /// Runs a SQL query with <c>{0}</c>, <c>{1}</c>, ... placeholders and returns the rows as
        /// <typeparamref name="TResult"/>, as <see cref="ExecuteQuery{TResult}"/> does, and lets the query be cancelled.
        /// </summary>
        /// <typeparam name="TResult">The type each row is turned into.</typeparam>
        /// <param name="query">The SQL query, with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public async Task<List<TResult>> ExecuteQueryAsync<TResult>(string query, object?[] parameters, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            if (query is null) throw new ArgumentNullException(nameof(query));
            if (parameters is null) throw new ArgumentNullException(nameof(parameters));
            cancellationToken.ThrowIfCancellationRequested();

            using var cmd = CreateCommand();
            cmd.CommandText = FormatPositionalSql(cmd, query, parameters);
            cmd.CommandType = CommandType.Text;

            var buffered = await ExecuteBufferedAsync(cmd, cancellationToken).ConfigureAwait(false);

            var read = ReadAny<TResult>(buffered);
            var rows = read as List<TResult> ?? read.ToList();

            ApplyLoadOptions(rows.OfType<BaseEntity>());
            return rows;
        }
    }
}
