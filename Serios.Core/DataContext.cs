using Microsoft.Data.SqlClient;
using System.Collections.Concurrent;
using System.Data;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Base class DataContext — manages the connection, change tracking, and
    /// unit-of-work pattern for all mapped entities. Mirrors the LINQ-to-SQL
    /// DataContext design: load entities, mutate them, call SubmitChanges().
    /// Runs on any <see cref="IDbConnection"/>; the connection-string constructor
    /// creates a SQL Server connection for you.
    ///
    /// The connection is opened when an operation needs it and closed again
    /// when the operation ends, as in LINQ to SQL - constructing a context
    /// does not touch the database. It stays open only while a transaction
    /// is in progress, or if you supplied it already open.
    ///
    /// A DataContext is a unit of work: create one, do some loading and
    /// changing, SubmitChanges(), dispose it. It is NOT thread-safe - use one
    /// instance per thread / per request, never share one across threads.
    ///
    /// Each context keeps an identity map: loading the same row twice (by any
    /// route) returns the same object, so there is never more than one
    /// tracked instance of a row. A row that is loaded again does NOT refresh
    /// the object already handed out - use Refresh for that. See <see cref="Find{T}"/>,
    /// <see cref="Where{T}"/> and <see cref="GetTable{T}"/>.
    /// </summary>
    public partial class DataContext : IDisposable
    {
        private readonly IDbConnection _conn;

        /// <summary>
        /// The explicit local transaction every command runs in: the one
        /// <see cref="BeginTransaction"/> started, or one assigned to
        /// <see cref="Transaction"/>. Null when there is none.
        /// </summary>
        private IDbTransaction? _transaction;

        /// <summary>
        /// True if <see cref="_transaction"/> was created by
        /// <see cref="BeginTransaction"/>, so this context disposes it; false
        /// if the caller supplied it through <see cref="Transaction"/>.
        /// </summary>
        private bool _ownsTransaction;

        /// <summary>The transaction SubmitChanges created for itself, while it is running.</summary>
        private IDbTransaction? _autoTransaction;

        private readonly bool _ownsConnection;

        /// <summary>
        /// True while the connection is open because THIS context opened it,
        /// which makes it this context's job to close it again. A connection
        /// that was supplied already open is never closed here.
        /// </summary>
        private bool _autoClose;

        /// <summary>How many operations are using the connection right now (see <see cref="UseConnection"/>).</summary>
        private int _connectionUsers;

        /// <summary>
        /// The ambient System.Transactions transaction the connection was last
        /// enlisted in, so it is enlisted once per transaction rather than
        /// once per command. Null when there is none.
        /// </summary>
        private System.Transactions.Transaction? _enlistedIn;

        // Tracked entities: a list for stable iteration order, a set for O(1)
        // membership, and the identity map (type + key -> the one instance).
        private readonly List<BaseEntity> _tracked = new();
        private readonly HashSet<BaseEntity> _trackedSet = new(ReferenceComparer.Instance);
        private readonly Dictionary<EntityKey, BaseEntity> _identityMap = new();

        private readonly List<BaseEntity> _inserts = new();
        private readonly HashSet<BaseEntity> _insertSet = new(ReferenceComparer.Instance);
        private readonly List<BaseEntity> _deletes = new();
        private readonly HashSet<BaseEntity> _deleteSet = new(ReferenceComparer.Instance);

        /// <summary>
        /// New entities whose pending insert was cancelled with
        /// <see cref="DeleteOnSubmit"/>. They are usually still linked to the
        /// objects they were created with, so without this record
        /// <see cref="SubmitChanges()"/> would find them again by reachability
        /// and insert them after all. An explicit <see cref="InsertOnSubmit"/>
        /// takes an entity back out.
        /// </summary>
        private readonly HashSet<BaseEntity> _cancelledInserts = new(ReferenceComparer.Instance);

        private bool _disposed;

        /// <summary>
        /// Caches the column-name to property lookup done by
        /// <see cref="FindColumnProperty"/>, so mapping a result set does not
        /// re-scan the entity's properties for every column of every row.
        /// </summary>
        private static readonly ConcurrentDictionary<(Type EntityType, string ColumnName), PropertyInfo?> _columnPropertyCache = new();

        /// <summary>
        /// When set, every generated SQL statement (and its parameter values)
        /// is written here immediately before execution - e.g.
        /// <c>dataContext.Log = Console.Out;</c>. Mirrors LINQ-to-SQL's
        /// DataContext.Log. Null (the default) disables logging entirely, with
        /// no overhead beyond the null check itself.
        /// </summary>
        public TextWriter? Log { get; set; }

        /// <summary>
        /// True (the default) to track every entity this context loads so
        /// <see cref="SubmitChanges()"/> can save changes to it and the identity
        /// map can deduplicate it. Set to false for a read-only context - for
        /// example one that runs large reporting queries - and loaded
        /// entities are returned untracked: nothing is remembered, nothing
        /// is saved, and the memory is released as soon as you drop them.
        /// Mirrors LINQ-to-SQL's ObjectTrackingEnabled. Set it before loading:
        /// it cannot be changed once a query has returned results. A context
        /// with tracking off is read-only - registering or saving changes
        /// throws.
        /// </summary>
        /// <exception cref="InvalidOperationException">The value is changed after a query has returned results.</exception>
        public bool ObjectTrackingEnabled
        {
            get => _objectTrackingEnabled;
            set
            {
                ThrowIfDisposed();

                if (_hasQueried && value != _objectTrackingEnabled)
                    throw new InvalidOperationException(
                        "Data context options cannot be modified after results have been returned from a query.");

                _objectTrackingEnabled = value;

                // Nothing can be loaded on demand for an entity that is not tracked.
                if (!value)
                    _deferredLoadingEnabled = false;
            }
        }

        private bool _objectTrackingEnabled = true;

        /// <summary>True once a query has returned results; options are fixed from then on.</summary>
        private bool _hasQueried;

        /// <summary>Throws if object tracking is off, so this context cannot register or save changes.</summary>
        /// <exception cref="InvalidOperationException">ObjectTrackingEnabled is false.</exception>
        private void ThrowIfReadOnly()
        {
            if (!_objectTrackingEnabled)
                throw new InvalidOperationException("Object tracking is not enabled for the current data context instance.");
        }

        /// <summary>
        /// The optimistic-concurrency conflicts found by the last call to
        /// SubmitChanges: one entry per entity whose UPDATE or DELETE affected
        /// no row because the row had been changed (or, for an update,
        /// deleted) since it was loaded. Filled when SubmitChanges throws
        /// <see cref="ChangeConflictException"/>, emptied at the start of the
        /// next call. Examine it, resolve the conflicts with
        /// <see cref="ChangeConflictCollection.ResolveAll(RefreshMode)"/> and
        /// call SubmitChanges again. Mirrors LINQ-to-SQL's
        /// DataContext.ChangeConflicts.
        /// </summary>
        public ChangeConflictCollection ChangeConflicts { get; } = new ChangeConflictCollection();

        /// <summary>
        /// The number of seconds a command may run before it is abandoned
        /// with a timeout error. Mirrors LINQ-to-SQL's DataContext.CommandTimeout.
        /// Until it is set, every command keeps the provider's own default
        /// (30 seconds for SQL Server, or whatever the connection string
        /// says); reading it then returns that default. 0 means no limit.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public int CommandTimeout
        {
            get
            {
                if (_commandTimeout is not null)
                    return _commandTimeout.Value;

                using var probe = _conn.CreateCommand();
                return probe.CommandTimeout;
            }
            set
            {
                if (value < 0)
                    throw new ArgumentOutOfRangeException(nameof(value), "The command timeout cannot be negative.");

                _commandTimeout = value;
            }
        }

        /// <summary>The timeout set through <see cref="CommandTimeout"/>, or null to leave the provider's default.</summary>
        private int? _commandTimeout;

        /// <summary>
        /// The connection this context runs its commands on. Mirrors
        /// LINQ-to-SQL's DataContext.Connection. The context opens and closes
        /// it as needed; if you open it yourself it is left open.
        /// </summary>
        public IDbConnection Connection => _conn;

        /// <summary>
        /// The local transaction this context runs its commands in, or null
        /// if there is none. Mirrors LINQ-to-SQL's DataContext.Transaction.
        ///
        /// Assign a transaction you began on <see cref="Connection"/> to have
        /// every command - queries as well as <see cref="SubmitChanges()"/> -
        /// run inside it. You remain responsible for committing or rolling it
        /// back and for disposing it; assign null when you are done.
        /// <see cref="BeginTransaction"/> is the shorter way to get the same
        /// effect with a transaction the context manages.
        /// </summary>
        /// <exception cref="InvalidOperationException">The transaction belongs to a different connection.</exception>
        public IDbTransaction? Transaction
        {
            get => _transaction;
            set
            {
                ThrowIfDisposed();

                if (value is not null && value.Connection is not null && !ReferenceEquals(value.Connection, _conn))
                    throw new InvalidOperationException(
                        "The transaction does not belong to this DataContext's connection. Begin it on DataContext.Connection.");

                _transaction = value;
                _ownsTransaction = false;

                if (value is null)
                    CloseConnectionIfIdle();
            }
        }

        /// <summary>
        /// Creates a context over a SQL Server connection built from the
        /// supplied connection string. The context owns this connection: it
        /// is disposed when the context is disposed. Nothing is opened here -
        /// the connection is opened by the first operation that needs it, so
        /// a server that cannot be reached is reported then, not now.
        /// </summary>
        /// <param name="connectionString">ADO.NET SQL Server connection string.</param>
        public DataContext(string connectionString)
            : this(new SqlConnection(connectionString), ownsConnection: true)
        {
        }

        /// <summary>
        /// Creates a context over a connection you supply, so any ADO.NET
        /// provider (or a pooled, shared or instrumented connection) can be
        /// used. The connection is not opened here.
        ///
        /// Connection lifetime: if the connection is closed, the context opens
        /// it for each operation and closes it again afterwards (it stays open
        /// for the length of a transaction). If it is already open, the
        /// context uses it as it is and never closes it. By default the caller
        /// keeps ownership - this context never disposes
        /// <paramref name="connection"/>. Pass
        /// <paramref name="ownsConnection"/> = true to have the context
        /// dispose the connection along with itself.
        ///
        /// NOTE: the SQL Serios generates is T-SQL (@parameters, SCOPE_IDENTITY(),
        /// SELECT * FROM function(...)), so a non-SQL-Server provider only works
        /// if it accepts that syntax; override <see cref="GetGeneratedKeySql"/> to
        /// change how a generated key is read back. To run inside a transaction
        /// you began on the connection yourself, assign it to
        /// <see cref="Transaction"/>.
        /// </summary>
        /// <param name="connection">The connection to run commands on.</param>
        /// <param name="ownsConnection">
        /// True if the context should dispose <paramref name="connection"/> when
        /// it is disposed. Defaults to false (caller owns it).
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="connection"/> is null.</exception>
        public DataContext(IDbConnection connection, bool ownsConnection = false)
        {
            _conn = connection ?? throw new ArgumentNullException(nameof(connection));
            _ownsConnection = ownsConnection;
        }

        /// <summary>
        /// Marks the start of an operation that needs the connection, and
        /// returns a token whose disposal marks its end:
        /// <c>using var lease = UseConnection();</c>. This is the one place
        /// the connection is opened.
        ///
        /// A closed connection is opened, and remembered as this context's to
        /// close. If there is an ambient System.Transactions transaction (a
        /// TransactionScope) and no explicit local transaction, the connection
        /// is enlisted in it - once per ambient transaction - so the commands
        /// that follow take part in it. When the last operation ends, the
        /// connection is closed again unless something still needs it (see
        /// <see cref="CloseConnectionIfIdle"/>).
        /// </summary>
        private ConnectionLease UseConnection()
        {
            ThrowIfDisposed();

            var ambient = System.Transactions.Transaction.Current;

            if (_conn.State == ConnectionState.Closed)
            {
                _conn.Open();
                _autoClose = true;
                _enlistedIn = null;
            }

            return BeginLease(ambient);
        }

        /// <summary>
        /// The part of <see cref="UseConnection"/> that follows opening the
        /// connection, shared with its async twin: enlists the connection in
        /// the ambient transaction, if there is one, and counts the operation.
        /// </summary>
        /// <param name="ambient">
        /// The ambient transaction, read before the connection was opened (an
        /// async operation reads it before its first await, which is the one
        /// place it is certain to be the caller's).
        /// </param>
        private ConnectionLease BeginLease(System.Transactions.Transaction? ambient)
        {
            if (ambient is null)
            {
                _enlistedIn = null;
            }
            else if (_transaction is null && ambient != _enlistedIn)
            {
                // A connection opened inside the scope has usually enlisted
                // itself already; enlisting again in the same transaction is
                // harmless, and this also covers a connection that was open
                // before the scope began.
                if (_conn is System.Data.Common.DbConnection dbConnection)
                    dbConnection.EnlistTransaction(ambient);

                _enlistedIn = ambient;
            }

            _connectionUsers++;
            return new ConnectionLease(this);
        }

        /// <summary>Marks the end of an operation started with <see cref="UseConnection"/>.</summary>
        private void ReleaseConnection()
        {
            if (_connectionUsers > 0)
                _connectionUsers--;

            CloseConnectionIfIdle();
        }

        /// <summary>
        /// Closes the connection if this context opened it and nothing needs
        /// it any more: no operation is using it, no local transaction is
        /// open on it, and there is no ambient transaction (a connection that
        /// is enlisted in one has to stay open until that transaction is
        /// over, or the work would be promoted to a distributed transaction -
        /// it is closed by the next operation that runs outside the scope, or
        /// when the context is disposed).
        /// </summary>
        private void CloseConnectionIfIdle()
        {
            if (_disposed || !_autoClose || _connectionUsers > 0) return;
            if (_transaction is not null || _autoTransaction is not null) return;
            if (System.Transactions.Transaction.Current is not null) return;

            if (_conn.State != ConnectionState.Closed)
                _conn.Close();

            _autoClose = false;
            _enlistedIn = null;
        }

        /// <summary>
        /// The token <see cref="UseConnection"/> hands out. Disposing it tells
        /// the context the operation is over.
        /// </summary>
        private readonly struct ConnectionLease : IDisposable
        {
            private readonly DataContext _context;

            /// <summary>Creates the token for one operation on the given context.</summary>
            /// <param name="context">The context whose connection is in use.</param>
            internal ConnectionLease(DataContext context) => _context = context;

            /// <summary>Ends the operation.</summary>
            public void Dispose() => _context.ReleaseConnection();
        }

        /// <summary>
        /// The SQL that returns the key the database just generated for the
        /// INSERT that precedes it in the same command. The default is SQL
        /// Server's <c>SELECT CAST(SCOPE_IDENTITY() AS BIGINT)</c>. Override in
        /// a derived context to run on another database, for example
        /// <c>SELECT last_insert_rowid()</c> for SQLite.
        /// </summary>
        protected virtual string GetGeneratedKeySql() => "SELECT CAST(SCOPE_IDENTITY() AS BIGINT)";

        /// <summary>
        /// Writes the given command's SQL text and parameter values to
        /// <see cref="Log"/>, if one is set. Called immediately before every
        /// actual database round trip.
        /// </summary>
        private void LogCommand(IDbCommand cmd)
        {
            if (Log is null) return;

            Log.WriteLine(cmd.CommandText);
            foreach (IDataParameter p in cmd.Parameters)
                Log.WriteLine(FormatLogParameter(p));
            Log.WriteLine("-- Context: " + LogContextName + " Model: AttributedMetaModel Build: " + LogBuild);
            Log.WriteLine();
        }

        /// <summary>The provider name written on the "-- Context:" line of the log.</summary>
        private const string LogContextName = "Serios.Core";

        /// <summary>The library version written on the "-- Context:" line of the log.</summary>
        private static readonly string LogBuild =
            typeof(DataContext).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

        /// <summary>
        /// One parameter's line in the log, in LINQ to SQL's format:
        /// <c>-- @p0: Input NVarChar (Size = 4000; Prec = 0; Scale = 0) [value]</c>.
        /// </summary>
        /// <param name="p">The parameter.</param>
        private static string FormatLogParameter(IDataParameter p)
        {
            var type = p is SqlParameter sql ? sql.SqlDbType.ToString() : p.DbType.ToString();
            var data = p as IDbDataParameter;

            string value = p.Value is null || p.Value is DBNull
                ? "Null"
                : p.Value is byte[] bytes
                    ? "Binary(" + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes)"
                    : Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";

            return "-- " + p.ParameterName + ": " + p.Direction + " " + type +
                   " (Size = " + (data?.Size ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                   "; Prec = " + (data?.Precision ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                   "; Scale = " + (data?.Scale ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                   ") [" + value + "]";
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(DataContext));
        }

        /// <summary>
        /// Resolves the SQL table name to use for the given entity type - from
        /// [Table(Name, Schema = ...)] if the class has it, otherwise the bare
        /// class name (so entities without [Table] keep working against
        /// dbo-schema tables).
        /// </summary>
        private static string GetTableName(Type entityType) =>
            EntityMetadata.For(entityType).TableName;

        // ------------------------------------------------------------------------------
        // Reading
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Returns the table of <typeparamref name="T"/> as a queryable
        /// <see cref="EntityTable{T}"/>, as LINQ to SQL's GetTable does.
        /// Nothing runs until the query is enumerated (or a terminal operator
        /// such as Count or First is called): then the whole query - Where,
        /// OrderBy, Skip/Take, Select, joins - is translated to one SELECT,
        /// so filtering and paging happen in the database. Each enumeration
        /// runs the query again.
        ///
        /// Rows already tracked by this context come back as the existing
        /// instances (see <see cref="Find{T}"/>).
        /// </summary>
        /// <typeparam name="T">The entity type.</typeparam>
        public EntityTable<T> GetTable<T>() where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            // One table object per type, as in LINQ to SQL.
            if (!_tables.TryGetValue(typeof(T), out var table))
            {
                table = new EntityTable<T>(this);
                _tables[typeof(T)] = table;
            }

            return (EntityTable<T>)table;
        }

        /// <summary>The table object of each entity type asked for so far, by type.</summary>
        private readonly Dictionary<Type, ITable> _tables = new();

        /// <summary>
        /// Finds one entity by its primary key. If this context already tracks
        /// that row, the tracked instance is returned WITHOUT a database
        /// round trip; otherwise the row is loaded with a single
        /// <c>SELECT ... WHERE key = @key</c>. Returns null if there is no such
        /// row. Generated navigation properties should use this for the "one"
        /// side of a relationship instead of loading the whole parent table.
        ///
        /// For a composite key, pass the values in the order the [Key]
        /// properties are declared on the class.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="keyValues">The key value(s).</param>
        /// <exception cref="InvalidOperationException">The entity has no [Key] property.</exception>
        /// <exception cref="ArgumentException">The wrong number of key values was given.</exception>
        public T? Find<T>(params object[] keyValues) where T : BaseEntity, new()
        {
            using var cmd = BuildFindCommand<T>(keyValues, out var tracked);

            return cmd is null ? tracked : ReadEntities<T>(cmd).FirstOrDefault();
        }

        /// <summary>
        /// The checks and the lookup in the identity map that <see cref="Find{T}"/>
        /// and <see cref="FindAsync{T}(object[], CancellationToken)"/> share, and the SELECT
        /// they run when the row is not tracked. Returns null, with the
        /// tracked entity (or null) in <paramref name="tracked"/>, when no
        /// query is needed. The caller disposes the command.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="keyValues">The key value(s).</param>
        /// <param name="tracked">The entity this context already tracks under the key, if any.</param>
        private IDbCommand? BuildFindCommand<T>(object[] keyValues, out T? tracked) where T : BaseEntity, new()
        {
            ThrowIfDisposed();
            tracked = null;

            var meta = EntityMetadata.For(typeof(T));
            var keyProps = meta.EffectiveKeyProperties;

            if (keyProps.Count == 0)
                throw new InvalidOperationException($"{typeof(T).Name} has no [Key] property, so it cannot be found by key.");

            if (keyValues is null || keyValues.Length != keyProps.Count)
                throw new ArgumentException(
                    $"{typeof(T).Name} has {keyProps.Count} key column(s) but {keyValues?.Length ?? 0} value(s) were given.",
                    nameof(keyValues));

            var converted = new object?[keyProps.Count];
            for (int i = 0; i < converted.Length; i++)
                converted[i] = ValueConverter.ConvertValue(keyValues[i], keyProps[i].PropertyType);

            if (ObjectTrackingEnabled && _identityMap.TryGetValue(new EntityKey(meta.IdentityType, converted), out var existing))
            {
                tracked = existing as T;     // null if the row was loaded as another type of the hierarchy
                return null;
            }

            var cmd = CreateCommand();
            try
            {
                var clauses = new List<string>();
                for (int i = 0; i < keyProps.Count; i++)
                {
                    var paramName = $"@key_{keyProps[i].Name}";
                    clauses.Add($"{meta.Column(keyProps[i])} = {paramName}");
                    AddParameter(cmd, paramName, converted[i]);
                }

                var filter = InheritanceFilter(meta, cmd);
                if (filter is not null)
                    clauses.Add(filter);

                cmd.CommandText = $"SELECT * FROM {meta.TableName} WHERE {string.Join(" AND ", clauses)}";
                cmd.CommandType = CommandType.Text;

                return cmd;
            }
            catch
            {
                cmd.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Loads the entities that match a C# condition, filtering in the
        /// DATABASE: <c>dc.Where&lt;Customer&gt;(c =&gt; c.Region == region &amp;&amp; c.Active)</c>
        /// runs <c>SELECT * FROM Customer WHERE (Region = @p0 AND Active = 1)</c>.
        /// Anything the condition reads from outside the entity (a local
        /// variable, a field, a method call) is evaluated once and sent as a
        /// parameter, so values are never concatenated into the SQL.
        ///
        /// It is the same as <c>GetTable&lt;T&gt;().Where(predicate).ToList()</c>,
        /// so the condition can use everything a LINQ query can: columns,
        /// navigation properties (joins and subqueries), arithmetic, and
        /// common string, date and Math functions. Anything else throws
        /// <see cref="NotSupportedException"/> - use <see cref="Query{T}"/> for
        /// those. String comparisons use the database collation.
        ///
        /// Rows already tracked by this context come back as the existing
        /// instances. Generated "many"-side navigation properties should use
        /// this instead of loading the whole child table.
        /// </summary>
        /// <typeparam name="T">Entity type.</typeparam>
        /// <param name="predicate">The condition each returned row must satisfy.</param>
        public List<T> Where<T>(Expression<Func<T, bool>> predicate) where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            if (predicate is null) throw new ArgumentNullException(nameof(predicate));

            // The same translation as GetTable<T>().Where(predicate).
            return GetTable<T>().Where(predicate).ToList();
        }

        /// <summary>
        /// Executes a stored procedure and returns its result set as tracked
        /// entities, together with the procedure's RETURN value. Pass an
        /// <see cref="OutputParameter{T}"/> in <paramref name="parameters"/>
        /// for each OUTPUT parameter; its Value is set once the call has run.
        /// Mirrors a LINQ to SQL procedure method returning ISingleResult&lt;T&gt;.
        /// </summary>
        /// <typeparam name="T">Entity type to map the result set to.</typeparam>
        /// <param name="sprocName">Name of the stored procedure to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public ISingleResult<T> ExecuteSproc<T>(string sprocName, object? parameters = null)
            where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            using var cmd = CreateCommand();
            cmd.CommandText = sprocName;
            cmd.CommandType = CommandType.StoredProcedure;

            var outputs = parameters is null ? NoOutputs() : AddParameters(cmd, parameters);
            var returnValue = AddReturnValueParameter(cmd);

            var rows = ReadEntities<T>(cmd);

            // Output and return values are only available once the rows have been read.
            ReadOutputParameters(outputs);
            return new SingleResult<T>(rows, ReturnValueOf(returnValue));
        }

        /// <summary>
        /// Executes a stored procedure that returns several result sets, and
        /// returns them to be read in order with
        /// <see cref="IMultipleResults.GetResult{TElement}"/>, together with
        /// the procedure's RETURN value. OUTPUT parameters work as for
        /// <see cref="ExecuteSproc{T}"/>. Mirrors a LINQ to SQL procedure
        /// method returning IMultipleResults.
        ///
        /// Every result set is read into memory before this returns, so the
        /// connection is not held while you work through them.
        /// </summary>
        /// <param name="sprocName">Name of the stored procedure to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public IMultipleResults ExecuteSprocMultiple(string sprocName, object? parameters = null)
        {
            ThrowIfDisposed();

            using var cmd = CreateCommand();
            cmd.CommandText = sprocName;
            cmd.CommandType = CommandType.StoredProcedure;

            var outputs = parameters is null ? NoOutputs() : AddParameters(cmd, parameters);
            var returnValue = AddReturnValueParameter(cmd);

            var resultSets = new List<DataTable>();
            using (UseConnection())
            {
                LogCommand(cmd);

                using var reader = cmd.ExecuteReader();

                // DataTable.Load reads one result set and moves the reader on to
                // the next; the reader is closed after the last one.
                do
                {
                    var table = new DataTable();
                    table.Load(reader);
                    resultSets.Add(table);
                }
                while (!reader.IsClosed);
            }

            ReadOutputParameters(outputs);
            return new MultipleResults(this, resultSets, ReturnValueOf(returnValue));
        }

        /// <summary>
        /// Turns one buffered result set into <typeparamref name="TElement"/>
        /// objects, as <see cref="ExecuteQuery{TResult}"/> would. Used by
        /// <see cref="IMultipleResults.GetResult{TElement}"/>.
        /// </summary>
        /// <typeparam name="TElement">The type each row becomes.</typeparam>
        /// <param name="resultSet">The result set.</param>
        internal IEnumerable<TElement> ReadResultSet<TElement>(DataTable resultSet)
        {
            ThrowIfDisposed();

            IEnumerable<TElement> rows;
            using (var reader = resultSet.CreateDataReader())
                rows = ReadAny<TElement>(reader);

            ApplyLoadOptions(rows.OfType<BaseEntity>());
            return rows;
        }

        /// <summary>
        /// Executes a table-valued function and returns the result set as a tracked
        /// collection of <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">Entity type to map the result set to.</typeparam>
        /// <param name="functionName">Name of the table-valued function to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public IEnumerable<T> ExecuteFunction<T>(string functionName, object? parameters = null)
            where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            var paramNames = parameters is null
                ? ""
                : string.Join(", ", parameters.GetType().GetProperties().Select(p => $"@{p.Name}"));

            using var cmd = CreateCommand();
            cmd.CommandText = $"SELECT * FROM {functionName}({paramNames})";
            cmd.CommandType = CommandType.Text;

            if (parameters is not null)
                AddParameters(cmd, parameters);

            return ReadEntities<T>(cmd);
        }

        /// <summary>
        /// Executes a scalar function and returns a single value of <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">The scalar return type (e.g. <see langword="int"/>, <see langword="string"/>).</typeparam>
        /// <param name="functionName">Name of the scalar function to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public T ExecuteScalarFunction<T>(string functionName, object? parameters = null)
        {
            ThrowIfDisposed();

            var paramNames = parameters is null
                ? ""
                : string.Join(", ", parameters.GetType().GetProperties().Select(p => $"@{p.Name}"));

            using var cmd = CreateCommand();
            cmd.CommandText = $"SELECT {functionName}({paramNames})";
            cmd.CommandType = CommandType.Text;

            if (parameters is not null)
                AddParameters(cmd, parameters);

            using var lease = UseConnection();

            LogCommand(cmd);
            return ConvertScalar<T>(cmd.ExecuteScalar());
        }

        /// <summary>
        /// Executes a raw SQL query and returns the result set as a tracked
        /// collection of <typeparamref name="T"/>.
        /// </summary>
        /// <typeparam name="T">Entity type to map the result set to.</typeparam>
        /// <param name="sql">Raw SQL SELECT statement.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public IEnumerable<T> Query<T>(string sql, object? parameters = null)
            where T : BaseEntity, new()
        {
            ThrowIfDisposed();

            using var cmd = CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandType = CommandType.Text;

            var outputs = parameters is null ? NoOutputs() : AddParameters(cmd, parameters);

            var rows = ReadEntities<T>(cmd);
            ReadOutputParameters(outputs);
            return rows;
        }

        /// <summary>
        /// Executes a scalar SQL statement and returns a single value of
        /// <typeparamref name="T"/>. Returns <see langword="default"/> if the
        /// result is <see cref="DBNull"/> or <see langword="null"/>.
        /// </summary>
        /// <typeparam name="T">The expected return type.</typeparam>
        /// <param name="sql">Raw SQL statement to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        public T ExecuteScalar<T>(string sql, object? parameters = null)
        {
            ThrowIfDisposed();

            using var cmd = CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandType = CommandType.Text;

            var outputs = parameters is null ? NoOutputs() : AddParameters(cmd, parameters);

            object? result;
            using (UseConnection())
            {
                LogCommand(cmd);
                result = cmd.ExecuteScalar();
            }

            ReadOutputParameters(outputs);
            return ConvertScalar<T>(result);
        }

        /// <summary>
        /// Executes a SQL command - an UPDATE, a DELETE, DDL, anything that
        /// returns no rows - and returns the number of rows it affected.
        /// Mirrors LINQ-to-SQL's DataContext.ExecuteCommand: the command uses
        /// composite-format placeholders, <c>{0}</c>, <c>{1}</c>, ..., for the
        /// parameters, each of which is sent as a real SQL parameter (a null
        /// is written as NULL). The command runs in the current transaction
        /// if there is one.
        /// <code>
        /// dc.ExecuteCommand("UPDATE Customer SET Region = {0} WHERE Region = {1}", "North", "N");
        /// </code>
        /// Tracked entities are not updated to match; Refresh them if needed.
        /// </summary>
        /// <param name="command">The SQL command, with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        /// <returns>The number of rows affected.</returns>
        public int ExecuteCommand(string command, params object?[] parameters)
        {
            ThrowIfDisposed();
            if (command is null) throw new ArgumentNullException(nameof(command));
            if (parameters is null) throw new ArgumentNullException(nameof(parameters));

            using var cmd = CreateCommand();
            cmd.CommandText = FormatPositionalSql(cmd, command, parameters);
            cmd.CommandType = CommandType.Text;

            using var lease = UseConnection();

            LogCommand(cmd);
            return cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Executes a SQL query with LINQ-to-SQL's composite-format
        /// placeholders, <c>{0}</c>, <c>{1}</c>, ..., for the parameters, and
        /// returns the rows as <typeparamref name="TResult"/>. Mirrors
        /// LINQ-to-SQL's DataContext.ExecuteQuery:
        ///
        ///  - for an entity type, the rows become TRACKED entities, exactly as
        ///    from <see cref="Query{T}"/>;
        ///  - for a scalar type (int, string, DateTime, ...), the first column
        ///    of each row is returned;
        ///  - for any other class or struct with a public parameterless
        ///    constructor, a new instance is made per row and each column is
        ///    written to the public settable property of the same name
        ///    (ignoring case). These are plain objects: nothing is tracked.
        /// </summary>
        /// <typeparam name="TResult">The type each row is turned into.</typeparam>
        /// <param name="query">The SQL query, with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        /// <exception cref="InvalidOperationException">
        /// A NULL arrives in a non-nullable value-type member, or
        /// <typeparamref name="TResult"/> has no public parameterless constructor.
        /// </exception>
        public IEnumerable<TResult> ExecuteQuery<TResult>(string query, params object?[] parameters)
        {
            ThrowIfDisposed();
            if (query is null) throw new ArgumentNullException(nameof(query));
            if (parameters is null) throw new ArgumentNullException(nameof(parameters));

            using var cmd = CreateCommand();
            cmd.CommandText = FormatPositionalSql(cmd, query, parameters);
            cmd.CommandType = CommandType.Text;

            IEnumerable<TResult> rows;
            using (UseConnection())
            {
                LogCommand(cmd);
                using var reader = cmd.ExecuteReader();

                rows = ReadAny<TResult>(reader);
            }

            ApplyLoadOptions(rows.OfType<BaseEntity>());
            return rows;
        }

        /// <summary>The MaterializeAll&lt;T&gt; method, for calling it with a type known only at run time.</summary>
        private static readonly MethodInfo MaterializeAllMethod =
            typeof(DataContext).GetMethod(nameof(MaterializeAll), BindingFlags.NonPublic | BindingFlags.Instance)!;

        /// <summary>
        /// Reads the reader's current result set as <typeparamref name="TResult"/>:
        /// tracked entities for an entity type (through MaterializeAll,
        /// called by reflection because <typeparamref name="TResult"/> is not
        /// constrained to BaseEntity), otherwise plain objects or a scalar
        /// column (see <see cref="ProjectAll{TResult}"/>). An exception thrown
        /// inside is rethrown as it is, not wrapped.
        /// </summary>
        /// <typeparam name="TResult">The type each row becomes.</typeparam>
        /// <param name="reader">The reader, before its first row.</param>
        private IEnumerable<TResult> ReadAny<TResult>(IDataReader reader)
        {
            if (!typeof(BaseEntity).IsAssignableFrom(typeof(TResult)))
                return ProjectAll<TResult>(reader);

            MethodInfo method;
            try
            {
                method = MaterializeAllMethod.MakeGenericMethod(typeof(TResult));
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(
                    $"{typeof(TResult).Name} must be a non-abstract entity with a public parameterless constructor to be loaded.");
            }

            try
            {
                return (IEnumerable<TResult>)method.Invoke(this, new object[] { reader })!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Reads rows into plain, untracked objects: a scalar type takes each
        /// row's first column; any other type is created with its public
        /// parameterless constructor and each column is written to the public
        /// settable property of the same name, ignoring case ('.', ' ' and
        /// '-' in a column name count as '_'). Columns without a property are
        /// ignored. NULL follows the same rule as for entities: null for a
        /// reference or Nullable&lt;T&gt; member, an exception for any other
        /// value type.
        /// </summary>
        /// <typeparam name="TResult">The type each row becomes.</typeparam>
        /// <param name="reader">The reader, before its first row.</param>
        private List<TResult> ProjectAll<TResult>(IDataReader reader)
        {
            var type = typeof(TResult);
            var results = new List<TResult>();

            if (EntityMapping.IsScalarType(type))
            {
                while (reader.Read())
                {
                    if (reader.IsDBNull(0))
                    {
                        if (!CanHoldNull(type))
                            throw new InvalidOperationException(
                                $"Column '{reader.GetName(0)}' is NULL, which cannot be returned as {type.Name}. Use {type.Name}? instead.");

                        results.Add(default!);
                        continue;
                    }

                    results.Add((TResult)ValueConverter.ConvertValue(reader.GetValue(0), type)!);
                }

                _hasQueried = true;
                return results;
            }

            if (!type.IsValueType && type.GetConstructor(Type.EmptyTypes) is null)
                throw new InvalidOperationException(
                    $"{type.Name} must have a public parameterless constructor to be returned by ExecuteQuery.");

            var members = new PropertyInfo?[reader.FieldCount];
            for (int i = 0; i < members.Length; i++)
                members[i] = FindProjectionProperty(type, reader.GetName(i));

            while (reader.Read())
            {
                var item = Activator.CreateInstance(type)!;

                for (int i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    if (member is null) continue;

                    if (reader.IsDBNull(i))
                    {
                        if (!CanHoldNull(member.PropertyType))
                            throw new InvalidOperationException(
                                $"Column '{reader.GetName(i)}' is NULL, but {type.Name}.{member.Name} is of type " +
                                $"{member.PropertyType.Name}, a non-nullable value type.");

                        member.SetValue(item, null);
                        continue;
                    }

                    ValueConverter.Assign(item, member, reader.GetValue(i));
                }

                results.Add((TResult)item);
            }

            _hasQueried = true;
            return results;
        }

        /// <summary>
        /// Finds the public settable property of a non-entity result type that
        /// a column fills: the same name ignoring case (the exact-case match
        /// preferred), after '.', ' ' and '-' in the column name become '_'.
        /// </summary>
        /// <param name="type">The result type.</param>
        /// <param name="columnName">The result-set column name.</param>
        private static PropertyInfo? FindProjectionProperty(Type type, string columnName)
        {
            var name = SanitizeColumnName(columnName);

            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                       .Where(p => p.CanWrite && p.GetIndexParameters().Length == 0 &&
                                   string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                       .OrderByDescending(p => string.Equals(p.Name, name, StringComparison.Ordinal))
                       .FirstOrDefault();
        }

        /// <summary>
        /// Turns LINQ-to-SQL-style positional SQL into parameterized SQL:
        /// each value becomes a parameter named @p0, @p1, ... on the command
        /// and takes the place of its {n} placeholder; a null value is written
        /// as NULL instead. Text without any values is returned unchanged.
        /// </summary>
        /// <param name="cmd">The command the parameters are added to.</param>
        /// <param name="sql">The SQL with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        private static string FormatPositionalSql(IDbCommand cmd, string sql, object?[] parameters)
        {
            if (parameters.Length == 0)
                return sql;

            var placeholders = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                if (parameters[i] is null)
                {
                    placeholders[i] = "NULL";
                    continue;
                }

                var name = "@p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                AddParameter(cmd, name, parameters[i]);
                placeholders[i] = name;
            }

            return string.Format(System.Globalization.CultureInfo.InvariantCulture, sql, placeholders);
        }

        /// <summary>
        /// Executes a stored procedure that returns no result set, and returns
        /// its RETURN value (0 if it returns none). OUTPUT parameters work as
        /// for <see cref="ExecuteSproc{T}"/>. For a SQL command rather than a
        /// procedure, use <see cref="ExecuteCommand"/>.
        /// </summary>
        /// <param name="sprocName">Name of the stored procedure to execute.</param>
        /// <param name="parameters">Anonymous object whose properties are mapped to SQL parameters.</param>
        /// <returns>The procedure's RETURN value.</returns>
        public int ExecuteNonQuery(string sprocName, object? parameters = null)
        {
            ThrowIfDisposed();

            using var cmd = CreateCommand();
            cmd.CommandText = sprocName;
            cmd.CommandType = CommandType.StoredProcedure;

            var outputs = parameters is null ? NoOutputs() : AddParameters(cmd, parameters);
            var returnValue = AddReturnValueParameter(cmd);

            using (UseConnection())
            {
                LogCommand(cmd);
                cmd.ExecuteNonQuery();
            }

            ReadOutputParameters(outputs);
            return ReturnValueOf(returnValue) is { } value ? (int)ValueConverter.ConvertValue(value, typeof(int))! : 0;
        }

        /// <summary>
        /// Adds the parameter that receives a stored procedure's RETURN value.
        /// </summary>
        /// <param name="cmd">The stored-procedure command.</param>
        private static IDataParameter AddReturnValueParameter(IDbCommand cmd)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@RETURN_VALUE";
            p.DbType = DbType.Int32;
            p.Direction = ParameterDirection.ReturnValue;
            cmd.Parameters.Add(p);
            return p;
        }

        /// <summary>The value a RETURN-value parameter received, or null if none.</summary>
        /// <param name="parameter">The parameter added by <see cref="AddReturnValueParameter"/>.</param>
        private static object? ReturnValueOf(IDataParameter parameter) =>
            parameter.Value is null || parameter.Value is DBNull ? null : parameter.Value;

        private static T ConvertScalar<T>(object? result)
        {
            if (result is null || result is DBNull)
                return default!;

            return (T)ValueConverter.ConvertValue(result, typeof(T))!;
        }

        /// <summary>
        /// Runs a command that returns entity rows and materialises them -
        /// the single place every query path (GetTable, Find, Where, Query,
        /// stored procedures, functions) goes through.
        /// </summary>
        private List<T> ReadEntities<T>(IDbCommand cmd) where T : BaseEntity, new()
        {
            List<T> entities;
            using (UseConnection())
            {
                LogCommand(cmd);
                using var reader = cmd.ExecuteReader();

                entities = MaterializeAll<T>(reader);
            }

            // Related rows are loaded once the reader is closed.
            ApplyLoadOptions(entities);
            return entities;
        }

        /// <summary>
        /// Materialises every row of the reader's current result set as
        /// <typeparamref name="T"/> (see <see cref="Materialize{T}"/>).
        /// </summary>
        /// <typeparam name="T">The entity type asked for.</typeparam>
        /// <param name="reader">The reader, before its first row.</param>
        private List<T> MaterializeAll<T>(IDataReader reader) where T : BaseEntity, new()
        {
            var results = new List<T>();

            var meta = EntityMetadata.For(typeof(T));
            var columnProps = ResolveColumnProperties(reader, typeof(T));
            var keyOrdinals = ObjectTrackingEnabled ? ResolveKeyOrdinals(columnProps, meta) : null;

            var rowTypes = new RowTypeResolver(reader, meta);

            while (reader.Read())
                results.Add(Materialize<T>(reader, columnProps, keyOrdinals, meta, rowTypes));

            _hasQueried = true;
            return results;
        }

        /// <summary>
        /// For a single-table inheritance hierarchy, works out which class each
        /// row is - from its discriminator column - and which property each
        /// column maps to on that class (worked out once per class). For any
        /// other entity type every row is simply the type asked for.
        /// </summary>
        private sealed class RowTypeResolver
        {
            private readonly InheritanceInfo? _inheritance;
            private readonly int _discriminatorOrdinal = -1;
            private readonly Dictionary<Type, PropertyInfo?[]> _columnProps = new();
            private readonly IDataRecord _record;
            private readonly int _start;
            private readonly int _end;

            /// <summary>Finds the discriminator column, if the type has one.</summary>
            /// <param name="record">The result set being read.</param>
            /// <param name="meta">The metadata of the type asked for.</param>
            internal RowTypeResolver(IDataRecord record, EntityMetadata meta)
                : this(record, meta, 0, record.FieldCount)
            {
            }

            /// <summary>
            /// Finds the discriminator column, if the type has one, among the
            /// columns [<paramref name="start"/>, <paramref name="end"/>) - one
            /// entity's block of a joined result set.
            /// </summary>
            /// <param name="record">The result set being read.</param>
            /// <param name="meta">The metadata of the type asked for.</param>
            /// <param name="start">The first column of the block.</param>
            /// <param name="end">One past the last column of the block.</param>
            internal RowTypeResolver(IDataRecord record, EntityMetadata meta, int start, int end)
            {
                _record = record;
                _start = start;
                _end = end;
                _inheritance = meta.Inheritance;

                if (_inheritance is null)
                    return;

                var column = EntityMapping.GetColumnName(_inheritance.DiscriminatorProperty);
                for (int i = start; i < end; i++)
                {
                    if (string.Equals(record.GetName(i), column, StringComparison.OrdinalIgnoreCase))
                    {
                        _discriminatorOrdinal = i;
                        break;
                    }
                }
            }

            /// <summary>
            /// The class the current row is to be loaded as. Without a
            /// discriminator column in the result set, it is the type asked for.
            /// </summary>
            /// <param name="requested">The type asked for.</param>
            internal Type TypeOfRow(Type requested)
            {
                if (_inheritance is null || _discriminatorOrdinal < 0)
                    return requested;

                var type = _inheritance.TypeForCode(_record.IsDBNull(_discriminatorOrdinal) ? null : _record.GetValue(_discriminatorOrdinal));

                if (!requested.IsAssignableFrom(type))
                    throw new InvalidOperationException(
                        $"A row's discriminator value maps it to {type.Name}, which is not a {requested.Name}.");

                return type;
            }

            /// <summary>The property each column maps to on the given class.</summary>
            /// <param name="type">The class a row is loaded as.</param>
            internal PropertyInfo?[] ColumnPropsFor(Type type)
            {
                if (!_columnProps.TryGetValue(type, out var props))
                {
                    props = ResolveColumnPropertiesInRange(_record, type, _start, _end);
                    _columnProps[type] = props;
                }

                return props;
            }
        }

        /// <summary>
        /// Turns the reader's current row into an entity, consulting the
        /// identity map first. If the row's key is already tracked, that
        /// instance is returned exactly as it is and the row's values are
        /// IGNORED - whether or not the entity has unsaved changes. This is
        /// LINQ to SQL's rule: once a context has handed out an object for a
        /// row, a later query never alters it behind the caller's back, so
        /// everything read through one context stays consistent. To pick up
        /// what the database holds now, call <see cref="Refresh(BaseEntity)"/>
        /// or <see cref="Refresh(RefreshMode, BaseEntity)"/>.
        ///
        /// It also keeps the optimistic-concurrency check honest: the values
        /// an UPDATE is checked against are the ones the caller actually saw,
        /// not ones a later query slipped in.
        /// </summary>
        /// <param name="reader">The reader, positioned on the row.</param>
        /// <param name="columnProps">The property each column maps to.</param>
        /// <param name="keyOrdinals">The reader ordinals of the key column(s), or null if the result set lacks them.</param>
        /// <param name="meta">The entity type's metadata.</param>
        /// <param name="rowTypes">Works out, for an inheritance hierarchy, which class the row is.</param>
        private T Materialize<T>(IDataReader reader, PropertyInfo?[] columnProps, int[]? keyOrdinals, EntityMetadata meta, RowTypeResolver rowTypes)
            where T : BaseEntity, new()
        {
            var rowType = rowTypes.TypeOfRow(typeof(T));
            if (rowType != typeof(T))
                columnProps = rowTypes.ColumnPropsFor(rowType);

            if (!ObjectTrackingEnabled)
            {
                var untracked = NewEntity<T>(rowType);
                untracked.DataContext = this;
                MapRow(reader, untracked, columnProps);
                untracked.RaiseLoaded();
                return untracked;
            }

            if (keyOrdinals is not null)
            {
                var keyProps = meta.EffectiveKeyProperties;
                var values = new object?[keyOrdinals.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    var raw = reader.IsDBNull(keyOrdinals[i]) ? null : reader.GetValue(keyOrdinals[i]);
                    values[i] = ValueConverter.ConvertValue(raw, keyProps[i].PropertyType);
                }

                // Already tracked: the instance the caller knows wins, untouched.
                if (_identityMap.TryGetValue(new EntityKey(meta.IdentityType, values), out var existing))
                {
                    if (existing is T typed)
                        return typed;

                    throw new InvalidOperationException(
                        $"The row is already tracked as a {existing.GetType().Name}, which is not a {typeof(T).Name}.");
                }
            }

            var entity = NewEntity<T>(rowType);
            MapRow(reader, entity, columnProps);
            TrackCore(entity);
            entity.RaiseLoaded();
            return entity;
        }

        /// <summary>
        /// Creates the object a row is loaded into: a <typeparamref name="T"/>,
        /// or - for a row of an inheritance hierarchy - the derived class its
        /// discriminator names.
        /// </summary>
        /// <typeparam name="T">The type asked for.</typeparam>
        /// <param name="rowType">The class the row is to be loaded as.</param>
        private static T NewEntity<T>(Type rowType) where T : BaseEntity, new() =>
            rowType == typeof(T) ? new T() : (T)Activator.CreateInstance(rowType)!;

        // ------------------------------------------------------------------------------
        // Tracking
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Begins tracking an entity: takes an initial snapshot of its
        /// properties, registers it in the identity map (if it has a key) and
        /// points its <see cref="BaseEntity.DataContext"/> at this context.
        /// Tracking an entity that is already tracked does nothing extra.
        /// This is the low-level form of <see cref="Attach(BaseEntity)"/>,
        /// which also refuses an entity this context already knows.
        /// </summary>
        /// <param name="entity">The entity to track.</param>
        /// <exception cref="DuplicateKeyException">This context already tracks a different object with the same key.</exception>
        /// <exception cref="InvalidOperationException">Object tracking is off.</exception>
        public void Track(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();
            ThrowIfReadOnly();

            if (!_trackedSet.Contains(entity))
                ThrowIfKeyInUse(entity);

            TrackCore(entity);
        }

        /// <summary>
        /// Throws if this context already tracks a DIFFERENT object with the
        /// same key as <paramref name="entity"/>: a context holds exactly one
        /// object per row.
        /// </summary>
        /// <param name="entity">The entity about to be tracked.</param>
        /// <exception cref="DuplicateKeyException">The key is in use.</exception>
        private void ThrowIfKeyInUse(BaseEntity entity)
        {
            var key = entity.GetEntityKey();
            if (key is not null && _identityMap.TryGetValue(key, out var mapped) && !ReferenceEquals(mapped, entity))
                throw new DuplicateKeyException(entity);
        }

        /// <summary>
        /// Tracks an entity without any of the checks the public methods make -
        /// for the entities this context itself has just loaded or inserted.
        /// </summary>
        /// <param name="entity">The entity to track.</param>
        /// <summary>
        /// The entity of a type this context tracks under the given key
        /// values, from the identity map without a query; null if there is
        /// none, it is of another class, or it is waiting to be deleted.
        /// </summary>
        /// <param name="entityType">The entity type.</param>
        /// <param name="keyValues">The key values, in key order.</param>
        internal BaseEntity? FindTrackedEntity(Type entityType, object?[] keyValues)
        {
            var tracked = FindTrackedByKey(entityType, keyValues);
            return tracked is not null && entityType.IsInstanceOfType(tracked) && !_deleteSet.Contains(tracked) ? tracked : null;
        }

        /// <summary>True if the context tracks the entity (it was loaded, attached or saved).</summary>
        /// <param name="entity">The entity.</param>
        internal bool IsTracked(BaseEntity entity) => _trackedSet.Contains(entity);

        /// <summary>True if the entity is waiting to be inserted.</summary>
        /// <param name="entity">The entity.</param>
        internal bool IsPendingInsert(BaseEntity entity) => _insertSet.Contains(entity);

        /// <summary>True if the entity is waiting to be deleted.</summary>
        /// <param name="entity">The entity.</param>
        internal bool IsPendingDelete(BaseEntity entity) => _deleteSet.Contains(entity);

        private void TrackCore(BaseEntity entity)
        {
            entity.DataContext = this;

            if (_trackedSet.Add(entity))
            {
                _tracked.Add(entity);
                entity.TakeSnapshot();
            }

            var key = entity.GetEntityKey();
            if (key is not null && !_identityMap.ContainsKey(key))
                _identityMap[key] = entity;

            // Navigation properties that have no value and no source of their own load through this context.
            WireNavigations(entity);
        }

        /// <summary>
        /// Removes an entity from change tracking. Mutations made after detaching
        /// will not be persisted by <see cref="SubmitChanges()"/>.
        /// </summary>
        /// <param name="entity">The entity to detach.</param>
        public void Detach(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));

            if (_trackedSet.Remove(entity))
                _tracked.Remove(entity);

            RemoveFromIdentityMap(entity);
        }

        /// <summary>
        /// Attaches an entity that already exists in the database but was not
        /// loaded by this context - one built from a DTO, deserialized, or
        /// loaded by another context - as UNMODIFIED: its current values are
        /// taken to be what the row holds, so only changes made after this
        /// call are saved. Mirrors LINQ-to-SQL's Table.Attach(entity).
        ///
        /// Because its values are taken as the row's, they are also what a
        /// later UPDATE or DELETE is concurrency-checked against: attach an
        /// entity holding the values that were actually read, or use a type
        /// with a [Timestamp] version or [UpdateCheck(Never)] columns.
        /// </summary>
        /// <param name="entity">The entity to attach.</param>
        /// <exception cref="InvalidOperationException">
        /// This context already tracks the entity or has it pending insert,
        /// or object tracking is off.
        /// </exception>
        /// <exception cref="DuplicateKeyException">This context already tracks a different object with the same key.</exception>
        public void Attach(BaseEntity entity) => Attach(entity, asModified: false);

        /// <summary>
        /// Attaches an entity that already exists in the database, as
        /// unmodified (see <see cref="Attach(BaseEntity)"/>) or, with
        /// <paramref name="asModified"/>, as MODIFIED: every column then counts
        /// as changed and is written by the next SubmitChanges, because the
        /// original values are not known. Mirrors LINQ-to-SQL's
        /// Table.Attach(entity, asModified).
        ///
        /// As in LINQ to SQL, attaching as modified is only allowed for a type
        /// whose UPDATE does not need the original column values: one with a
        /// [Timestamp] version (checked with the version the entity carries),
        /// or one whose every column is [UpdateCheck(UpdateCheck.Never)].
        /// </summary>
        /// <param name="entity">The entity to attach.</param>
        /// <param name="asModified">True to save every column on the next SubmitChanges.</param>
        /// <exception cref="InvalidOperationException">
        /// This context already tracks the entity or has it pending insert;
        /// object tracking is off; or <paramref name="asModified"/> is true for a
        /// type that has concurrency-checked columns and no version.
        /// </exception>
        /// <exception cref="DuplicateKeyException">This context already tracks a different object with the same key.</exception>
        public void Attach(BaseEntity entity, bool asModified)
        {
            PrepareAttach(entity);

            if (asModified)
            {
                var meta = EntityMetadata.For(entity.GetType());
                if (meta.VersionProperties.Count == 0 && meta.UpdateCheckedProperties.Count > 0)
                    throw new InvalidOperationException(
                        "An entity can only be attached as modified without original state if it declares a version member " +
                        "or does not have an update check policy.");
            }

            TrackCore(entity);

            if (asModified)
                entity.MarkAllModified();
        }

        /// <summary>
        /// Attaches an entity that already exists in the database, together
        /// with an instance holding its ORIGINAL values - the values the row
        /// had when it was read. The entity counts as changed wherever it
        /// differs from <paramref name="original"/>, and the UPDATE is
        /// concurrency-checked against the original values. Mirrors
        /// LINQ-to-SQL's Table.Attach(entity, original).
        /// </summary>
        /// <param name="entity">The entity holding the current values.</param>
        /// <param name="original">An instance of the same type, with the same key, holding the original values.</param>
        /// <exception cref="ArgumentException"><paramref name="original"/> is of a different type or has a different key.</exception>
        /// <exception cref="InvalidOperationException">
        /// This context already tracks the entity or has it pending insert, or object tracking is off.
        /// </exception>
        /// <exception cref="DuplicateKeyException">This context already tracks a different object with the same key.</exception>
        public void Attach(BaseEntity entity, BaseEntity original)
        {
            if (original is null) throw new ArgumentNullException(nameof(original));

            PrepareAttach(entity);

            if (original.GetType() != entity.GetType())
                throw new ArgumentException("The original must be an instance of the same type as the entity.", nameof(original));

            if (!Equals(original.GetEntityKey(), entity.GetEntityKey()))
                throw new ArgumentException("The original must have the same key as the entity.", nameof(original));

            TrackCore(entity);
            entity.TakeSnapshotFrom(original);
        }

        /// <summary>Attaches several entities as unmodified. See <see cref="Attach(BaseEntity)"/>.</summary>
        /// <param name="entities">The entities to attach.</param>
        public void AttachAll(IEnumerable<BaseEntity> entities) => AttachAll(entities, asModified: false);

        /// <summary>Attaches several entities. See <see cref="Attach(BaseEntity, bool)"/>.</summary>
        /// <param name="entities">The entities to attach.</param>
        /// <param name="asModified">True to save every column of each on the next SubmitChanges.</param>
        public void AttachAll(IEnumerable<BaseEntity> entities, bool asModified)
        {
            if (entities is null) throw new ArgumentNullException(nameof(entities));

            foreach (var entity in entities.ToList())
                Attach(entity, asModified);
        }

        /// <summary>
        /// The checks every Attach makes before tracking: the entity is not
        /// null, tracking is on, this context does not already know the
        /// entity, and no other tracked object has its key.
        /// </summary>
        /// <param name="entity">The entity about to be attached.</param>
        private void PrepareAttach(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();
            ThrowIfReadOnly();

            if (_trackedSet.Contains(entity) || _insertSet.Contains(entity))
                throw new InvalidOperationException("Cannot attach an entity that already exists.");

            ThrowIfKeyInUse(entity);
        }

        /// <summary>
        /// Removes an entity's identity-map registration. The entity is
        /// registered under the key it was loaded or saved with, which is not
        /// necessarily what its key properties hold now, so both the original
        /// and the current key are released.
        /// </summary>
        /// <param name="entity">The entity to remove.</param>
        private void RemoveFromIdentityMap(BaseEntity entity)
        {
            RemoveFromIdentityMap(entity.GetOriginalEntityKey(), entity);
            RemoveFromIdentityMap(entity.GetEntityKey(), entity);
        }

        /// <summary>
        /// Removes one identity-map entry, but only if it really does map to
        /// the given entity - another instance registered under that key is
        /// left alone.
        /// </summary>
        /// <param name="key">The key to release (null does nothing).</param>
        /// <param name="entity">The entity the key must currently map to.</param>
        private void RemoveFromIdentityMap(EntityKey? key, BaseEntity entity)
        {
            if (key is not null && _identityMap.TryGetValue(key, out var mapped) && ReferenceEquals(mapped, entity))
                _identityMap.Remove(key);
        }

        /// <summary>
        /// The key value(s) that identify an entity's row in the database, for
        /// the WHERE clause of an UPDATE, DELETE or Refresh. For an entity
        /// this context tracks that is the key it was loaded or saved with -
        /// not whatever its key properties hold now, which may have been
        /// changed in memory. For an entity this context does not track (one
        /// being inserted, or one handed to Refresh without ever being loaded
        /// here) there is nothing to go on but the current key value(s).
        /// </summary>
        /// <param name="entity">The entity whose row is to be addressed.</param>
        private IReadOnlyDictionary<string, object?> GetRowKeyValues(BaseEntity entity) =>
            _trackedSet.Contains(entity) ? entity.GetOriginalKeyValues() : entity.GetKeyValues();

        /// <summary>
        /// Throws if a key property of a tracked entity has been changed since
        /// the entity was loaded or saved. The key is the identity of the row,
        /// so it cannot be updated in place - the same rule, and the same
        /// message, as LINQ to SQL.
        /// </summary>
        /// <param name="entity">The tracked entity to check.</param>
        /// <exception cref="InvalidOperationException">A key property was changed.</exception>
        private static void ThrowIfKeyChanged(BaseEntity entity)
        {
            var changed = entity.GetChangedKeyPropertyName();
            if (changed is null) return;

            throw new InvalidOperationException(
                $"Value of member '{changed}' of an object of type '{entity.GetType().Name}' changed. " +
                "A member defining the identity of the object cannot be changed. " +
                "Consider adding a new object with new identity and deleting the existing one instead.");
        }

        /// <summary>
        /// Marks an entity for insertion on the next call to <see cref="SubmitChanges()"/>.
        /// Adding the same entity twice is harmless; adding an entity this
        /// context already tracks (one it loaded, or already saved) throws,
        /// because it would insert a duplicate row.
        ///
        /// New entities linked to this one through navigation properties do
        /// not need their own call: SubmitChanges inserts every new entity it
        /// can reach from one it knows about.
        ///
        /// Calling this for an entity that is registered for deletion cancels
        /// the delete (the later call wins, as in LINQ to SQL). If this
        /// context tracks the entity, that is all it does - the row is simply
        /// kept.
        /// </summary>
        /// <param name="entity">The entity to insert.</param>
        public void InsertOnSubmit(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();
            ThrowIfReadOnly();

            bool wasPendingDelete = _deleteSet.Remove(entity);
            if (wasPendingDelete)
                _deletes.Remove(entity);

            if (_trackedSet.Contains(entity))
            {
                // Tracked and registered for deletion: un-delete it, nothing to insert.
                if (wasPendingDelete) return;

                throw new InvalidOperationException(
                    $"This {entity.GetType().Name} is already tracked by the DataContext (it was loaded or already saved), so inserting it again would duplicate the row.");
            }

            _cancelledInserts.Remove(entity);

            if (_insertSet.Add(entity))
                _inserts.Add(entity);
        }

        /// <summary>
        /// Marks an entity for deletion on the next call to <see cref="SubmitChanges()"/>.
        /// An entity that is only pending insert is simply cancelled instead -
        /// and stays cancelled even though it may still be linked to other
        /// objects, until it is passed to <see cref="InsertOnSubmit"/> again.
        ///
        /// The entity must be one this context tracks (loaded, saved or
        /// attached), as in LINQ to SQL. To delete a row you have not loaded,
        /// <see cref="Attach(BaseEntity)"/> an instance holding its values
        /// first, or run the DELETE with <see cref="ExecuteCommand"/>.
        /// </summary>
        /// <param name="entity">The entity to delete.</param>
        /// <exception cref="InvalidOperationException">The entity is not tracked by this context, or object tracking is off.</exception>
        public void DeleteOnSubmit(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();
            ThrowIfReadOnly();

            if (_insertSet.Remove(entity))
            {
                _inserts.Remove(entity);
                _cancelledInserts.Add(entity);
                return;
            }

            if (!_trackedSet.Contains(entity))
                throw new InvalidOperationException("Cannot remove an entity that has not been attached.");

            if (_deleteSet.Add(entity))
                _deletes.Add(entity);
        }

        /// <summary>Marks several entities for insertion. See <see cref="InsertOnSubmit"/>.</summary>
        /// <param name="entities">The entities to insert.</param>
        public void InsertAllOnSubmit(IEnumerable<BaseEntity> entities)
        {
            if (entities is null) throw new ArgumentNullException(nameof(entities));

            foreach (var entity in entities.ToList())
                InsertOnSubmit(entity);
        }

        /// <summary>Marks several entities for deletion. See <see cref="DeleteOnSubmit"/>.</summary>
        /// <param name="entities">The entities to delete.</param>
        public void DeleteAllOnSubmit(IEnumerable<BaseEntity> entities)
        {
            if (entities is null) throw new ArgumentNullException(nameof(entities));

            foreach (var entity in entities.ToList())
                DeleteOnSubmit(entity);
        }

        /// <summary>
        /// Returns the entities the next <see cref="SubmitChanges()"/> would
        /// insert, update and delete, without sending anything. Like
        /// SubmitChanges, it first registers the new entities that can be
        /// reached from the ones this context knows about, so they appear
        /// among the inserts. Mirrors LINQ-to-SQL's DataContext.GetChangeSet.
        /// A read-only context (ObjectTrackingEnabled false) has no changes.
        /// </summary>
        public ChangeSet GetChangeSet()
        {
            ThrowIfDisposed();

            if (!_objectTrackingEnabled)
                return new ChangeSet(Array.Empty<BaseEntity>(), Array.Empty<BaseEntity>(), Array.Empty<BaseEntity>());

            TrackReachableEntities();

            // Rows removed from their parent that [DeleteOnNull] will delete.
            var orphans = _tracked.Where(e => !_deleteSet.Contains(e) && IsDeleteOnNullOrphan(e)).ToList();
            var orphanSet = new HashSet<BaseEntity>(orphans, ReferenceComparer.Instance);

            var updates = _tracked.Where(e => !_deleteSet.Contains(e) && !orphanSet.Contains(e) && e.IsDirty).ToList();
            return new ChangeSet(_inserts, _deletes.Concat(orphans).ToList(), updates);
        }

        // ------------------------------------------------------------------------------
        // Saving
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Flushes all pending inserts, deletes, and dirty updates to the database
        /// in a single transaction. Which one, in LINQ to SQL's order of
        /// preference: an explicit local transaction (from
        /// <see cref="BeginTransaction"/> or <see cref="Transaction"/>) if
        /// there is one; otherwise an ambient TransactionScope if the call is
        /// made inside one; otherwise an internal transaction that is created
        /// here and committed automatically.
        ///
        /// Order: all changes go into one list - inserts (in the order they
        /// were registered), then updates, then deletes - which is then
        /// adjusted wherever a foreign key requires it, as LINQ to SQL does.
        /// A new parent is inserted before anything that refers to it, and a
        /// row is deleted only after the changed or deleted rows that refer
        /// to it have been dealt with. So moving children to another parent
        /// and deleting the old parent in one call works, whatever order the
        /// calls were made in. Changes that depend on each other in a cycle
        /// cannot be ordered and throw before anything is sent.
        ///
        /// Insert by reachability: a new entity does not need its own
        /// InsertOnSubmit call if it is linked, through navigation properties,
        /// to an entity this context tracks or has pending - a new child added
        /// to a parent's collection, or a new parent assigned to a child, is
        /// inserted too (see <see cref="TrackReachableEntities"/>). An entity
        /// this context already tracks that has been pointed at a new parent
        /// receives the parent's generated key and is saved with an UPDATE.
        ///
        /// Optimistic concurrency: each UPDATE and DELETE only succeeds if the
        /// row still holds the values this context loaded - the version
        /// member's if the entity has one ([Timestamp]), otherwise every
        /// column's, subject to [UpdateCheck]. A statement that affects no row
        /// is a conflict: it is recorded in <see cref="ChangeConflicts"/> and,
        /// once the pass ends, <see cref="ChangeConflictException"/> is thrown
        /// and nothing is saved. A DELETE of a row that is already gone is
        /// not a conflict.
        ///
        /// After a successful save, database-generated columns ([Timestamp],
        /// [DatabaseGenerated]) are re-read for every inserted or updated
        /// entity, so the same instance can be edited and saved again without
        /// a Refresh.
        ///
        /// In-memory tracking state (newly-inserted entities becoming tracked,
        /// their snapshots, and clearing the pending insert/delete lists) is
        /// only updated after every database operation in this call has
        /// actually succeeded - and, for an auto-managed transaction, after it
        /// has actually committed. If something fails partway through (say,
        /// three inserts succeed and a fourth throws), none of that tracking
        /// state changes, and every in-memory side effect an insert already
        /// made - a generated key written into a successful insert, or that key
        /// propagated into another pending entity's FK column - is put back to
        /// what it was before this call. A retry then starts from exactly the
        /// state this DataContext was in before SubmitChanges was called,
        /// instead of a partially-applied one that could double-insert on retry.
        ///
        /// KNOWN BOUNDARY: for a caller-managed transaction (you called
        /// BeginTransaction yourself, assigned Transaction, or are inside a
        /// TransactionScope), this method has no way to know whether
        /// you'll go on to call Commit() or Rollback() - so on success here,
        /// tracking state updates immediately, before your own Commit()/
        /// Rollback() decision. If you Rollback() afterward, in-memory
        /// tracking state stays ahead of what's actually in the database. The
        /// fix above fully covers the common case (no explicit transaction),
        /// not this one.
        ///
        /// A key cannot be updated in place: if a key property of a tracked
        /// entity has been changed since it was loaded or saved, this throws
        /// before anything is sent to the database, and nothing is saved.
        /// Put the key back, or delete the entity and insert a new one. An
        /// entity that is being deleted is exempt - its DELETE addresses the
        /// row by the key it was loaded with.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// A key property of a tracked entity was changed, or the pending
        /// changes depend on each other in a cycle.
        /// </exception>
        /// <exception cref="ChangeConflictException">An UPDATE or DELETE hit an optimistic-concurrency conflict.</exception>
        /// <remarks>Throws <see cref="InvalidOperationException"/> as well if object tracking is off.</remarks>
        public void SubmitChanges() => SubmitChanges(ConflictMode.FailOnFirstConflict);

        /// <summary>
        /// Flushes all pending changes, as <see cref="SubmitChanges()"/> does,
        /// choosing what happens when an optimistic-concurrency conflict is
        /// found. With <see cref="ConflictMode.FailOnFirstConflict"/> (what
        /// the parameterless overload uses) the pass stops at the first
        /// conflict; with <see cref="ConflictMode.ContinueOnConflict"/> every
        /// change is attempted so that <see cref="ChangeConflicts"/> lists
        /// them all. In both cases a conflict ends the call with
        /// <see cref="ChangeConflictException"/> and nothing is saved.
        /// </summary>
        /// <param name="failureMode">What to do when a conflict is found.</param>
        /// <exception cref="InvalidOperationException">
        /// A key property of a tracked entity was changed, or the pending
        /// changes depend on each other in a cycle.
        /// </exception>
        /// <exception cref="ChangeConflictException">An UPDATE or DELETE hit an optimistic-concurrency conflict.</exception>
        /// <remarks>
        /// Virtual, as in LINQ to SQL, so a derived context can add to every
        /// save - for example to stamp audit columns on the entities in
        /// <see cref="GetChangeSet"/> before calling the base method.
        /// </remarks>
        public virtual void SubmitChanges(ConflictMode failureMode)
        {
            var state = PrepareSubmit();
            if (state is null)
                return;

            // Open the connection (and join any ambient transaction) for the
            // whole pass; it is released when this method returns.
            using var lease = UseConnection();

            // Which transaction the statements run in, in LINQ to SQL's order
            // of preference: an explicit local one; else an ambient
            // TransactionScope, which the connection has just been enlisted in
            // and which the caller completes or abandons; else one this call
            // creates, commits and rolls back itself.
            IDbTransaction? ownedTx = null;
            IDbTransaction? tx = _transaction;
            if (tx is null && System.Transactions.Transaction.Current is null)
            {
                ownedTx = _conn.BeginTransaction();
                tx = ownedTx;
                _autoTransaction = ownedTx;
            }

            try
            {
                // ExecuteDynamicInsert / Update / Delete run in this transaction.
                _submitTransaction = tx;
                _submitting = true;

                // A new entity whose navigation points at an already-saved
                // parent takes its FK from that parent.
                SyncForeignKeysFromSavedParents(_inserts);

                var orderedChanges = state.Ordered;

                for (int index = 0; index < orderedChanges.Count; index++)
                {
                    var (entity, action) = orderedChanges[index];

                    // Several statements of one kind that do not depend on each other go to the
                    // database as one command (see BatchSize).
                    if (BatchSize > 1 && CollectBatch(orderedChanges, index, state.Dependents, state.Validated, tx, out int consumed) is { } batch)
                    {
                        state.Attempted += ExecuteBatch(batch, tx, failureMode, state.Dependents, state.Conflicts);
                        index += consumed - 1;

                        if (state.Conflicts.Count > 0 && failureMode == ConflictMode.FailOnFirstConflict)
                            break;

                        continue;
                    }

                    try
                    {
                        switch (action)
                        {
                            case ChangeAction.Insert:
                                if (!RunOverride(ChangeAction.Insert, entity))
                                    ExecuteInsert(entity, tx);

                                // Now that this entity has its real (possibly database-generated)
                                // key, propagate it into the FK column of any entity - not yet
                                // inserted, or already tracked - that references it via a
                                // navigation property assigned in memory. Those all come
                                // later in the list.
                                SyncForeignKeysAfterInsert(entity, state.Dependents);

                                CaptureGeneratedValues(entity, tx, state.PendingTokens, afterInsert: true);
                                break;

                            case ChangeAction.Update:
                                if (!entity.IsDirty)
                                    break;

                                if (state.Validated.Add(entity))
                                    entity.RaiseValidate(ChangeAction.Update);

                                state.Attempted++;

                                // After an override, generated columns (a rowversion) are read back
                                // whether or not it used ExecuteDynamicUpdate.
                                bool updated = RunOverride(ChangeAction.Update, entity) || ExecuteUpdate(entity, tx);

                                if (updated)
                                    CaptureGeneratedValues(entity, tx, state.PendingTokens, afterInsert: false);
                                break;

                            case ChangeAction.Delete:
                                state.Attempted++;
                                if (!RunOverride(ChangeAction.Delete, entity))
                                    ExecuteDelete(entity, tx);
                                break;
                        }
                    }
                    catch (ChangeConflictException)
                    {
                        // The statement affected no row. Note it; whether the
                        // pass goes on depends on the conflict mode.
                        state.Conflicts.Add(new ObjectChangeConflict(this, entity));
                    }

                    if (state.Conflicts.Count > 0 && failureMode == ConflictMode.FailOnFirstConflict)
                        break;
                }

                // Thrown inside the try, so the catch below undoes the
                // in-memory side effects and rolls the transaction back.
                ThrowIfConflicts(state);

                ownedTx?.Commit();
            }
            catch
            {
                // Undo the in-memory side effects that can already have
                // happened before a later step failed: a generated key value
                // ExecuteInsert wrote into a successfully-inserted entity, and
                // any FK value SyncForeignKeysAfterInsert propagated from it
                // into another pending entity.
                RestoreInsertState(state.OriginalState);

                if (ownedTx is not null)
                {
                    try { ownedTx.Rollback(); }
                    catch { /* keep the original exception, not a secondary rollback failure */ }
                }

                throw;
            }
            finally
            {
                _submitting = false;
                _submitTransaction = null;
                _autoTransaction = null;
                ownedTx?.Dispose();
            }

            FinishSubmit(state);
        }

        /// <summary>
        /// Everything a save works out and keeps between its steps: the changes in the order they run, what
        /// has been validated, what to put back if the save fails, and what went wrong so far.
        /// </summary>
        private sealed class SubmitState
        {
            /// <summary>Every change, in the order the statements must run.</summary>
            public List<(BaseEntity Entity, ChangeAction Action)> Ordered = null!;

            /// <summary>The entities whose foreign key takes a new entity's generated key.</summary>
            public Dictionary<BaseEntity, List<KeyLink>> Dependents = null!;

            /// <summary>The entities that were dirty when the save started, plus the tracked dependents.</summary>
            public List<BaseEntity> Dirty = null!;

            /// <summary>The entities OnValidate has been raised for.</summary>
            public HashSet<BaseEntity> Validated = null!;

            /// <summary>What to put back on an insert candidate if the save fails.</summary>
            public Dictionary<BaseEntity, Dictionary<string, object?>> OriginalState = null!;

            /// <summary>Generated values read back, held until the save has committed.</summary>
            public List<(BaseEntity Entity, Dictionary<string, object?> Values)> PendingTokens = new();

            /// <summary>The conflicts found so far.</summary>
            public List<ObjectChangeConflict> Conflicts = new();

            /// <summary>How many UPDATEs and DELETEs were tried.</summary>
            public int Attempted;
        }

        /// <summary>
        /// The part of a save that needs no database: works out what has to be written and in which order, and
        /// validates it. Returns null when there is nothing to save.
        /// </summary>
        private SubmitState? PrepareSubmit()
        {
            ThrowIfDisposed();
            ThrowIfReadOnly();

            ChangeConflicts.Clear();

            // Register every new entity reachable from one this context knows
            // about, so the rest of this method sees the complete set of inserts.
            TrackReachableEntities();

            // An entity removed from its parent: deleted ([DeleteOnNull]), or an error
            // if its foreign key cannot be null.
            DeleteOrphans();

            // A child in a collection whose child type has no navigation property
            // back takes its foreign key from the collection's owner: now, if the
            // owner is saved already, or once it is inserted.
            var collectionLinks = CollectCollectionLinks();
            foreach (var (owner, link) in collectionLinks)
            {
                if (!_insertSet.Contains(owner))
                    link.CopyFrom(owner);
            }

            // An entity that is being deleted is not also updated (and its
            // DELETE uses its original key, so a changed key does not matter).
            var dirty = new List<BaseEntity>();
            foreach (var entity in _tracked)
            {
                if (_deleteSet.Contains(entity)) continue;

                ThrowIfKeyChanged(entity);

                if (entity.IsDirty)
                    dirty.Add(entity);
            }

            if (_inserts.Count == 0 && _deletes.Count == 0 && dirty.Count == 0)
                return null;

            var dependents = BuildDependents(_inserts, collectionLinks);

            // An entity this context already tracks that points at a pending
            // insert gets the new key copied into its FK column once the
            // parent is inserted. It may look clean right now, so make sure it
            // is in the update pass (ExecuteUpdate sends nothing if, after
            // all, nothing changed).
            var trackedDependents = new List<BaseEntity>();
            if (dependents.Count > 0)
            {
                var updateSet = new HashSet<BaseEntity>(dirty, ReferenceComparer.Instance);
                var seen = new HashSet<BaseEntity>(ReferenceComparer.Instance);

                foreach (var list in dependents.Values)
                {
                    foreach (var dependent in list.Select(link => link.Dependent))
                    {
                        if (!_trackedSet.Contains(dependent) || !seen.Add(dependent)) continue;

                        trackedDependents.Add(dependent);
                        if (updateSet.Add(dependent))
                            dirty.Add(dependent);
                    }
                }
            }

            // A new entity in an inheritance hierarchy is stored with its own
            // class's discriminator value, whatever the property holds.
            SetDiscriminators(_inserts);

            // One list of every change, in the order the statements must run.
            // Worked out before anything is sent, so a cycle is reported
            // without touching the database.
            var orderedChanges = BuildOrderedChanges(_inserts, dirty, _deletes, dependents);

            // Every entity about to be written gets OnValidate first; an exception stops
            // the save before anything is sent. (One that only becomes dirty when a
            // parent's generated key is copied in is validated just before its update.)
            var validated = new HashSet<BaseEntity>(ReferenceComparer.Instance);
            foreach (var (entity, action) in orderedChanges)
            {
                if (action != ChangeAction.Update || entity.IsDirty)
                {
                    entity.RaiseValidate(action);
                    validated.Add(entity);
                }
            }

            // Snapshot each insert candidate's key value(s) AND regular tracked
            // properties before this attempt touches anything - ExecuteInsert
            // can write a generated key into one of them, and
            // SyncForeignKeysAfterInsert can then propagate that generated key
            // into another entity's FK column (a tracked property, not a key) -
            // a not-yet-inserted entity's, or an already-tracked dependent's.
            // All of it needs to be put back if a later step in this same
            // call fails.
            var originalState = new Dictionary<BaseEntity, Dictionary<string, object?>>(ReferenceComparer.Instance);
            foreach (var entity in _inserts)
                originalState[entity] = CaptureInsertState(entity);
            foreach (var entity in trackedDependents)
                originalState[entity] = CaptureInsertState(entity);

            return new SubmitState
            {
                Ordered = orderedChanges,
                Dependents = dependents,
                Dirty = dirty,
                Validated = validated,
                OriginalState = originalState,
            };
        }

        /// <summary>
        /// Throws if any statement of the save found its row changed or gone. The entities concerned are put
        /// in <see cref="ChangeConflicts"/> first.
        /// </summary>
        /// <param name="state">The save in progress.</param>
        private void ThrowIfConflicts(SubmitState state)
        {
            var conflicts = state.Conflicts;
            if (conflicts.Count == 0)
                return;

            ChangeConflicts.Fill(conflicts);

            var hint = DateTimeConflictHint(conflicts.Select(c => c.Object));
            throw state.Attempted <= 1
                ? new ChangeConflictException(ChangeConflictException.StandardMessage + hint)
                : new ChangeConflictException($"{conflicts.Count} of {state.Attempted} updates failed." + hint);
        }

        /// <summary>
        /// What follows a save that has succeeded: only now is the in-memory tracking state brought up to date.
        /// </summary>
        /// <param name="state">The save that was made.</param>
        private void FinishSubmit(SubmitState state)
        {
            foreach (var (entity, values) in state.PendingTokens)
                ApplyGeneratedValues(entity, values);

            if (_deletes.Count > 0)
            {
                foreach (var entity in _deletes)
                {
                    _trackedSet.Remove(entity);
                    RemoveFromIdentityMap(entity);
                }

                _tracked.RemoveAll(e => !_trackedSet.Contains(e));
            }

            foreach (var entity in _inserts)
                TrackCore(entity);

            foreach (var entity in state.Dirty)
                entity.TakeSnapshot();

            _inserts.Clear();
            _insertSet.Clear();
            _deletes.Clear();
            _deleteSet.Clear();
        }

        /// <summary>
        /// Finds the entities that were removed from their parent - a [ForeignKey]
        /// navigation property set to null (as an EntitySet's onRemove does)
        /// and its foreign key cleared - and deletes those whose navigation
        /// property is marked [DeleteOnNull]. One whose foreign key cannot be
        /// null and is not so marked cannot be saved, so this throws, as LINQ
        /// to SQL does.
        /// </summary>
        /// <exception cref="InvalidOperationException">An entity whose foreign key cannot be null was removed from its parent.</exception>
        private void DeleteOrphans()
        {
            foreach (var entity in _tracked.ToList())
            {
                if (_deleteSet.Contains(entity)) continue;

                foreach (var foreignKey in EntityMetadata.For(entity.GetType()).ForeignKeys)
                {
                    if (!IsOrphaned(entity, foreignKey)) continue;

                    if (foreignKey.Navigation.IsDefined(typeof(DeleteOnNullAttribute), inherit: true))
                    {
                        DeleteOnSubmit(entity);
                        break;
                    }

                    var required = foreignKey.ScalarPropertyNames
                        .Select(name => FindPropertyByName(entity.GetType(), name))
                        .FirstOrDefault(p => p is not null && p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) is null);

                    if (required is not null)
                        throw new InvalidOperationException(
                            $"An attempt was made to remove a relationship between a {foreignKey.Navigation.PropertyType.Name} and a " +
                            $"{entity.GetType().Name}. However, one of the relationship's foreign keys ({entity.GetType().Name}.{required.Name}) " +
                            "cannot be set to null. Mark the navigation property [DeleteOnNull] to delete the row instead, or point it at another row.");
                }
            }
        }

        /// <summary>True if SubmitChanges would delete the entity as an orphan of a [DeleteOnNull] navigation property.</summary>
        /// <param name="entity">A tracked entity.</param>
        private static bool IsDeleteOnNullOrphan(BaseEntity entity) =>
            EntityMetadata.For(entity.GetType()).ForeignKeys.Any(fk =>
                fk.Navigation.IsDefined(typeof(DeleteOnNullAttribute), inherit: true) && IsOrphaned(entity, fk));

        /// <summary>
        /// True if a tracked entity's navigation property has been set to null:
        /// its field holds no entity, and every foreign key property now holds
        /// null (or 0) where it held a value when loaded.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <param name="foreignKey">The navigation property.</param>
        private static bool IsOrphaned(BaseEntity entity, ForeignKeyInfo foreignKey)
        {
            if (!foreignKey.HasBackingField || foreignKey.ScalarPropertyNames.Count == 0)
                return false;

            if (foreignKey.GetLoadedReference(entity, readPropertyIfNoField: false) is not null)
                return false;

            foreach (var name in foreignKey.ScalarPropertyNames)
            {
                var scalar = FindPropertyByName(entity.GetType(), name);
                if (scalar is null || !IsNullOrDefault(scalar.GetValue(entity)))
                    return false;

                if (!entity.TryGetOriginalValue(scalar.Name, out var original) || IsNullOrDefault(original))
                    return false;
            }

            return true;
        }

        /// <summary>True for null and for a value type's default (0, Guid.Empty, ...).</summary>
        /// <param name="value">The value.</param>
        private static bool IsNullOrDefault(object? value) =>
            value is null || (value.GetType().IsValueType && value.Equals(Activator.CreateInstance(value.GetType())));

        /// <summary>
        /// Sets the discriminator of every new entity that belongs to a
        /// single-table inheritance hierarchy to the value mapped to its own
        /// class, as LINQ to SQL does on insert. An entity whose class has no
        /// mapping of its own keeps whatever value it holds.
        /// </summary>
        /// <param name="inserts">The pending inserts.</param>
        private static void SetDiscriminators(List<BaseEntity> inserts)
        {
            foreach (var entity in inserts)
            {
                var inheritance = EntityMetadata.For(entity.GetType()).Inheritance;
                if (inheritance is null) continue;

                var code = inheritance.CodeFor(entity.GetType());
                if (code is not null)
                    ValueConverter.AssignColumn(entity, inheritance.DiscriminatorProperty, code);
            }
        }

        /// <summary>
        /// The extra WHERE condition that limits a query to the rows of one
        /// class of a single-table inheritance hierarchy and its subclasses:
        /// "[Discriminator] IN (@d0, @d1, ...)". Null for the hierarchy's root
        /// (every row is wanted) and for a type outside any hierarchy.
        /// </summary>
        /// <param name="meta">The metadata of the type being queried.</param>
        /// <param name="cmd">The command the parameters are added to.</param>
        private static string? InheritanceFilter(EntityMetadata meta, IDbCommand cmd)
        {
            var inheritance = meta.Inheritance;
            if (inheritance is null || meta.EntityType == inheritance.RootType)
                return null;

            var codes = inheritance.CodesFor(meta.EntityType);
            if (codes.Count == 0)
                return "1 = 0";

            var names = new List<string>();
            for (int i = 0; i < codes.Count; i++)
            {
                var name = "@d" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                AddParameter(cmd, name, codes[i]);
                names.Add(name);
            }

            return $"{meta.Column(inheritance.DiscriminatorProperty)} IN ({string.Join(", ", names)})";
        }

        /// <summary>
        /// Captures an insert candidate's key value(s) and regular tracked
        /// properties, before ExecuteInsert or SyncForeignKeysAfterInsert can
        /// write a database-generated value into either.
        /// </summary>
        private static Dictionary<string, object?> CaptureInsertState(BaseEntity entity)
        {
            var state = new Dictionary<string, object?>();
            var meta = EntityMetadata.For(entity.GetType());

            foreach (var prop in meta.EffectiveKeyProperties)
                state[prop.Name] = prop.GetValue(entity);

            foreach (var prop in meta.TrackedProperties)
                state[prop.Name] = prop.GetValue(entity);

            return state;
        }

        /// <summary>
        /// Puts each insert candidate's key value(s) and tracked properties
        /// back to what they were before this SubmitChanges() attempt - undoes
        /// both ExecuteInsert's identity read-back and
        /// SyncForeignKeysAfterInsert's propagation into a not-yet-inserted
        /// dependent, when something later in the same call fails and the
        /// whole transaction rolls back.
        /// </summary>
        private static void RestoreInsertState(Dictionary<BaseEntity, Dictionary<string, object?>> originalState)
        {
            foreach (var pair in originalState)
            {
                var entity = pair.Key;
                var state = pair.Value;

                foreach (var kv in state)
                {
                    var prop = entity.GetType().GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
                    if (prop is not null && EntityMapping.CanWriteColumn(prop))
                        EntityMapping.WriteColumn(entity, prop, kv.Value);
                }
            }
        }

        /// <summary>
        /// Finds every NEW entity that can be reached, through navigation
        /// properties, from an entity this context already knows about (one it
        /// tracks, or one registered with <see cref="InsertOnSubmit"/>) and
        /// registers it for insertion too. This is what lets a new child added
        /// to a parent's collection, or a new parent assigned to a child's
        /// navigation property, be saved without its own InsertOnSubmit call -
        /// the same "insert by reachability" LINQ to SQL performs at
        /// SubmitChanges.
        ///
        /// Only values that are ALREADY in memory are followed (a reference
        /// that was assigned or has been loaded, a collection that has been
        /// loaded) - the walk never triggers a lazy load, so it never runs a
        /// query.
        ///
        /// An entity counts as new only if it has never belonged to a
        /// DataContext (see <see cref="IsNewEntity"/>). One that was loaded by
        /// another context, loaded untracked, or already deleted is left
        /// alone, and the walk does not continue through it.
        /// </summary>
        private void TrackReachableEntities()
        {
            var visited = new HashSet<BaseEntity>(ReferenceComparer.Instance);
            var queue = new Queue<BaseEntity>(_inserts.Count + _tracked.Count);

            foreach (var root in _inserts) queue.Enqueue(root);
            foreach (var root in _tracked) queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var entity = queue.Dequeue();
                if (!visited.Add(entity)) continue;

                if (!_trackedSet.Contains(entity) && !_insertSet.Contains(entity))
                {
                    if (!IsNewEntity(entity)) continue;

                    _insertSet.Add(entity);
                    _inserts.Add(entity);
                }

                var meta = EntityMetadata.For(entity.GetType());

                // Parents: the entities this one refers to.
                foreach (var fk in meta.ForeignKeys)
                {
                    var parent = fk.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null);
                    if (parent is not null && !visited.Contains(parent))
                        queue.Enqueue(parent);
                }

                // One-to-one children: the entity the parent's side of the relationship holds.
                foreach (var reverse in meta.ReverseReferences)
                {
                    var child = reverse.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null);
                    if (child is not null && !visited.Contains(child))
                        queue.Enqueue(child);
                }

                // Children: the entities in this one's loaded collections.
                foreach (var collection in meta.Collections)
                {
                    foreach (var child in collection.GetLoadedItems(entity))
                    {
                        if (child is not null && !visited.Contains(child))
                            queue.Enqueue(child);
                    }
                }
            }
        }

        /// <summary>
        /// True if an entity this context neither tracks nor has pending is a
        /// genuinely new object that reachability should insert: it has never
        /// belonged to a DataContext, its pending insert was not cancelled
        /// with <see cref="DeleteOnSubmit"/>, and it is not registered for
        /// deletion. An entity with a DataContext was loaded or saved
        /// somewhere before (or deleted by this context, which leaves it in
        /// whatever collection it was in), so inserting it would duplicate or
        /// resurrect a row.
        /// </summary>
        /// <param name="entity">The untracked entity to test.</param>
        private bool IsNewEntity(BaseEntity entity) =>
            entity.OwningContext is null && !_cancelledInserts.Contains(entity) && !_deleteSet.Contains(entity);

        /// <summary>Where the dependency walk in <see cref="OrderChange"/> has got to with one entity.</summary>
        private enum VisitState
        {
            /// <summary>Its prerequisites are still being ordered.</summary>
            Visiting,

            /// <summary>It has been placed in the ordered list.</summary>
            Done
        }

        /// <summary>
        /// Puts every pending change - inserts, updates and deletes together -
        /// into ONE list, in the order the statements have to run. This is
        /// the same scheme LINQ to SQL uses.
        ///
        /// The starting order is all inserts (as registered), then all
        /// updates, then all deletes. It is then adjusted wherever a foreign
        /// key requires one change to come before another:
        ///
        ///  - an entity being inserted or updated comes after any NEW entity
        ///    it refers to, because it needs that entity's key;
        ///  - an entity being deleted comes after every changed or deleted
        ///    entity whose row currently refers to it in the database, so
        ///    those rows are moved away or removed first.
        ///
        /// Changes that are not tied together by a foreign key keep their
        /// starting order, so generated identity values still ascend in
        /// registration order.
        ///
        /// Each entity has at most one pending change: an insert is never
        /// tracked, an update is never registered for deletion, and
        /// InsertOnSubmit / DeleteOnSubmit each cancel the other.
        /// </summary>
        /// <param name="inserts">The pending inserts, in registration order.</param>
        /// <param name="updates">The tracked entities to update.</param>
        /// <param name="deletes">The pending deletes, in registration order.</param>
        /// <param name="dependents">For each pending insert, the entities that take their foreign key from it.</param>
        /// <exception cref="InvalidOperationException">The changes depend on each other in a cycle.</exception>
        private List<(BaseEntity Entity, ChangeAction Action)> BuildOrderedChanges(
            List<BaseEntity> inserts,
            List<BaseEntity> updates,
            List<BaseEntity> deletes,
            Dictionary<BaseEntity, List<KeyLink>> dependents)
        {
            var actions = new Dictionary<BaseEntity, ChangeAction>(ReferenceComparer.Instance);
            foreach (var entity in deletes) actions[entity] = ChangeAction.Delete;
            foreach (var entity in updates) actions[entity] = ChangeAction.Update;
            foreach (var entity in inserts) actions[entity] = ChangeAction.Insert;

            // Each dependent's new parents, so a parent is inserted before the
            // entities that need its key - whichever way they are linked.
            var newParents = new Dictionary<BaseEntity, List<BaseEntity>>(ReferenceComparer.Instance);
            foreach (var pair in dependents)
            {
                foreach (var link in pair.Value)
                {
                    if (ReferenceEquals(link.Dependent, pair.Key)) continue;

                    if (!newParents.TryGetValue(link.Dependent, out var parents))
                        newParents[link.Dependent] = parents = new List<BaseEntity>();

                    parents.Add(pair.Key);
                }
            }

            var originalChildren = BuildOriginalChildren(updates, deletes);
            var ordered = new List<(BaseEntity Entity, ChangeAction Action)>(actions.Count);
            var states = new Dictionary<BaseEntity, VisitState>(ReferenceComparer.Instance);

            foreach (var entity in inserts) OrderChange(entity, actions, originalChildren, newParents, states, ordered);
            foreach (var entity in updates) OrderChange(entity, actions, originalChildren, newParents, states, ordered);
            foreach (var entity in deletes) OrderChange(entity, actions, originalChildren, newParents, states, ordered);

            return ordered;
        }

        /// <summary>
        /// Places one pending change in the ordered list, after first placing
        /// everything that has to run before it (see
        /// <see cref="BuildOrderedChanges"/> for the rules). An entity that
        /// is reached again while its own prerequisites are still being
        /// placed is part of a cycle, which no order can satisfy.
        /// </summary>
        /// <param name="entity">The entity whose change is to be placed.</param>
        /// <param name="actions">Every entity with a pending change, and what the change is.</param>
        /// <param name="originalChildren">For each entity being deleted, the changed entities whose rows refer to it.</param>
        /// <param name="newParents">For each entity, the pending inserts it takes its foreign key from.</param>
        /// <param name="states">How far the walk has got with each entity.</param>
        /// <param name="ordered">The list being built.</param>
        /// <exception cref="InvalidOperationException">The changes depend on each other in a cycle.</exception>
        private void OrderChange(
            BaseEntity entity,
            Dictionary<BaseEntity, ChangeAction> actions,
            Dictionary<BaseEntity, List<BaseEntity>> originalChildren,
            Dictionary<BaseEntity, List<BaseEntity>> newParents,
            Dictionary<BaseEntity, VisitState> states,
            List<(BaseEntity Entity, ChangeAction Action)> ordered)
        {
            if (states.TryGetValue(entity, out var state))
            {
                if (state == VisitState.Visiting)
                    throw new InvalidOperationException(
                        $"A cycle was detected in the set of changes: {entity.GetType().Name} depends, through its foreign keys, " +
                        "on a change that in turn depends on it. Save one side first, then link them and save again.");

                return;
            }

            if (!actions.TryGetValue(entity, out var action))
                return;

            states[entity] = VisitState.Visiting;

            if (action == ChangeAction.Delete)
            {
                // Everything whose row refers to this one goes first.
                if (originalChildren.TryGetValue(entity, out var children))
                {
                    foreach (var child in children)
                    {
                        if (!ReferenceEquals(child, entity))
                            OrderChange(child, actions, originalChildren, newParents, states, ordered);
                    }
                }
            }
            else
            {
                // Every new entity this one refers to goes first: its key is needed here.
                foreach (var fk in EntityMetadata.For(entity.GetType()).ForeignKeys)
                {
                    var parent = ResolveReference(entity, fk);
                    if (parent is null) continue;
                    if (!actions.TryGetValue(parent, out var parentAction) || parentAction != ChangeAction.Insert) continue;

                    // A new row that refers to itself is only a problem when the
                    // database generates its key - the FK would need a key that
                    // does not exist until the INSERT has run.
                    if (ReferenceEquals(parent, entity) && !HasGeneratedKey(entity)) continue;

                    OrderChange(parent, actions, originalChildren, newParents, states, ordered);
                }

                // A new parent whose collection holds this entity, through a relationship with no navigation property back.
                if (newParents.TryGetValue(entity, out var linked))
                {
                    foreach (var parent in linked)
                    {
                        if (actions.TryGetValue(parent, out var parentAction) && parentAction == ChangeAction.Insert)
                            OrderChange(parent, actions, originalChildren, newParents, states, ordered);
                    }
                }
            }

            ordered.Add((entity, action));
            states[entity] = VisitState.Done;
        }

        /// <summary>
        /// For each entity being deleted, lists the changed entities (being
        /// updated or deleted themselves) whose database row refers to it
        /// through a foreign key. Those have to be dealt with before the
        /// DELETE, or the database would reject it.
        /// </summary>
        /// <param name="updates">The tracked entities to update.</param>
        /// <param name="deletes">The pending deletes.</param>
        private Dictionary<BaseEntity, List<BaseEntity>> BuildOriginalChildren(List<BaseEntity> updates, List<BaseEntity> deletes)
        {
            var map = new Dictionary<BaseEntity, List<BaseEntity>>(ReferenceComparer.Instance);
            if (deletes.Count == 0)
                return map;

            foreach (var entity in updates) AddOriginalReferences(entity, map);
            foreach (var entity in deletes) AddOriginalReferences(entity, map);

            // A loaded child of a collection with no navigation property back is
            // dealt with before its owner is deleted.
            var changed = new HashSet<BaseEntity>(updates.Concat(deletes), ReferenceComparer.Instance);
            foreach (var owner in deletes)
            {
                foreach (var collection in EntityMetadata.For(owner.GetType()).Collections)
                {
                    if (collection.Association.ChildForeignKey is not null) continue;

                    foreach (var child in collection.GetLoadedItems(owner))
                    {
                        if (ReferenceEquals(child, owner) || !changed.Contains(child)) continue;

                        if (!map.TryGetValue(owner, out var list))
                            map[owner] = list = new List<BaseEntity>();

                        list.Add(child);
                    }
                }
            }

            return map;
        }

        /// <summary>
        /// Adds one entity to the map under every to-be-deleted entity its
        /// database row refers to.
        /// </summary>
        /// <param name="entity">The entity being updated or deleted.</param>
        /// <param name="map">The map being built by <see cref="BuildOriginalChildren"/>.</param>
        private void AddOriginalReferences(BaseEntity entity, Dictionary<BaseEntity, List<BaseEntity>> map)
        {
            foreach (var fk in EntityMetadata.For(entity.GetType()).ForeignKeys)
            {
                var parent = ResolveOriginalReference(entity, fk);
                if (parent is null || ReferenceEquals(parent, entity) || !_deleteSet.Contains(parent)) continue;

                if (!map.TryGetValue(parent, out var list))
                {
                    list = new List<BaseEntity>();
                    map[parent] = list;
                }

                list.Add(entity);
            }
        }

        /// <summary>True if the database generates this entity's key when it is inserted.</summary>
        /// <param name="entity">The entity to test.</param>
        private static bool HasGeneratedKey(BaseEntity entity)
        {
            GetInsertParameterProperties(entity, out bool isSingleGeneratedKey, out _);
            return isSingleGeneratedKey;
        }

        /// <summary>
        /// Works out which entity a [ForeignKey] navigation refers to NOW,
        /// without loading anything. If the reference has been assigned or
        /// loaded in memory, that entity is the answer. Otherwise the scalar
        /// FK value is looked up in the identity map, which finds the
        /// referenced entity if this context happens to track it - it was
        /// simply never reached through this navigation property. Returns
        /// null if neither route finds anything.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        /// <param name="fk">The navigation to resolve.</param>
        private BaseEntity? ResolveReference(BaseEntity entity, ForeignKeyInfo fk)
        {
            var loaded = fk.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null);
            if (loaded is not null)
                return loaded;

            var names = fk.ScalarPropertyNames;
            var values = new object?[names.Count];
            for (int i = 0; i < values.Length; i++)
            {
                var scalar = FindPropertyByName(entity.GetType(), names[i]);
                if (scalar is null)
                    return null;

                values[i] = scalar.GetValue(entity);
            }

            return FindTrackedReferent(fk, values);
        }

        /// <summary>
        /// The tracked entity a foreign key's values refer to: through the
        /// identity map for a foreign key to the primary key, by comparing the
        /// [OtherKey] properties otherwise. Null if there is none, or if any
        /// value is null.
        /// </summary>
        /// <param name="fk">The foreign key.</param>
        /// <param name="values">Its values, in order.</param>
        private BaseEntity? FindTrackedReferent(ForeignKeyInfo fk, object?[] values)
        {
            if (fk.ReferencesPrimaryKey)
                return FindTrackedByKey(fk.Navigation.PropertyType, values);

            return values.Any(v => v is null) ? null : FindTrackedByValues(fk.OtherType, fk.OtherKey, values);
        }

        /// <summary>
        /// Works out which entity a [ForeignKey] navigation's ROW refers to in
        /// the database - that is, by the FK value the entity was loaded or
        /// last saved with, not by a value changed in memory since - without
        /// loading anything. The original FK value is looked up in the
        /// identity map. If that finds nothing and the FK has not been
        /// changed, the reference held in memory still describes the row, so
        /// it is used instead. For an entity this context does not track
        /// there is no original value, and the current one is used.
        /// </summary>
        /// <param name="entity">The entity that owns the navigation property.</param>
        /// <param name="fk">The navigation to resolve.</param>
        private BaseEntity? ResolveOriginalReference(BaseEntity entity, ForeignKeyInfo fk)
        {
            var names = fk.ScalarPropertyNames;
            var current = new object?[names.Count];
            var original = new object?[names.Count];
            bool isTracked = _trackedSet.Contains(entity);
            bool unchanged = true;

            for (int i = 0; i < names.Count; i++)
            {
                var scalar = FindPropertyByName(entity.GetType(), names[i]);
                if (scalar is null)
                    return fk.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null);

                current[i] = scalar.GetValue(entity);
                original[i] = current[i];

                if (isTracked && entity.TryGetOriginalValue(scalar.Name, out var snapshotValue))
                    original[i] = snapshotValue;

                if (!Equals(original[i], current[i]))
                    unchanged = false;
            }

            var tracked = FindTrackedReferent(fk, original);
            if (tracked is not null)
                return tracked;

            return unchanged
                ? fk.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null)
                : null;
        }

        /// <summary>
        /// Finds the entity of the given type that this context tracks under
        /// the given key value(s), using only the identity map (no database
        /// round trip). Returns null if there is none, if any value is null,
        /// or if the number of values does not match the type's key.
        /// </summary>
        /// <param name="entityType">The entity type to look for.</param>
        /// <param name="keyValues">The key value(s) - typically foreign key values pointing at that type, in key order.</param>
        private BaseEntity? FindTrackedByKey(Type entityType, object?[] keyValues)
        {
            var meta = EntityMetadata.For(entityType);
            var keyProperties = meta.EffectiveKeyProperties;
            if (keyProperties.Count == 0 || keyProperties.Count != keyValues.Length)
                return null;

            var converted = new object?[keyValues.Length];
            for (int i = 0; i < converted.Length; i++)
            {
                if (keyValues[i] is null)
                    return null;

                try
                {
                    converted[i] = ValueConverter.ConvertValue(keyValues[i], keyProperties[i].PropertyType);
                }
                catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
                {
                    // The value cannot be expressed as the key's type, so it
                    // cannot identify a tracked entity.
                    return null;
                }
            }

            return _identityMap.TryGetValue(new EntityKey(meta.IdentityType, converted), out var mapped) ? mapped : null;
        }

        /// <summary>
        /// For each pending-insert entity that another entity refers to
        /// through a [ForeignKey] navigation assigned in memory, records the
        /// dependents (and which scalar FK property to fix up), so
        /// SyncForeignKeysAfterInsert only touches the entities that actually
        /// need it instead of scanning everything for every insert.
        ///
        /// A dependent is either another pending insert, or an entity this
        /// context already tracks that has been pointed at the new parent -
        /// that one needs the generated key too, and is then saved with an
        /// UPDATE. An entity that is being deleted is never a dependent.
        /// </summary>
        /// <param name="inserts">The pending inserts.</param>
        /// <param name="collectionLinks">The children of collections with no navigation property back, with their owners.</param>
        private Dictionary<BaseEntity, List<KeyLink>> BuildDependents(List<BaseEntity> inserts, List<(BaseEntity Owner, KeyLink Link)> collectionLinks)
        {
            var map = new Dictionary<BaseEntity, List<KeyLink>>(ReferenceComparer.Instance);
            if (inserts.Count == 0)
                return map;

            var insertSet = new HashSet<BaseEntity>(inserts, ReferenceComparer.Instance);

            foreach (var entity in inserts)
                AddDependencies(entity, insertSet, map);

            foreach (var entity in _tracked)
            {
                if (!_deleteSet.Contains(entity))
                    AddDependencies(entity, insertSet, map);
            }

            foreach (var (owner, link) in collectionLinks)
            {
                if (!insertSet.Contains(owner)) continue;

                if (!map.TryGetValue(owner, out var list))
                    map[owner] = list = new List<KeyLink>();

                list.Add(link);
            }

            return map;
        }

        /// <summary>
        /// The children of every loaded collection, of an entity this context
        /// tracks or is about to insert, whose relationship has no navigation
        /// property on the child's side ([ForeignKey] on the collection
        /// itself): each with its owner, and how the owner's key is copied into
        /// it. Children being deleted are left out.
        /// </summary>
        private List<(BaseEntity Owner, KeyLink Link)> CollectCollectionLinks()
        {
            var links = new List<(BaseEntity Owner, KeyLink Link)>();

            foreach (var owner in _tracked.Concat(_inserts))
            {
                if (_deleteSet.Contains(owner)) continue;

                foreach (var collection in EntityMetadata.For(owner.GetType()).Collections)
                {
                    var items = collection.GetLoadedItems(owner);
                    if (!items.Any()) continue;

                    var association = collection.Association;
                    if (association.ChildForeignKey is not null) continue;

                    foreach (var child in items)
                    {
                        if (child is null || _deleteSet.Contains(child)) continue;
                        links.Add((owner, new KeyLink(child, association.OwnerKey, association.ChildKey)));
                    }
                }
            }

            return links;
        }

        /// <summary>
        /// How one entity takes its foreign key from another: which of the
        /// parent's properties are copied into which of the dependent's.
        /// </summary>
        private sealed class KeyLink
        {
            /// <summary>Creates a link.</summary>
            /// <param name="dependent">The entity that holds the foreign key.</param>
            /// <param name="parentKey">The parent's properties the foreign key refers to.</param>
            /// <param name="dependentKey">The dependent's foreign key properties, in the same order.</param>
            internal KeyLink(BaseEntity dependent, IReadOnlyList<PropertyInfo> parentKey, IReadOnlyList<PropertyInfo> dependentKey)
            {
                Dependent = dependent;
                ParentKey = parentKey;
                DependentKey = dependentKey;
            }

            /// <summary>The entity that holds the foreign key.</summary>
            internal BaseEntity Dependent { get; }

            /// <summary>The parent's properties the foreign key refers to.</summary>
            internal IReadOnlyList<PropertyInfo> ParentKey { get; }

            /// <summary>The dependent's foreign key properties.</summary>
            internal IReadOnlyList<PropertyInfo> DependentKey { get; }

            /// <summary>
            /// Copies the parent's values into the dependent's foreign key
            /// properties, wherever they differ. The copy is type-aware, so a
            /// nullable foreign key works as well as a non-nullable one, and it
            /// writes the properties' storage fields, so a foreign key setter
            /// that guards against changes does not run.
            /// </summary>
            /// <param name="parent">The parent.</param>
            internal void CopyFrom(BaseEntity parent)
            {
                for (int i = 0; i < DependentKey.Count && i < ParentKey.Count; i++)
                {
                    var target = DependentKey[i];
                    var value = ParentKey[i].GetValue(parent);

                    if (Equals(ValueConverter.ConvertValue(value, target.PropertyType), target.GetValue(Dependent)))
                        continue;

                    ValueConverter.AssignColumn(Dependent, target, value);
                }
            }
        }

        /// <summary>
        /// Adds one entity to the dependents map under every pending-insert
        /// entity its [ForeignKey] navigations currently refer to in memory.
        /// </summary>
        /// <param name="entity">The possible dependent.</param>
        /// <param name="insertSet">The pending inserts.</param>
        /// <param name="map">The dependents map being built.</param>
        private static void AddDependencies(
            BaseEntity entity,
            HashSet<BaseEntity> insertSet,
            Dictionary<BaseEntity, List<KeyLink>> map)
        {
            foreach (var fk in EntityMetadata.For(entity.GetType()).ForeignKeys)
            {
                var referenced = fk.GetLoadedReference(entity, readPropertyIfNoField: entity.OwningContext is null);
                if (referenced is null || ReferenceEquals(referenced, entity) || !insertSet.Contains(referenced)) continue;

                if (!map.TryGetValue(referenced, out var list))
                {
                    list = new List<KeyLink>();
                    map[referenced] = list;
                }

                list.Add(new KeyLink(entity, fk.OtherKey, fk.ThisKey));
            }
        }

        /// <summary>
        /// After justInserted gets its real key value, re-copies it into the FK
        /// scalar column of every entity whose navigation property (in memory)
        /// points at justInserted - fixing up the case where that FK value was
        /// set at assignment time, before justInserted had a real key. See
        /// <see cref="CopyKeyToForeignKey"/> for the copy itself.
        /// </summary>
        /// <param name="justInserted">The entity that has just been inserted.</param>
        /// <param name="dependents">The dependents map from <see cref="BuildDependents"/>.</param>
        private static void SyncForeignKeysAfterInsert(
            BaseEntity justInserted,
            Dictionary<BaseEntity, List<KeyLink>> dependents)
        {
            if (!dependents.TryGetValue(justInserted, out var list))
                return;

            foreach (var link in list)
                link.CopyFrom(justInserted);
        }

        /// <summary>
        /// Before any INSERT runs, makes each pending insert's FK scalar agree
        /// with a navigation property that points at an ALREADY-SAVED entity.
        /// A navigation property whose setter keeps the scalar in step has
        /// nothing left to do here; this is what makes a plain navigation
        /// property (an auto-property, with no such setter) work. For a new
        /// entity the assigned reference decides the FK, as in LINQ to SQL.
        ///
        /// A reference to another pending insert is skipped - its key does
        /// not exist yet, and <see cref="SyncForeignKeysAfterInsert"/> copies
        /// it once it does. Entities this context already tracks are not
        /// touched: for those the FK scalar is what was loaded or set.
        /// </summary>
        /// <param name="inserts">The pending inserts.</param>
        private void SyncForeignKeysFromSavedParents(List<BaseEntity> inserts)
        {
            foreach (var entity in inserts)
            {
                foreach (var fk in EntityMetadata.For(entity.GetType()).ForeignKeys)
                {
                    var parent = fk.GetLoadedReference(entity, readPropertyIfNoField: true);
                    if (parent is null || ReferenceEquals(parent, entity)) continue;

                    // Pending: gets its key later. Never saved: has no key to copy.
                    if (_insertSet.Contains(parent) || parent.OwningContext is null) continue;

                    CopyKeyToForeignKey(parent, entity, fk);
                }
            }
        }

        /// <summary>
        /// Copies a parent's key value(s) into a dependent's FK scalar
        /// properties, wherever they do not already hold that value. A
        /// composite key is copied column by column: the n-th key property
        /// (in declaration order) into the n-th property named by
        /// [ForeignKey("A,B")]. The copy is type-aware, so a nullable FK
        /// column (<c>int?</c>) works as well as a non-nullable one. Nothing
        /// is copied if the numbers of key and FK properties differ.
        /// </summary>
        /// <param name="parent">The entity whose key is copied.</param>
        /// <param name="dependent">The entity whose FK scalars are set.</param>
        /// <param name="foreignKey">The foreign key on the dependent that refers to the parent.</param>
        private static void CopyKeyToForeignKey(BaseEntity parent, BaseEntity dependent, ForeignKeyInfo foreignKey) =>
            new KeyLink(dependent, foreignKey.OtherKey, foreignKey.ThisKey).CopyFrom(parent);

        /// <summary>
        /// After a save, reads back the values the database generated for an
        /// inserted or updated row: a rowversion (it changes on every write),
        /// a computed column, a default the database filled in. After an
        /// INSERT that is every generated column; after an UPDATE only those
        /// that can change on update. The values are held until the save has
        /// committed and only then written onto the entity, so a rolled-back
        /// save never leaves a value the database doesn't have.
        /// </summary>
        /// <param name="entity">The entity that was just inserted or updated.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="pending">Where the values are held until the save has committed.</param>
        /// <param name="afterInsert">True after an INSERT, false after an UPDATE.</param>
        private void CaptureGeneratedValues(
            BaseEntity entity,
            IDbTransaction? tx,
            List<(BaseEntity Entity, Dictionary<string, object?> Values)> pending,
            bool afterInsert)
        {
            var meta = EntityMetadata.For(entity.GetType());
            var properties = afterInsert ? meta.GeneratedProperties : meta.GeneratedOnUpdateProperties;
            if (properties.Count == 0) return;

            using var cmd = CreateCommand();
            cmd.Transaction = tx;

            var whereClause = BuildRowWhereClause(entity, cmd);
            var columns = string.Join(", ", properties.Select(p => meta.Column(p)));
            cmd.CommandText = $"SELECT {columns} FROM {meta.TableName} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return;

            var values = new Dictionary<string, object?>();
            for (int i = 0; i < properties.Count; i++)
                values[properties[i].Name] = reader.IsDBNull(i) ? null : reader.GetValue(i);

            pending.Add((entity, values));
        }

        /// <summary>Writes read-back generated values onto an entity, once the save has committed.</summary>
        /// <param name="entity">The entity that was saved.</param>
        /// <param name="values">The values read back, by property name.</param>
        private static void ApplyGeneratedValues(BaseEntity entity, Dictionary<string, object?> values)
        {
            foreach (var prop in EntityMetadata.For(entity.GetType()).GeneratedProperties)
            {
                if (EntityMapping.CanWriteColumn(prop) && values.TryGetValue(prop.Name, out var value))
                    ValueConverter.AssignColumn(entity, prop, value);
            }
        }

        /// <summary>
        /// Reloads an entity's properties from the database and re-snapshots it,
        /// discarding any in-memory changes. If the row no longer exists,
        /// nothing is changed.
        /// </summary>
        /// <param name="entity">The entity to refresh.</param>
        public void Refresh(BaseEntity entity)
        {
            ThrowIfDisposed();
            if (entity is null) throw new ArgumentNullException(nameof(entity));

            using var lease = UseConnection();
            using var cmd = CreateCommand();
            var whereClause = BuildRowWhereClause(entity, cmd);
            cmd.CommandText = $"SELECT * FROM {GetTableName(entity.GetType())} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                var columnProps = ResolveColumnProperties(reader, entity.GetType());
                MapRow(reader, entity, columnProps);
                entity.TakeSnapshot();
            }
        }

        /// <summary>
        /// Reconciles an entity with the row now in the database, in the way
        /// the mode says: keep the entity's current values, keep only the
        /// values it has changed, or overwrite everything. In every mode the
        /// entity's record of what the database holds is brought up to date,
        /// so the next <see cref="SubmitChanges()"/> checks against the
        /// current row. Mirrors LINQ-to-SQL's DataContext.Refresh.
        /// </summary>
        /// <param name="mode">How the entity's current values are reconciled.</param>
        /// <param name="entity">The entity to refresh.</param>
        /// <exception cref="InvalidOperationException">The entity's row no longer exists.</exception>
        public void Refresh(RefreshMode mode, BaseEntity entity)
        {
            ThrowIfDisposed();
            if (entity is null) throw new ArgumentNullException(nameof(entity));

            var databaseValues = ReadDatabaseValues(entity);
            if (databaseValues is null)
                throw new InvalidOperationException(
                    $"Unable to refresh this {entity.GetType().Name}: its row no longer exists in the database.");

            entity.ApplyDatabaseValues(mode, databaseValues);
        }

        /// <summary>Reconciles several entities with the database. See <see cref="Refresh(RefreshMode, BaseEntity)"/>.</summary>
        /// <param name="mode">How each entity's current values are reconciled.</param>
        /// <param name="entities">The entities to refresh.</param>
        /// <exception cref="InvalidOperationException">An entity's row no longer exists.</exception>
        public void Refresh(RefreshMode mode, params BaseEntity[] entities) =>
            Refresh(mode, (IEnumerable<BaseEntity>)entities);

        /// <summary>Reconciles several entities with the database. See <see cref="Refresh(RefreshMode, BaseEntity)"/>.</summary>
        /// <param name="mode">How each entity's current values are reconciled.</param>
        /// <param name="entities">The entities to refresh.</param>
        /// <exception cref="InvalidOperationException">An entity's row no longer exists.</exception>
        public void Refresh(RefreshMode mode, IEnumerable<BaseEntity> entities)
        {
            if (entities is null) throw new ArgumentNullException(nameof(entities));

            foreach (var entity in entities.ToList())
                Refresh(mode, entity);
        }

        /// <summary>
        /// Reads an entity's row as it is in the database now, without
        /// touching the entity: each column's value, by property name,
        /// converted to the property's type. Returns null if the row no
        /// longer exists. A tracked entity's row is found by the key it was
        /// loaded with.
        /// </summary>
        /// <param name="entity">The entity whose row is wanted.</param>
        internal Dictionary<string, object?>? ReadDatabaseValues(BaseEntity entity)
        {
            ThrowIfDisposed();

            using var lease = UseConnection();
            using var cmd = CreateCommand();
            var whereClause = BuildRowWhereClause(entity, cmd);
            cmd.CommandText = $"SELECT * FROM {GetTableName(entity.GetType())} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;

            var columnProps = ResolveColumnProperties(reader, entity.GetType());
            var values = new Dictionary<string, object?>();

            for (int i = 0; i < columnProps.Length; i++)
            {
                var prop = columnProps[i];
                if (prop is null) continue;

                if (reader.IsDBNull(i))
                {
                    if (!CanHoldNull(prop.PropertyType))
                        throw NullInNonNullableColumn(reader.GetName(i), entity, prop);

                    values[prop.Name] = null;
                    continue;
                }

                values[prop.Name] = ValueConverter.ConvertValue(reader.GetValue(i), prop.PropertyType);
            }

            return values;
        }

        /// <summary>
        /// Drops an entity from this context altogether - tracking, identity
        /// map and any pending delete - because its row is known to be gone.
        /// Used when a conflict on a deleted row is resolved: there is nothing
        /// left to update or delete.
        /// </summary>
        /// <param name="entity">The entity to stop tracking.</param>
        internal void StopTracking(BaseEntity entity)
        {
            if (_deleteSet.Remove(entity))
                _deletes.Remove(entity);

            if (_trackedSet.Remove(entity))
                _tracked.Remove(entity);

            RemoveFromIdentityMap(entity);
        }

        // ------------------------------------------------------------------------------
        // Transactions
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Begins an explicit database transaction. All subsequent operations
        /// will participate in this transaction until <see cref="Commit"/> or
        /// <see cref="Rollback"/> is called. The connection is opened if
        /// necessary and stays open for as long as the transaction does.
        /// </summary>
        /// <exception cref="InvalidOperationException">A transaction is already active.</exception>
        public void BeginTransaction()
        {
            ThrowIfDisposed();

            if (_transaction is not null)
                throw new InvalidOperationException("A transaction is already active on this DataContext.");

            // The lease opens the connection; once _transaction is set, the
            // connection is kept open when the lease ends.
            using var lease = UseConnection();

            _transaction = _conn.BeginTransaction();
            _ownsTransaction = true;
        }

        /// <summary>
        /// Commits the active explicit transaction and releases it. If the
        /// commit itself fails the transaction is still released, so a
        /// following <see cref="Rollback"/> is a harmless no-op. A connection
        /// this context opened for the transaction is closed again.
        /// </summary>
        public void Commit()
        {
            var tx = _transaction;
            bool owned = _ownsTransaction;
            _transaction = null;
            _ownsTransaction = false;

            try
            {
                tx?.Commit();
            }
            finally
            {
                // A transaction the caller assigned is the caller's to dispose.
                if (owned) tx?.Dispose();
                CloseConnectionIfIdle();
            }
        }

        /// <summary>
        /// Rolls back the active explicit transaction and releases it. A
        /// connection this context opened for the transaction is closed again.
        /// </summary>
        public void Rollback()
        {
            var tx = _transaction;
            bool owned = _ownsTransaction;
            _transaction = null;
            _ownsTransaction = false;

            try
            {
                tx?.Rollback();
            }
            finally
            {
                if (owned) tx?.Dispose();
                CloseConnectionIfIdle();
            }
        }

        /// <summary>
        /// Disposes a transaction this context began and, depending on
        /// ownership, closes or disposes the underlying connection (see the
        /// IDbConnection constructor). A transaction that was assigned to
        /// <see cref="Transaction"/>, and a connection that was supplied
        /// already open, are left to the caller.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the context's resources, as LINQ to SQL's
        /// DataContext.Dispose(bool) does. Override it to release resources of
        /// a derived context, and call the base method.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>; false from a finalizer, when nothing managed may be touched.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;

                if (_ownsTransaction)
                    _transaction?.Dispose();

                _transaction = null;
                _ownsTransaction = false;

                if (_ownsConnection)
                    _conn.Dispose();
                else if (_autoClose && _conn.State != ConnectionState.Closed)
                    _conn.Close();

                _autoClose = false;
            }
        }

        /// <summary>
        /// Creates an <see cref="IDbCommand"/> bound to the current connection
        /// and active transaction (the explicit one, or the one
        /// <see cref="SubmitChanges()"/> is running inside).
        /// </summary>
        private IDbCommand CreateCommand()
        {
            ThrowIfDisposed();

            var cmd = _conn.CreateCommand();
            cmd.Transaction = _transaction ?? _autoTransaction;

            if (_commandTimeout is not null)
                cmd.CommandTimeout = _commandTimeout.Value;

            return cmd;
        }

        // ------------------------------------------------------------------------------
        // SQL generation
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Builds a "Col1 = @key_Col1 AND Col2 = @key_Col2 ..." WHERE clause
        /// from the given key column values and adds each one as a parameter
        /// on the given command. Works identically for a single-column or
        /// composite primary key - callers don't need to know which. Pass the
        /// values from <see cref="GetRowKeyValues"/>, so a tracked entity is
        /// addressed by the key it was loaded with.
        /// </summary>
        /// <param name="meta">The entity type's metadata, which maps each key property to its column.</param>
        /// <param name="keyValues">Key values, keyed by key PROPERTY name.</param>
        /// <param name="cmd">The command the parameters are added to.</param>
        private static string BuildKeyWhereClause(EntityMetadata meta, IReadOnlyDictionary<string, object?> keyValues, IDbCommand cmd)
        {
            var clauses = new List<string>();
            foreach (var kv in keyValues)
            {
                var paramName = $"@key_{kv.Key}";
                clauses.Add($"{meta.Column(kv.Key)} = {paramName}");
                AddParameter(cmd, paramName, kv.Value, meta.EffectiveKeyProperties.FirstOrDefault(p => p.Name == kv.Key));
            }
            return string.Join(" AND ", clauses);
        }

        /// <summary>
        /// The WHERE clause that addresses one entity's row by its key - the
        /// key it was loaded with, for a tracked entity (see
        /// <see cref="GetRowKeyValues"/>).
        /// </summary>
        /// <param name="entity">The entity whose row is addressed.</param>
        /// <param name="cmd">The command the parameters are added to.</param>
        private string BuildRowWhereClause(BaseEntity entity, IDbCommand cmd) =>
            BuildKeyWhereClause(EntityMetadata.For(entity.GetType()), GetRowKeyValues(entity), cmd);

        /// <summary>
        /// Extends a WHERE clause with the optimistic-concurrency conditions
        /// for an UPDATE or DELETE of a tracked entity: for every column that
        /// has to be checked (see BaseEntity.GetUpdateCheckValues),
        /// "Col = @concurrency_Col" with the column's LAST-LOADED value - not
        /// its current value, since the point is to verify the database still
        /// has what was originally read - or "Col IS NULL" when that value was
        /// NULL. Returns the clause unchanged if nothing has to be checked, or
        /// if this context does not track the entity (it then has no record
        /// of what the row held).
        /// </summary>
        /// <param name="entity">The entity being updated or deleted.</param>
        /// <param name="cmd">The command the parameters are added to.</param>
        /// <param name="whereClause">The key WHERE clause to extend.</param>
        private string AppendUpdateCheck(BaseEntity entity, IDbCommand cmd, string whereClause)
        {
            if (!_trackedSet.Contains(entity))
                return whereClause;

            var checks = entity.GetUpdateCheckValues();
            if (checks.Count == 0)
                return whereClause;

            var clauses = new List<string> { whereClause };
            foreach (var check in checks)
            {
                var column = EntityMetadata.For(entity.GetType()).Column(check.Key);

                if (check.Value is null)
                {
                    clauses.Add($"{column} IS NULL");
                    continue;
                }

                var paramName = $"@concurrency_{check.Key.Name}";
                clauses.Add($"{column} = {paramName}");
                AddParameter(cmd, paramName, check.Value, check.Key);
            }

            return string.Join(" AND ", clauses);
        }

        /// <summary>
        /// A sentence to add to a conflict message when a DateTime column took
        /// part in the concurrency check without a [Column(TypeName)]: such a
        /// value is sent as datetime2, so for a SQL Server datetime or
        /// smalldatetime column it can fail to match what the column holds,
        /// and the statement then looks like a conflict although nobody
        /// changed the row. The sentence names those columns. Returns an empty
        /// string when there are none, so the message is left as it was.
        /// </summary>
        /// <param name="entities">The entities whose statements affected no row.</param>
        private static string DateTimeConflictHint(IEnumerable<BaseEntity> entities)
        {
            var columns = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var entity in entities)
            {
                foreach (var check in entity.GetUpdateCheckValues())
                {
                    var type = Nullable.GetUnderlyingType(check.Key.PropertyType) ?? check.Key.PropertyType;
                    if (check.Value is not null && type == typeof(DateTime) && EntityMapping.GetDbType(check.Key) is null)
                        columns.Add($"{entity.GetType().Name}.{check.Key.Name}");
                }
            }

            return columns.Count == 0
                ? ""
                : " If no one else changed the row, the cause may be a DateTime column that is a SQL Server datetime or " +
                  "smalldatetime: it is compared as datetime2 unless the property has [Column(TypeName = \"datetime\")]. " +
                  $"DateTime columns checked: {string.Join(", ", columns)}.";
        }

        /// <summary>
        /// True if the entity's row still exists in the database. Used after a
        /// DELETE that affected no row, to tell "someone changed it" (a
        /// conflict) from "it is already gone" (nothing left to do).
        /// </summary>
        /// <param name="entity">The entity whose row is looked for.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private bool RowExists(BaseEntity entity, IDbTransaction? tx)
        {
            using var cmd = CreateCommand();
            cmd.Transaction = tx;

            var whereClause = BuildRowWhereClause(entity, cmd);
            cmd.CommandText = $"SELECT COUNT(*) FROM {GetTableName(entity.GetType())} WHERE {whereClause}";
            cmd.CommandType = CommandType.Text;

            LogCommand(cmd);
            return ConvertScalar<long>(cmd.ExecuteScalar()) > 0;
        }

        /// <summary>
        /// Builds and executes an INSERT statement for the given entity.
        ///
        /// A single-column key is only treated as database-generated (excluded
        /// from the INSERT column list, with the value read back afterward via
        /// <see cref="GetGeneratedKeySql"/>) when EntityMapping.IsDatabaseGenerated
        /// says so: [DatabaseGenerated(Identity/Computed)] means generated,
        /// [DatabaseGenerated(None)] means supplied by the caller, and with no
        /// [DatabaseGenerated] an integral [Key] is assumed to be an identity
        /// (the EF convention). An entity with no [Key] attribute at all also
        /// defaults to generated, preserving the original always-generated
        /// assumption for whatever single-column, dbo-convention tables it
        /// already worked against.
        ///
        /// Without the read-back, a newly-inserted entity's key stays whatever
        /// it was before insert (typically 0/default), which breaks anything
        /// relying on it afterward (e.g. a dependent entity's FK column that
        /// should now point at the real generated key).
        ///
        /// A natural (manually-assigned) single-column key - [Key] with
        /// [DatabaseGenerated(DatabaseGeneratedOption.None)], or a non-integral
        /// key type - is included as an explicit value instead, with no
        /// read-back, since nothing will generate it for the caller.
        ///
        /// A composite key (2+ columns) is never treated as generated: SQL
        /// Server only allows one IDENTITY column per table, and a composite
        /// PK is essentially always made up of explicitly-supplied values
        /// (e.g. two FK columns on a junction row) - so every key column is
        /// included as an explicit value, and there's no read-back step.
        /// </summary>
        /// <param name="entity">The entity to insert.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private void ExecuteInsert(BaseEntity entity, IDbTransaction? tx)
        {
            var insertProc = entity.GetType().GetCustomAttribute<InsertProcedureAttribute>();
            if (insertProc is not null)
            {
                ExecuteInsertViaProcedure(entity, insertProc.Name, tx);
                return;
            }

            using var cmd = BuildInsertCommand(entity, tx, out bool isSingleGeneratedKey, out var generatedKeyProp);

            LogCommand(cmd);

            if (!isSingleGeneratedKey)
            {
                cmd.ExecuteNonQuery();
                return;
            }

            ApplyGeneratedKey(entity, generatedKeyProp, cmd.ExecuteScalar());
        }

        /// <summary>
        /// Builds the INSERT command of an entity (followed by the read-back of its generated key, when it
        /// has one) without running it. The caller disposes the command.
        /// </summary>
        /// <param name="entity">The entity to insert.</param>
        /// <param name="tx">The transaction to execute within.</param>
        /// <param name="isSingleGeneratedKey">True if the command ends by returning the generated key.</param>
        /// <param name="generatedKeyProp">The key property the returned value belongs to, if any.</param>
        private IDbCommand BuildInsertCommand(BaseEntity entity, IDbTransaction? tx, out bool isSingleGeneratedKey, out PropertyInfo? generatedKeyProp)
        {
            var props = GetInsertParameterProperties(entity, out isSingleGeneratedKey, out generatedKeyProp);
            var meta = EntityMetadata.For(entity.GetType());
            var table = meta.TableName;

            var insert = props.Count == 0
                ? $"INSERT INTO {table} DEFAULT VALUES"
                : $"INSERT INTO {table} ({string.Join(", ", props.Select(p => meta.Column(p)))}) " +
                  $"VALUES ({string.Join(", ", props.Select(p => $"@{p.Name}"))})";

            var sql = isSingleGeneratedKey
                ? $"{insert}; {GetGeneratedKeySql()};"
                : $"{insert};";

            var cmd = CreateCommand();
            try
            {
                cmd.Transaction = tx;
                cmd.CommandText = sql;

                foreach (var prop in props)
                    AddParameter(cmd, $"@{prop.Name}", prop.GetValue(entity), prop);

                return cmd;
            }
            catch
            {
                cmd.Dispose();
                throw;
            }
        }

        /// <summary>Writes the key the database generated for an INSERT into the entity.</summary>
        /// <param name="entity">The entity that was inserted.</param>
        /// <param name="generatedKeyProp">Its generated key property, if any.</param>
        /// <param name="result">What the key read-back returned.</param>
        private static void ApplyGeneratedKey(BaseEntity entity, PropertyInfo? generatedKeyProp, object? result)
        {
            // NULL means this column has no identity constraint after all,
            // despite being treated as generated - nothing to read back, entity
            // already has whatever value the caller set.
            if (result is null || result is DBNull) return;

            if (generatedKeyProp is not null && EntityMapping.CanWriteColumn(generatedKeyProp))
                ValueConverter.AssignColumn(entity, generatedKeyProp, result);
        }

        /// <summary>
        /// Determines which properties belong in an INSERT's column/parameter
        /// list, and (for the direct-SQL path) whether the generated key should
        /// be read back afterward - shared by both ExecuteInsert and
        /// ExecuteInsertViaProcedure so the "which columns get sent" logic
        /// lives in exactly one place.
        /// </summary>
        private static List<PropertyInfo> GetInsertParameterProperties(
            BaseEntity entity,
            out bool isSingleGeneratedKey,
            out PropertyInfo? generatedKeyProp)
        {
            var meta = EntityMetadata.For(entity.GetType());
            bool hasKeyAttribute = meta.KeyProperties.Count > 0;

            isSingleGeneratedKey = hasKeyAttribute
                ? meta.KeyProperties.Count == 1 && EntityMapping.IsDatabaseGenerated(meta.KeyProperties[0])
                : true; // no [Key] anywhere - fall back to the original always-generated assumption

            generatedKeyProp = isSingleGeneratedKey
                ? (hasKeyAttribute ? meta.KeyProperties[0] : meta.FallbackKeyProperty)
                : null;

            var props = meta.TrackedProperties.ToList();

            // TrackedProperties excludes every [Key] property (or, for an
            // entity without [Key], the fallback "{TypeName}_ID" column). Add
            // the key column(s) back as explicit, insertable values whenever
            // they're NOT database-generated.
            if (!isSingleGeneratedKey)
                props.AddRange(meta.EffectiveKeyProperties);

            return props;
        }

        /// <summary>
        /// Routes INSERT through a stored procedure instead of a generated SQL
        /// statement, per [InsertProcedure] on the entity's type. Same
        /// parameter set as the direct-SQL path (via GetInsertParameterProperties),
        /// each passed as "@{PropertyName}". For a single database-generated
        /// key, an additional output parameter named "@{KeyPropertyName}" is
        /// added so the procedure can hand the generated value back the same
        /// way the generated-key query does for the auto-generated path - the
        /// procedure itself is responsible for assigning it via an OUTPUT
        /// parameter of that exact name. The output parameter is typed to match
        /// the key property (int, bigint, ...), not sql_variant.
        /// </summary>
        private void ExecuteInsertViaProcedure(BaseEntity entity, string procedureName, IDbTransaction? tx)
        {
            var props = GetInsertParameterProperties(entity, out bool isSingleGeneratedKey, out var generatedKeyProp);

            using var cmd = CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = procedureName;
            cmd.CommandType = CommandType.StoredProcedure;

            foreach (var prop in props)
                AddParameter(cmd, $"@{prop.Name}", prop.GetValue(entity), prop);

            IDbDataParameter? outputParam = null;
            if (isSingleGeneratedKey && generatedKeyProp is not null)
            {
                outputParam = cmd.CreateParameter();
                outputParam.ParameterName = $"@{generatedKeyProp.Name}";
                outputParam.DbType = ToDbType(generatedKeyProp.PropertyType);
                outputParam.Direction = ParameterDirection.Output;
                cmd.Parameters.Add(outputParam);
            }

            LogCommand(cmd);
            cmd.ExecuteNonQuery();

            if (outputParam is not null && generatedKeyProp is not null &&
                outputParam.Value is not null && outputParam.Value is not DBNull)
            {
                ValueConverter.AssignColumn(entity, generatedKeyProp, outputParam.Value);
            }
        }

        /// <summary>Maps a CLR type to the DbType of an output parameter.</summary>
        /// <param name="type">The parameter's CLR type.</param>
        private static DbType ToDbType(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum) type = Enum.GetUnderlyingType(type);

            if (type == typeof(int)) return DbType.Int32;
            if (type == typeof(long)) return DbType.Int64;
            if (type == typeof(short)) return DbType.Int16;
            if (type == typeof(byte)) return DbType.Byte;
            if (type == typeof(bool)) return DbType.Boolean;
            if (type == typeof(decimal)) return DbType.Decimal;
            if (type == typeof(double)) return DbType.Double;
            if (type == typeof(float)) return DbType.Single;
            if (type == typeof(string)) return DbType.String;
            if (type == typeof(DateTime)) return DbType.DateTime2;
            if (type == typeof(DateTimeOffset)) return DbType.DateTimeOffset;
            if (type == typeof(TimeSpan)) return DbType.Time;
            if (type == typeof(Guid)) return DbType.Guid;
            if (type == typeof(byte[])) return DbType.Binary;

            return DbType.Object;
        }

        /// <summary>
        /// Builds and executes an UPDATE statement for the given entity,
        /// targeting only the properties that have changed since the last
        /// snapshot, matched on all of the entity's key columns plus the
        /// last-loaded value of every column that is concurrency-checked (see
        /// <see cref="AppendUpdateCheck"/>). Returns false if
        /// nothing had changed and so nothing was sent. The key is never in
        /// the SET clause, and SubmitChanges has already rejected an entity
        /// whose key was changed, so the row addressed is always the one the
        /// entity was loaded from.
        ///
        /// Throws <see cref="ChangeConflictException"/> if zero rows were
        /// affected - either the row no longer exists, or (when a
        /// concurrency token is present) someone else changed it since
        /// it was loaded. Without this check, a lost-update race - two
        /// processes loading the same row and both saving - would silently let
        /// whichever one saves last overwrite the other with no error to
        /// either side.
        /// </summary>
        /// <param name="entity">The dirty entity to update.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private bool ExecuteUpdate(BaseEntity entity, IDbTransaction? tx)
        {
            var changed = entity.GetChangedProperties().ToList();
            if (changed.Count == 0) return false;

            var updateProc = entity.GetType().GetCustomAttribute<UpdateProcedureAttribute>();
            if (updateProc is not null)
            {
                ExecuteUpdateViaProcedure(entity, changed, updateProc.Name, tx);
                return true;
            }

            using var cmd = BuildUpdateCommand(entity, changed, tx);

            LogCommand(cmd);
            int rowsAffected = cmd.ExecuteNonQuery();

            // No row matched: it has been changed, or deleted, since it was loaded.
            if (rowsAffected == 0)
                throw new ChangeConflictException();

            return true;
        }

        /// <summary>Builds the UPDATE command of an entity's changed properties without running it. The caller disposes it.</summary>
        /// <param name="entity">The dirty entity to update.</param>
        /// <param name="changed">The names of the changed properties.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private IDbCommand BuildUpdateCommand(BaseEntity entity, List<string> changed, IDbTransaction? tx)
        {
            var meta = EntityMetadata.For(entity.GetType());
            var setClause = string.Join(", ", changed.Select(p => $"{meta.Column(p)} = @{p}"));

            var cmd = CreateCommand();
            try
            {
                cmd.Transaction = tx;

                var whereClause = BuildRowWhereClause(entity, cmd);
                whereClause = AppendUpdateCheck(entity, cmd, whereClause);

                cmd.CommandText = $"UPDATE {GetTableName(entity.GetType())} " +
                                   $"SET {setClause} " +
                                   $"WHERE {whereClause}";

                foreach (var propName in changed)
                {
                    var prop = entity.GetType().GetProperty(propName)!;
                    AddParameter(cmd, $"@{propName}", prop.GetValue(entity), prop);
                }

                return cmd;
            }
            catch
            {
                cmd.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Routes UPDATE through a stored procedure instead of a generated SQL
        /// statement, per [UpdateProcedure] on the entity's type. Every
        /// changed property plus every key column is passed as
        /// "@{PropertyName}".
        ///
        /// A concurrency token is NOT automatically enforced here - see
        /// UpdateProcedureAttribute's own doc comment. A ChangeConflictException
        /// is still thrown if the procedure itself reports zero rows affected.
        /// </summary>
        private void ExecuteUpdateViaProcedure(BaseEntity entity, List<string> changed, string procedureName, IDbTransaction? tx)
        {
            using var cmd = CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = procedureName;
            cmd.CommandType = CommandType.StoredProcedure;

            foreach (var propName in changed)
            {
                var property = entity.GetType().GetProperty(propName)!;
                AddParameter(cmd, $"@{propName}", property.GetValue(entity), property);
            }

            foreach (var kv in GetRowKeyValues(entity))
                AddParameter(cmd, $"@{kv.Key}", kv.Value);

            LogCommand(cmd);
            int rowsAffected = cmd.ExecuteNonQuery();

            if (rowsAffected == 0)
                throw new ChangeConflictException();
        }

        /// <summary>
        /// Builds and executes a DELETE statement for the given entity,
        /// matching on all of the entity's key columns plus the last-loaded
        /// value of every column that is concurrency-checked (see
        /// <see cref="AppendUpdateCheck"/>). A tracked entity is matched
        /// on the key it was loaded with, so the row deleted is the one that
        /// was loaded even if a key property has been changed since.
        ///
        /// If zero rows were affected and the row still exists, someone has
        /// changed it since it was loaded: <see cref="ChangeConflictException"/>
        /// is thrown. If the row is simply gone, there is nothing left to
        /// delete and that is not an error - as in LINQ to SQL.
        /// </summary>
        /// <param name="entity">The entity to delete.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private void ExecuteDelete(BaseEntity entity, IDbTransaction? tx)
        {
            var deleteProc = entity.GetType().GetCustomAttribute<DeleteProcedureAttribute>();
            if (deleteProc is not null)
            {
                ExecuteDeleteViaProcedure(entity, deleteProc.Name, tx);
                return;
            }

            using var cmd = BuildDeleteCommand(entity, tx);

            LogCommand(cmd);
            int rowsAffected = cmd.ExecuteNonQuery();

            if (rowsAffected == 0 && RowExists(entity, tx))
                throw new ChangeConflictException();
        }

        /// <summary>Builds the DELETE command of an entity without running it. The caller disposes it.</summary>
        /// <param name="entity">The entity to delete.</param>
        /// <param name="tx">The transaction to execute within.</param>
        private IDbCommand BuildDeleteCommand(BaseEntity entity, IDbTransaction? tx)
        {
            var cmd = CreateCommand();
            try
            {
                cmd.Transaction = tx;

                var whereClause = BuildRowWhereClause(entity, cmd);
                whereClause = AppendUpdateCheck(entity, cmd, whereClause);
                cmd.CommandText = $"DELETE FROM {GetTableName(entity.GetType())} WHERE {whereClause}";

                return cmd;
            }
            catch
            {
                cmd.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Routes DELETE through a stored procedure instead of a generated SQL
        /// statement, per [DeleteProcedure] on the entity's type. Every key
        /// column is passed as "@{PropertyName}".
        ///
        /// Same concurrency caveat as ExecuteUpdateViaProcedure: enforcement is
        /// up to the procedure. A ChangeConflictException is still thrown if
        /// the procedure reports zero rows affected while the row still
        /// exists.
        /// </summary>
        private void ExecuteDeleteViaProcedure(BaseEntity entity, string procedureName, IDbTransaction? tx)
        {
            using var cmd = CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = procedureName;
            cmd.CommandType = CommandType.StoredProcedure;

            foreach (var kv in GetRowKeyValues(entity))
                AddParameter(cmd, $"@{kv.Key}", kv.Value);

            LogCommand(cmd);
            int rowsAffected = cmd.ExecuteNonQuery();

            if (rowsAffected == 0 && RowExists(entity, tx))
                throw new ChangeConflictException();
        }

        // ------------------------------------------------------------------------------
        // Row mapping
        // ------------------------------------------------------------------------------

        /// <summary>Normalises a result-set column name: '.', ' ' and '-' become '_'.</summary>
        private static string SanitizeColumnName(string columnName) =>
            columnName.Replace('.', '_').Replace(' ', '_').Replace('-', '_');

        /// <summary>
        /// Works out, once per result set, which entity property each column
        /// maps to (null for a column the entity has no property for).
        /// </summary>
        private static PropertyInfo?[] ResolveColumnProperties(IDataRecord record, Type entityType) =>
            ResolveColumnPropertiesInRange(record, entityType, 0, record.FieldCount);

        /// <summary>
        /// As <see cref="ResolveColumnProperties"/>, but only for the columns
        /// [<paramref name="start"/>, <paramref name="end"/>) - one entity's
        /// block of a joined result set. Every other column maps to nothing.
        /// </summary>
        /// <param name="record">The result set.</param>
        /// <param name="entityType">The entity type.</param>
        /// <param name="start">The first column of the block.</param>
        /// <param name="end">One past the last column of the block.</param>
        private static PropertyInfo?[] ResolveColumnPropertiesInRange(IDataRecord record, Type entityType, int start, int end)
        {
            var props = new PropertyInfo?[record.FieldCount];
            for (int i = start; i < end; i++)
                props[i] = FindColumnProperty(entityType, record.GetName(i));
            return props;
        }

        /// <summary>
        /// The reader ordinals of the entity's key column(s), or null if the
        /// result set does not contain ALL of them (or the entity has no key).
        /// A result set without the key column - a partial projection, a
        /// join, a report query - cannot be matched to an identity, so its
        /// rows are never deduplicated.
        /// </summary>
        private static int[]? ResolveKeyOrdinals(PropertyInfo?[] columnProps, EntityMetadata meta)
        {
            var keyProps = meta.EffectiveKeyProperties;
            if (keyProps.Count == 0) return null;

            var ordinals = new int[keyProps.Count];
            for (int k = 0; k < ordinals.Length; k++)
            {
                ordinals[k] = Array.IndexOf(columnProps, keyProps[k]);
                if (ordinals[k] < 0) return null;
            }

            return ordinals;
        }

        /// <summary>
        /// Copies the reader's current row onto an entity, converting each
        /// value to its property's type.
        ///
        /// A NULL column is always written through as null - for an entity
        /// that was just created as much as for one being refreshed - so a
        /// value the property was initialised with in code (<c>= ""</c>,
        /// <c>= Guid.Empty</c>) never stands in for a NULL the database
        /// actually holds. This is what LINQ to SQL does.
        ///
        /// A NULL cannot be stored in a non-nullable value type (<c>int</c>,
        /// <c>bool</c>, <c>DateTime</c>, ...), so that case throws instead of
        /// quietly loading default(T) - again as LINQ to SQL does. Declare
        /// the property as Nullable&lt;T&gt; when the column allows NULL.
        /// </summary>
        /// <param name="record">The reader, positioned on the row to copy.</param>
        /// <param name="entity">The entity the row is copied onto.</param>
        /// <param name="columnProps">The property each column maps to (see <see cref="ResolveColumnProperties"/>).</param>
        /// <exception cref="InvalidOperationException">A NULL column maps to a non-nullable value-type property.</exception>
        private static void MapRow(IDataRecord record, BaseEntity entity, PropertyInfo?[] columnProps)
        {
            for (int i = 0; i < columnProps.Length; i++)
            {
                var prop = columnProps[i];
                if (prop is null) continue;

                if (record.IsDBNull(i))
                {
                    if (!CanHoldNull(prop.PropertyType))
                        throw NullInNonNullableColumn(record.GetName(i), entity, prop);

                    EntityMapping.WriteColumn(entity, prop, null);
                    continue;
                }

                ValueConverter.AssignColumn(entity, prop, record.GetValue(i));
            }
        }

        /// <summary>
        /// True if a property of the given type can be set to null: a
        /// reference type, or a Nullable&lt;T&gt;.
        /// </summary>
        /// <param name="type">The property type to test.</param>
        private static bool CanHoldNull(Type type) =>
            !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

        /// <summary>
        /// Builds the exception for a NULL column that maps to a property
        /// which cannot hold null.
        /// </summary>
        /// <param name="columnName">The result-set column that is NULL.</param>
        /// <param name="entity">The entity being loaded.</param>
        /// <param name="prop">The property the column maps to.</param>
        private static InvalidOperationException NullInNonNullableColumn(string columnName, BaseEntity entity, PropertyInfo prop) =>
            new InvalidOperationException(
                $"Column '{columnName}' is NULL, but {entity.GetType().Name}.{prop.Name} is of type " +
                $"{prop.PropertyType.Name}, a non-nullable value type. Declare the property as " +
                $"{prop.PropertyType.Name}? if the column allows NULL.");

        /// <summary>
        /// Finds the property a result-set column should be written to: a
        /// public, writable instance property whose name matches the column
        /// name, ignoring case. Only writable properties are considered, so a
        /// getter-only member (a computed alias, for example) can never be
        /// chosen over the real column property. If more than one writable
        /// property matches ignoring case, the one whose name matches the
        /// column exactly wins.
        ///
        /// The property also has to be one that can hold a column value (see
        /// EntityMapping.IsLoadableProperty): a navigation, a collection or
        /// any other non-scalar property is never chosen, even if a column
        /// happens to share its name. A [NotMapped] scalar property IS chosen,
        /// so a query can return an extra computed column into it.
        ///
        /// This replaces Type.GetProperty(name, IgnoreCase), which throws
        /// <see cref="AmbiguousMatchException"/> as soon as two properties
        /// differ only by case (e.g. "ID" and "Id").
        /// </summary>
        /// <param name="entityType">The entity type being mapped.</param>
        /// <param name="columnName">The result-set column name, as the database returned it.</param>
        /// <returns>The matching property, or null if the entity has none.</returns>
        private static PropertyInfo? FindColumnProperty(Type entityType, string columnName) =>
            _columnPropertyCache.GetOrAdd((entityType, columnName), key =>
            {
                var candidates = key.EntityType
                    .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => EntityMapping.IsLoadableProperty(p) && EntityMapping.CanWriteColumn(p))
                    .ToList();

                // The column each property maps to: [Column("name")], or the property name.
                var byColumn = candidates
                    .Where(p => string.Equals(EntityMapping.GetColumnName(p), key.ColumnName, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(p => string.Equals(EntityMapping.GetColumnName(p), key.ColumnName, StringComparison.Ordinal))
                    .FirstOrDefault();

                if (byColumn is not null)
                    return byColumn;

                // A column name that is not a valid C# name ("Unit Price"), matched
                // to a property without [Column("name")] once '.', ' ' and '-' become '_'.
                var sanitized = SanitizeColumnName(key.ColumnName);
                return candidates
                    .Where(p => !EntityMapping.HasExplicitColumnName(p) &&
                                string.Equals(p.Name, sanitized, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(p => string.Equals(p.Name, sanitized, StringComparison.Ordinal))
                    .FirstOrDefault();
            });

        /// <summary>
        /// Caches <see cref="FindPropertyByName"/>.
        /// </summary>
        private static readonly ConcurrentDictionary<(Type EntityType, string PropertyName), PropertyInfo?> _propertyByNameCache = new();

        /// <summary>
        /// Finds a public, writable instance property by its exact PROPERTY
        /// name - not by column name. Used for the scalar FK property a
        /// [ForeignKey] attribute names, which is a property name whatever
        /// column it maps to.
        /// </summary>
        /// <param name="entityType">The entity type.</param>
        /// <param name="propertyName">The property name.</param>
        private static PropertyInfo? FindPropertyByName(Type entityType, string propertyName) =>
            _propertyByNameCache.GetOrAdd((entityType, propertyName), key =>
                key.EntityType
                   .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                   .FirstOrDefault(p => p.Name == key.PropertyName && EntityMapping.CanWriteColumn(p)));

        /// <summary>
        /// Adds a named parameter to a command in a provider-neutral way - the
        /// IDbCommand equivalent of SqlParameterCollection.AddWithValue. A C#
        /// null becomes <see cref="DBNull"/>, an enum is sent as its
        /// underlying integer.
        ///
        /// The parameter's type is normally inferred from the value, with two
        /// exceptions. A column whose property carries [Column(TypeName)] is
        /// sent as that type. And a DateTime is sent as datetime2 rather than
        /// the datetime a provider infers: datetime keeps only about 3 ms of
        /// precision, so a value read from a datetime2 column would no longer
        /// equal that column when sent back - which matters now that an
        /// UPDATE compares every column with the value that was loaded. For a
        /// legacy datetime column, mark the property
        /// [Column(TypeName = "datetime")].
        /// </summary>
        /// <param name="cmd">The command to add the parameter to.</param>
        /// <param name="name">The parameter name, including the @.</param>
        /// <param name="value">The value to send.</param>
        /// <param name="column">The column property the value belongs to, if it is a column value.</param>
        private static void AddParameter(IDbCommand cmd, string name, object? value, PropertyInfo? column = null)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;

            // An enum stored in a text column is written as its name, as in LINQ to SQL.
            p.Value = value is Enum && column is not null && EntityMapping.IsEnumStoredAsString(column)
                ? value.ToString()!
                : ValueConverter.ToParameterValue(value);

            var columnType = column is null ? null : EntityMapping.GetDbType(column);
            if (columnType is not null)
                p.DbType = columnType.Value;
            else if (p.Value is DateTime)
                p.DbType = DbType.DateTime2;

            cmd.Parameters.Add(p);
        }

        /// <summary>
        /// Maps an anonymous parameter object to <see cref="IDataParameter"/> entries
        /// on the given command, prefixing each property name with <c>@</c>.
        /// A property holding an <see cref="OutputParameter{T}"/> becomes an
        /// OUTPUT (or INPUT/OUTPUT) parameter; those are returned, so their
        /// values can be read back with <see cref="ReadOutputParameters"/>
        /// once the command has run.
        /// </summary>
        /// <param name="cmd">The command to add parameters to.</param>
        /// <param name="parameters">Anonymous object whose properties become SQL parameters.</param>
        private static List<(IOutputParameter Output, IDataParameter Parameter)> AddParameters(IDbCommand cmd, object parameters)
        {
            var outputs = NoOutputs();

            foreach (var prop in parameters.GetType().GetProperties())
            {
                var value = prop.GetValue(parameters);

                if (value is IOutputParameter output)
                {
                    var p = cmd.CreateParameter();
                    p.ParameterName = $"@{prop.Name}";
                    p.Direction = output.IsInputOutput ? ParameterDirection.InputOutput : ParameterDirection.Output;
                    p.DbType = ToDbType(output.ValueType);

                    var underlying = Nullable.GetUnderlyingType(output.ValueType) ?? output.ValueType;
                    if (output.Size != 0)
                        p.Size = output.Size;
                    else if (underlying == typeof(string) || underlying == typeof(byte[]))
                        p.Size = -1;    // (n)varchar(max) / varbinary(max): any length fits

                    p.Value = output.IsInputOutput ? ValueConverter.ToParameterValue(output.InputValue) : DBNull.Value;
                    cmd.Parameters.Add(p);

                    outputs.Add((output, p));
                    continue;
                }

                AddParameter(cmd, $"@{prop.Name}", value);
            }

            return outputs;
        }

        /// <summary>An empty list of OUTPUT parameters.</summary>
        private static List<(IOutputParameter Output, IDataParameter Parameter)> NoOutputs() => new();

        /// <summary>
        /// Copies each OUTPUT parameter's value, after the command has run,
        /// into the <see cref="OutputParameter{T}"/> the caller passed.
        /// </summary>
        /// <param name="outputs">The OUTPUT parameters added by <see cref="AddParameters"/>.</param>
        private static void ReadOutputParameters(List<(IOutputParameter Output, IDataParameter Parameter)> outputs)
        {
            foreach (var (output, parameter) in outputs)
                output.SetValue(parameter.Value);
        }
    }
}
