using System.ComponentModel.DataAnnotations.Schema;
using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Serios.Core
{
    /// <summary>
    /// The LINQ side of <see cref="DataContext"/>: running the queries built
    /// on <see cref="GetTable{T}"/>, deferred loading, and load options.
    /// </summary>
    public partial class DataContext
    {
        private static readonly MethodInfo CreateRangeReaderMethod =
            typeof(DataContext).GetMethod(nameof(CreateRangeReader), BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly MethodInfo LoadMatchingMethod =
            typeof(DataContext).GetMethod(nameof(LoadMatchingOf), BindingFlags.NonPublic | BindingFlags.Instance)!;

        private QueryProvider? _queryProvider;
        private bool _deferredLoadingEnabled = true;
        private DataLoadOptions? _loadOptions;

        /// <summary>The LINQ provider of this context's tables.</summary>
        internal QueryProvider LinqProvider => _queryProvider ??= new QueryProvider(this);

        /// <summary>
        /// True (the default) to load a navigation property's related rows
        /// the first time it is read. Set to false and navigation properties
        /// only hold what was loaded with them - through
        /// <see cref="LoadOptions"/>, or assigned in code - and otherwise read
        /// as null or empty, as in LINQ to SQL. Turning
        /// <see cref="ObjectTrackingEnabled"/> off turns this off too.
        ///
        /// Deferred loading works through <see cref="BaseEntity.DataContext"/>,
        /// which is null while it is off: navigation loaders written as
        /// <c>DataContext?.Find&lt;T&gt;(...)</c> then load nothing.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The value is changed after a query has returned results, or set to
        /// true while object tracking is off.
        /// </exception>
        public bool DeferredLoadingEnabled
        {
            get => _deferredLoadingEnabled;
            set
            {
                ThrowIfDisposed();

                if (_hasQueried && value != _deferredLoadingEnabled)
                    throw new InvalidOperationException(
                        "Data context options cannot be modified after results have been returned from a query.");

                if (value && !_objectTrackingEnabled)
                    throw new InvalidOperationException("Deferred loading requires object tracking to be enabled.");

                _deferredLoadingEnabled = value;
            }
        }

        /// <summary>
        /// Which related entities are loaded together with the entities a
        /// query returns (see <see cref="DataLoadOptions"/>). Set it before
        /// the first query; the options are frozen once assigned.
        /// </summary>
        /// <exception cref="InvalidOperationException">Set after a query has returned results.</exception>
        public DataLoadOptions? LoadOptions
        {
            get => _loadOptions;
            set
            {
                ThrowIfDisposed();

                if (_hasQueried)
                    throw new InvalidOperationException("Setting load options is not allowed after results have been returned from a query.");

                value?.Freeze();
                _loadOptions = value;
            }
        }

        /// <summary>
        /// Returns the command a query would run - its SQL and parameters -
        /// without running it, as LINQ to SQL's GetCommand does. The command
        /// is created on <see cref="Connection"/>; dispose it when done.
        /// </summary>
        /// <param name="query">A query built on one of this context's tables.</param>
        /// <exception cref="ArgumentException">The query does not belong to this context.</exception>
        /// <exception cref="NotSupportedException">The query cannot be translated to SQL.</exception>
        public IDbCommand GetCommand(IQueryable query)
        {
            ThrowIfDisposed();
            if (query is null) throw new ArgumentNullException(nameof(query));

            if (query.Provider is not QueryProvider provider || !ReferenceEquals(provider.Context, this))
                throw new ArgumentException("The query does not belong to this DataContext.", nameof(query));

            return CreateQueryCommand(new QueryTranslator(this).BuildCommand(query.Expression));
        }

        /// <summary>
        /// Builds one SELECT statement of a LINQ query. Override it for a
        /// database whose syntax differs from SQL Server's, chiefly for paging.
        /// The default writes <c>SELECT TOP (n)</c> for Take alone, and
        /// <c>ORDER BY ... OFFSET n ROWS FETCH NEXT m ROWS ONLY</c> (SQL Server
        /// 2012 or later) once Skip is used, ordering by <c>(SELECT NULL)</c>
        /// when the query has no ordering of its own.
        /// </summary>
        /// <param name="selectList">The SELECT list.</param>
        /// <param name="distinct">True for SELECT DISTINCT.</param>
        /// <param name="fromAndWhere">The FROM clause, with its joins, and the WHERE clause if any.</param>
        /// <param name="orderBy">The ORDER BY list, without the keywords, or null.</param>
        /// <param name="skip">The number of rows to skip (0 for none).</param>
        /// <param name="take">The maximum number of rows to return, or null for all.</param>
        /// <returns>The statement.</returns>
        protected virtual string FormatSelect(string selectList, bool distinct, string fromAndWhere, string? orderBy, int skip, int? take)
        {
            var sql = new StringBuilder("SELECT ");
            if (distinct)
                sql.Append("DISTINCT ");

            if (take is int top && skip == 0)
                sql.Append("TOP (").Append(top.ToString(CultureInfo.InvariantCulture)).Append(") ");

            sql.Append(selectList).Append(' ').Append(fromAndWhere);

            if (skip > 0)
            {
                if (orderBy is null)
                {
                    if (distinct)
                        throw new NotSupportedException("Skip after Distinct needs an OrderBy.");

                    orderBy = "(SELECT NULL)";
                }

                sql.Append(" ORDER BY ").Append(orderBy)
                   .Append(" OFFSET ").Append(skip.ToString(CultureInfo.InvariantCulture)).Append(" ROWS");

                if (take is int fetch)
                    sql.Append(" FETCH NEXT ").Append(fetch.ToString(CultureInfo.InvariantCulture)).Append(" ROWS ONLY");
            }
            else if (orderBy is not null)
            {
                sql.Append(" ORDER BY ").Append(orderBy);
            }

            return sql.ToString();
        }

        /// <summary>
        /// Writes a database function the LINQ translator uses - for a string,
        /// date or Math method in a query - in the database's own syntax.
        /// Override it, with <see cref="FormatSelect"/>, for a database other
        /// than SQL Server; call the base method for the functions whose SQL
        /// Server form also works there.
        /// </summary>
        /// <param name="function">The function.</param>
        /// <param name="arguments">The SQL of its arguments (see <see cref="SqlFunction"/> for their order).</param>
        /// <returns>The SQL of the call.</returns>
        protected virtual string FormatFunction(SqlFunction function, IReadOnlyList<string> arguments)
        {
            string A(int i) => arguments[i];

            return function switch
            {
                SqlFunction.Concat => arguments.Count == 1 ? arguments[0] : "CONCAT(" + string.Join(", ", arguments) + ")",
                SqlFunction.Length => $"LEN({A(0)})",
                SqlFunction.ToUpper => $"UPPER({A(0)})",
                SqlFunction.ToLower => $"LOWER({A(0)})",
                SqlFunction.Trim => $"LTRIM(RTRIM({A(0)}))",
                SqlFunction.TrimStart => $"LTRIM({A(0)})",
                SqlFunction.TrimEnd => $"RTRIM({A(0)})",
                SqlFunction.Substring => arguments.Count > 2
                    ? $"SUBSTRING({A(0)}, ({A(1)}) + 1, {A(2)})"
                    : $"SUBSTRING({A(0)}, ({A(1)}) + 1, 2147483647)",
                SqlFunction.IndexOf => $"(CHARINDEX({A(1)}, {A(0)}) - 1)",
                SqlFunction.Replace => $"REPLACE({A(0)}, {A(1)}, {A(2)})",
                SqlFunction.Year => $"DATEPART(year, {A(0)})",
                SqlFunction.Month => $"DATEPART(month, {A(0)})",
                SqlFunction.Day => $"DATEPART(day, {A(0)})",
                SqlFunction.Hour => $"DATEPART(hour, {A(0)})",
                SqlFunction.Minute => $"DATEPART(minute, {A(0)})",
                SqlFunction.Second => $"DATEPART(second, {A(0)})",
                SqlFunction.Millisecond => $"DATEPART(millisecond, {A(0)})",
                SqlFunction.DayOfYear => $"DATEPART(dayofyear, {A(0)})",
                SqlFunction.Date => $"CONVERT(DATE, {A(0)})",
                SqlFunction.AddYears => $"DATEADD(year, {A(1)}, {A(0)})",
                SqlFunction.AddMonths => $"DATEADD(month, {A(1)}, {A(0)})",
                SqlFunction.AddDays => $"DATEADD(day, {A(1)}, {A(0)})",
                SqlFunction.AddHours => $"DATEADD(hour, {A(1)}, {A(0)})",
                SqlFunction.AddMinutes => $"DATEADD(minute, {A(1)}, {A(0)})",
                SqlFunction.AddSeconds => $"DATEADD(second, {A(1)}, {A(0)})",
                SqlFunction.Abs => $"ABS({A(0)})",
                SqlFunction.Round => $"ROUND({A(0)}, {A(1)})",
                SqlFunction.Floor => $"FLOOR({A(0)})",
                SqlFunction.Ceiling => $"CEILING({A(0)})",
                SqlFunction.Sqrt => $"SQRT({A(0)})",
                SqlFunction.Power => $"POWER({A(0)}, {A(1)})",
                SqlFunction.Sign => $"SIGN({A(0)})",
                SqlFunction.Now => "GETDATE()",
                SqlFunction.UtcNow => "GETUTCDATE()",
                SqlFunction.Today => "CONVERT(DATETIME, CONVERT(DATE, GETDATE()))",
                SqlFunction.DayOfWeek => $"((DATEPART(weekday, {A(0)}) + @@DATEFIRST + 6) % 7)",
                SqlFunction.TimeOfDay => $"CONVERT(TIME, {A(0)})",
                SqlFunction.AddMilliseconds => $"DATEADD(millisecond, {A(1)}, {A(0)})",
                SqlFunction.DateDiffYear => $"DATEDIFF(year, {A(0)}, {A(1)})",
                SqlFunction.DateDiffMonth => $"DATEDIFF(month, {A(0)}, {A(1)})",
                SqlFunction.DateDiffDay => $"DATEDIFF(day, {A(0)}, {A(1)})",
                SqlFunction.DateDiffHour => $"DATEDIFF(hour, {A(0)}, {A(1)})",
                SqlFunction.DateDiffMinute => $"DATEDIFF(minute, {A(0)}, {A(1)})",
                SqlFunction.DateDiffSecond => $"DATEDIFF(second, {A(0)}, {A(1)})",
                SqlFunction.DateDiffMillisecond => $"DATEDIFF(millisecond, {A(0)}, {A(1)})",
                SqlFunction.DateDiffMicrosecond => $"DATEDIFF(microsecond, {A(0)}, {A(1)})",
                SqlFunction.DateDiffNanosecond => $"DATEDIFF(nanosecond, {A(0)}, {A(1)})",
                SqlFunction.DateTimeDifference =>
                    $"(CAST(DATEDIFF(second, {A(1)}, {A(0)}) AS BIGINT) * 1000 + DATEPART(millisecond, {A(0)}) - DATEPART(millisecond, {A(1)}))",
                SqlFunction.LastIndexOf =>
                    $"(CASE WHEN CHARINDEX({A(1)}, {A(0)}) = 0 THEN -1 ELSE LEN({A(0)}) - CHARINDEX(REVERSE({A(1)}), REVERSE({A(0)})) - LEN({A(1)}) + 1 END)",
                SqlFunction.IndexOfFrom => $"(CHARINDEX({A(1)}, {A(0)}, ({A(2)}) + 1) - 1)",
                SqlFunction.PadLeft => $"(CASE WHEN LEN({A(0)}) >= {A(1)} THEN {A(0)} ELSE RIGHT(REPLICATE({A(2)}, {A(1)}) + {A(0)}, {A(1)}) END)",
                SqlFunction.PadRight => $"(CASE WHEN LEN({A(0)}) >= {A(1)} THEN {A(0)} ELSE LEFT({A(0)} + REPLICATE({A(2)}, {A(1)}), {A(1)}) END)",
                SqlFunction.Insert => $"STUFF({A(0)}, ({A(1)}) + 1, 0, {A(2)})",
                SqlFunction.Remove => arguments.Count > 2
                    ? $"STUFF({A(0)}, ({A(1)}) + 1, {A(2)}, '')"
                    : $"LEFT({A(0)}, {A(1)})",
                SqlFunction.ToText => $"CONVERT(NVARCHAR(MAX), {A(0)})",
                SqlFunction.Cast => $"CAST({A(0)} AS {A(1)})",
                SqlFunction.Log => $"LOG({A(0)})",
                SqlFunction.Log10 => $"LOG10({A(0)})",
                SqlFunction.Exp => $"EXP({A(0)})",
                SqlFunction.Truncate => $"ROUND({A(0)}, 0, 1)",
                SqlFunction.Sin => $"SIN({A(0)})",
                SqlFunction.Cos => $"COS({A(0)})",
                SqlFunction.Tan => $"TAN({A(0)})",
                SqlFunction.Asin => $"ASIN({A(0)})",
                SqlFunction.Acos => $"ACOS({A(0)})",
                SqlFunction.Atan => $"ATAN({A(0)})",
                SqlFunction.Atan2 => $"ATN2({A(0)}, {A(1)})",
                _ => throw new NotSupportedException($"The function {function} is not supported."),
            };
        }

        /// <summary>Calls <see cref="FormatFunction"/> for the query translator.</summary>
        /// <param name="function">The function.</param>
        /// <param name="arguments">The SQL of its arguments.</param>
        internal string FormatFunctionSql(SqlFunction function, IReadOnlyList<string> arguments) =>
            FormatFunction(function, arguments);

        /// <summary>Calls <see cref="FormatSelect"/> for the query translator.</summary>
        /// <param name="selectList">The SELECT list.</param>
        /// <param name="distinct">True for SELECT DISTINCT.</param>
        /// <param name="fromAndWhere">The FROM and WHERE clauses.</param>
        /// <param name="orderBy">The ORDER BY list, or null.</param>
        /// <param name="skip">The number of rows to skip.</param>
        /// <param name="take">The maximum number of rows, or null.</param>
        internal string FormatSelectSql(string selectList, bool distinct, string fromAndWhere, string? orderBy, int skip, int? take) =>
            FormatSelect(selectList, distinct, fromAndWhere, orderBy, skip, take);

        /// <summary>Creates the command for a translated query.</summary>
        /// <param name="query">The translated query.</param>
        private IDbCommand CreateQueryCommand(QueryCommand query)
        {
            var cmd = CreateCommand();
            cmd.CommandText = query.Sql;
            cmd.CommandType = CommandType.Text;

            foreach (var parameter in query.Parameters)
                AddParameter(cmd, parameter.Key, parameter.Value);

            return cmd;
        }

        /// <summary>Runs a translated query that returns one value.</summary>
        /// <param name="query">The translated query.</param>
        internal object? ExecuteQueryScalar(QueryCommand query)
        {
            ThrowIfDisposed();

            using var cmd = CreateQueryCommand(query);
            using var lease = UseConnection();

            LogCommand(cmd);
            var result = cmd.ExecuteScalar();

            _hasQueried = true;
            return result;
        }

        /// <summary>
        /// Runs a translated query that returns rows. Every row is read before
        /// anything else is done, so load options and the projection (which
        /// may read navigation properties) never run while the reader is open.
        /// </summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="query">The translated query.</param>
        internal List<T> ReadQuery<T>(QueryCommand query)
        {
            ThrowIfDisposed();

            using var cmd = CreateQueryCommand(query);

            QueryRows<T> read;
            using (UseConnection())
            {
                LogCommand(cmd);
                using var reader = cmd.ExecuteReader();

                read = ReadQueryRows<T>(reader, query);
            }

            return FinishQuery(read, query);
        }

        /// <summary>
        /// The rows of a query as they come off the reader, before load
        /// options and the projection are applied. Which members are filled
        /// depends on whether the query has a projection plan.
        /// </summary>
        /// <typeparam name="T">The element type.</typeparam>
        private sealed class QueryRows<T>
        {
            /// <summary>The materialised elements, for a query with no projection plan.</summary>
            public List<T>? Elements;

            /// <summary>The column values and entities of each row, for a query with a plan.</summary>
            public List<(object?[] Values, BaseEntity?[] Entities)>? Rows;

            /// <summary>Every entity the rows loaded, for a query with a plan.</summary>
            public List<BaseEntity>? Loaded;
        }

        /// <summary>
        /// Reads every row of a query's result set. The reader can be the
        /// database's, or a <see cref="BufferedDataReader"/> that an async
        /// query has already filled.
        /// </summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="reader">The reader, before its first row.</param>
        /// <param name="query">The translated query.</param>
        private QueryRows<T> ReadQueryRows<T>(IDataReader reader, QueryCommand query)
        {
            if (query.Plan is null)
            {
                var read = ReadAny<T>(reader);
                return new QueryRows<T> { Elements = read as List<T> ?? read.ToList() };
            }

            var plan = query.Plan;
            var rows = new List<(object?[] Values, BaseEntity?[] Entities)>();
            var loaded = new List<BaseEntity>();

            var readers = CreateEntityReaders(reader, plan);

            while (reader.Read())
            {
                var values = new object?[plan.ColumnCount];
                for (int i = 0; i < values.Length; i++)
                    values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);

                var entities = new BaseEntity?[plan.SourceCount];
                foreach (var (source, read) in readers)
                {
                    var entity = read(reader);
                    entities[source] = entity;
                    if (entity is not null)
                        loaded.Add(entity);
                }

                rows.Add((values, entities));
            }

            _hasQueried = true;
            return new QueryRows<T> { Rows = rows, Loaded = loaded };
        }

        /// <summary>
        /// What follows reading the rows, once the reader is no longer in
        /// use: the load options (which run further queries) and the
        /// projection (which may read navigation properties).
        /// </summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="read">The rows read.</param>
        /// <param name="query">The translated query.</param>
        private List<T> FinishQuery<T>(QueryRows<T> read, QueryCommand query)
        {
            if (read.Elements is not null)
            {
                ApplyLoadOptions(read.Elements.OfType<BaseEntity>());
                return read.Elements;
            }

            ApplyLoadOptions(read.Loaded!);

            var projector = (Func<object?[], BaseEntity?[], T>)query.Plan!.Projector;
            var results = new List<T>(read.Rows!.Count);
            foreach (var (values, entities) in read.Rows)
                results.Add(projector(values, entities));

            return results;
        }

        /// <summary>
        /// For each source a projection reads as a whole entity, a function
        /// that materialises it from its block of columns - the columns
        /// between its marker column and the next marker (or the end).
        /// </summary>
        /// <param name="reader">The reader, before its first row.</param>
        /// <param name="plan">The projection's plan.</param>
        private List<(int Source, Func<IDataReader, BaseEntity> Read)> CreateEntityReaders(IDataReader reader, ProjectionPlan plan)
        {
            var markers = new HashSet<string>(
                plan.Entities.Select(e => QueryTranslator.EntityMarker(e.Source)), StringComparer.OrdinalIgnoreCase);

            var readers = new List<(int Source, Func<IDataReader, BaseEntity> Read)>();
            foreach (var (source, type) in plan.Entities)
            {
                var marker = QueryTranslator.EntityMarker(source);

                int start = -1;
                for (int i = plan.ColumnCount; i < reader.FieldCount; i++)
                {
                    if (string.Equals(reader.GetName(i), marker, StringComparison.OrdinalIgnoreCase))
                    {
                        start = i + 1;
                        break;
                    }
                }

                if (start < 0)
                    throw new InvalidOperationException($"The result set has no '{marker}' column.");

                int end = reader.FieldCount;
                for (int i = start; i < reader.FieldCount; i++)
                {
                    if (markers.Contains(reader.GetName(i)))
                    {
                        end = i;
                        break;
                    }
                }

                Func<IDataReader, BaseEntity> read;
                try
                {
                    read = (Func<IDataReader, BaseEntity>)CreateRangeReaderMethod
                        .MakeGenericMethod(type)
                        .Invoke(this, new object[] { reader, start, end })!;
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                    throw;
                }

                readers.Add((source, read));
            }

            return readers;
        }

        /// <summary>
        /// A function that materialises a <typeparamref name="T"/> from the
        /// columns [<paramref name="start"/>, <paramref name="end"/>) of each
        /// row, with the same identity map and inheritance handling as any
        /// other query.
        /// </summary>
        /// <typeparam name="T">The entity type.</typeparam>
        /// <param name="reader">The reader.</param>
        /// <param name="start">The first column of the entity's block.</param>
        /// <param name="end">One past the last column of the entity's block.</param>
        private Func<IDataReader, BaseEntity> CreateRangeReader<T>(IDataReader reader, int start, int end)
            where T : BaseEntity, new()
        {
            var meta = EntityMetadata.For(typeof(T));
            var columnProps = ResolveColumnPropertiesInRange(reader, typeof(T), start, end);
            var keyOrdinals = ObjectTrackingEnabled ? ResolveKeyOrdinals(columnProps, meta) : null;
            var rowTypes = new RowTypeResolver(reader, meta, start, end);

            // The entity a navigation property refers to is read through a LEFT OUTER
            // JOIN: no related row means NULL in every column, which reads as null.
            var keyColumns = ResolveKeyOrdinals(columnProps, meta);

            return r => keyColumns is not null && r.IsDBNull(keyColumns[0])
                ? null!
                : Materialize<T>(r, columnProps, keyOrdinals, meta, rowTypes);
        }

        // ------------------------------------------------------------------------------
        // Load options
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Loads, for entities a query has just returned, the navigation
        /// properties <see cref="LoadOptions"/> names - one query per
        /// navigation property for the whole batch, not one per entity. A
        /// reference or collection that is already loaded is left alone. The
        /// related entities go through the same path, so their own LoadWith
        /// rules apply in turn.
        /// </summary>
        /// <param name="loaded">The entities the query returned.</param>
        private void ApplyLoadOptions(IEnumerable<BaseEntity?> loaded)
        {
            var options = _loadOptions;
            if (options is null || options.IsEmpty)
                return;

            var entities = new List<BaseEntity>();
            var seen = new HashSet<BaseEntity>(ReferenceComparer.Instance);
            foreach (var entity in loaded)
            {
                if (entity is not null && seen.Add(entity))
                    entities.Add(entity);
            }

            if (entities.Count == 0)
                return;

            foreach (var (entityType, member, _) in options.Rules)
            {
                var owners = entities.Where(e => entityType.IsInstanceOfType(e)).ToList();
                if (owners.Count == 0)
                    continue;

                var meta = EntityMetadata.For(entityType);

                var reference = meta.ForeignKeys.FirstOrDefault(fk => fk.Navigation.Name == member.Name);
                if (reference is not null)
                {
                    LoadReferences(reference, owners);
                    continue;
                }

                var reverse = meta.ReverseReferences.FirstOrDefault(r => r.Navigation.Name == member.Name);
                if (reverse is not null)
                {
                    LoadReverseReferences(reverse, owners);
                    continue;
                }

                var collection = meta.Collections.FirstOrDefault(c => c.Property.Name == member.Name);
                if (collection is not null)
                    LoadCollections(collection, owners, options.GetAssociation(entityType, member.Name));
            }
        }

        /// <summary>
        /// Loads the entity a [ForeignKey] navigation property refers to, for
        /// every owner whose reference is not loaded yet, with one query.
        /// </summary>
        /// <param name="foreignKey">The navigation property.</param>
        /// <param name="owners">The entities that own it.</param>
        private void LoadReferences(ForeignKeyInfo foreignKey, List<BaseEntity> owners)
        {
            // Without the field behind the property there is no way to store
            // the value without running the setter; it loads on first use instead.
            if (!foreignKey.HasBackingField)
                return;

            var parentType = foreignKey.OtherType;
            var keyProperties = foreignKey.OtherKey;

            var pending = new List<(BaseEntity Owner, EntityKey Key)>();
            var keys = new Dictionary<EntityKey, object?[]>();

            foreach (var owner in owners)
            {
                if (foreignKey.HasLoadedValue(owner))
                    continue;

                var values = KeyValues(owner, foreignKey.ThisKey, keyProperties);

                // A NULL foreign key refers to nothing; that is known without a query.
                if (values is null)
                {
                    foreignKey.SetLoadedValue(owner, null);
                    continue;
                }

                var key = new EntityKey(parentType, values);
                pending.Add((owner, key));
                keys[key] = values;
            }

            if (pending.Count == 0)
                return;

            var parents = LoadMatching(parentType, keyProperties, keys.Values.ToList(), null);

            var byKey = new Dictionary<EntityKey, BaseEntity>();
            foreach (var parent in parents)
            {
                var values = KeyValues(parent, keyProperties, keyProperties);
                if (values is null) continue;

                var key = new EntityKey(parentType, values);
                if (!byKey.ContainsKey(key))
                    byKey[key] = parent;
            }

            foreach (var (owner, key) in pending)
                foreignKey.SetLoadedValue(owner, byKey.TryGetValue(key, out var parent) ? parent : null);
        }

        /// <summary>
        /// Loads the entity a one-to-one parent-side navigation property
        /// ([InverseProperty]) refers to - the entity whose foreign key holds
        /// the owner's key - for every owner whose reference is not loaded
        /// yet, with one query.
        /// </summary>
        /// <param name="reference">The navigation property.</param>
        /// <param name="owners">The entities that own it.</param>
        private void LoadReverseReferences(ReverseReferenceInfo reference, List<BaseEntity> owners)
        {
            if (!reference.HasBackingField)
                return;

            var childType = reference.OtherType;
            var childKey = reference.OtherKey;

            var pending = new List<(BaseEntity Owner, EntityKey Key)>();
            var keys = new Dictionary<EntityKey, object?[]>();

            foreach (var owner in owners)
            {
                if (reference.HasLoadedValue(owner))
                    continue;

                var values = KeyValues(owner, reference.ThisKey, childKey);
                if (values is null)
                {
                    reference.SetLoadedValue(owner, null);
                    continue;
                }

                var key = new EntityKey(childType, values);
                pending.Add((owner, key));
                keys[key] = values;
            }

            if (pending.Count == 0)
                return;

            var byKey = new Dictionary<EntityKey, BaseEntity>();
            foreach (var child in LoadMatching(childType, childKey, keys.Values.ToList(), null))
            {
                var values = KeyValues(child, childKey, childKey);
                if (values is null) continue;

                var key = new EntityKey(childType, values);
                if (!byKey.ContainsKey(key))
                    byKey[key] = child;
            }

            foreach (var (owner, key) in pending)
                reference.SetLoadedValue(owner, byKey.TryGetValue(key, out var child) ? child : null);
        }

        /// <summary>
        /// The values of some properties of an entity, each converted to the
        /// type of the matching property on the other side of a relationship,
        /// so values from both sides compare equal. Null if any value is null:
        /// a NULL foreign key refers to nothing.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <param name="properties">Its properties to read.</param>
        /// <param name="types">The properties whose types the values are converted to, in the same order.</param>
        internal static object?[]? KeyValues(BaseEntity entity, IReadOnlyList<PropertyInfo> properties, IReadOnlyList<PropertyInfo> types)
        {
            var values = new object?[properties.Count];
            for (int i = 0; i < values.Length; i++)
            {
                var raw = properties[i].GetValue(entity);
                if (raw is null)
                    return null;

                values[i] = ValueConverter.ConvertValue(raw, types[i].PropertyType);
            }

            return values;
        }

        /// <summary>
        /// Loads an EntitySet&lt;T&gt; collection for every owner whose
        /// collection is not loaded yet, with one query, applying any
        /// AssociateWith filter and ordering.
        /// </summary>
        /// <param name="collection">The collection property.</param>
        /// <param name="owners">The entities that own it.</param>
        /// <param name="operators">The AssociateWith operators, or null.</param>
        private void LoadCollections(
            CollectionInfo collection,
            List<BaseEntity> owners,
            IReadOnlyList<(string Method, LambdaExpression Lambda)>? operators)
        {
            var association = collection.Association;
            var childType = association.ChildType;
            var foreignKeyColumns = association.ChildKey;
            var ownerKeys = association.OwnerKey;

            var pending = new List<(IEntitySet Set, EntityKey Key)>();
            var keys = new Dictionary<EntityKey, object?[]>();

            foreach (var owner in owners)
            {
                // Reading the property creates the set; it does not load it.
                if (collection.Property.GetValue(owner) is not IEntitySet set || set.HasLoadedOrAssignedValues)
                    continue;

                var values = KeyValues(owner, ownerKeys, ownerKeys);
                if (values is null)
                    continue;

                var key = new EntityKey(collection.OwnerType, values);
                pending.Add((set, key));
                keys[key] = values;
            }

            if (pending.Count == 0)
                return;

            var children = LoadMatching(childType, foreignKeyColumns, keys.Values.ToList(), operators);

            var groups = new Dictionary<EntityKey, List<BaseEntity>>();
            foreach (var child in children)
            {
                var values = KeyValues(child, foreignKeyColumns, ownerKeys);
                if (values is null)
                    continue;

                var key = new EntityKey(collection.OwnerType, values);
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = new List<BaseEntity>();

                list.Add(child);
            }

            foreach (var (set, key) in pending)
                set.SetLoadedItems(groups.TryGetValue(key, out var list) ? list : new List<BaseEntity>());
        }

        // ------------------------------------------------------------------------------
        // Deferred loading
        // ------------------------------------------------------------------------------

        /// <summary>
        /// Gives each navigation property of an entity this context tracks the
        /// source it loads from on first use, as LINQ to SQL does when it
        /// materializes an entity: an EntityRef field with neither a value nor
        /// a loader of its own loads the related entity through this context,
        /// and an EntitySet with neither contents nor a source loads the
        /// related rows (applying any AssociateWith filter and ordering).
        /// Navigation properties that bring their own loader keep it.
        /// </summary>
        /// <param name="entity">The entity.</param>
        private void WireNavigations(BaseEntity entity)
        {
            var meta = EntityMetadata.For(entity.GetType());

            foreach (var foreignKey in meta.ForeignKeys)
                foreignKey.TryWireLoader(entity, () => LoadReferenceOf(entity, foreignKey));

            foreach (var reverse in meta.ReverseReferences)
                reverse.TryWireLoader(entity, () => LoadReverseReferenceOf(entity, reverse));

            foreach (var collection in meta.Collections)
                collection.TryWireLoader(entity, () => LoadCollectionOf(entity, collection));
        }

        /// <summary>
        /// Loads the entity a [ForeignKey] navigation property refers to, for
        /// its first use: the tracked instance if this context has it (no
        /// query), otherwise one query. Null when the foreign key is NULL, or
        /// when deferred loading is off.
        /// </summary>
        /// <param name="owner">The entity that owns the navigation property.</param>
        /// <param name="foreignKey">The navigation property.</param>
        /// <exception cref="ObjectDisposedException">The context has been disposed.</exception>
        private BaseEntity? LoadReferenceOf(BaseEntity owner, ForeignKeyInfo foreignKey)
        {
            ThrowIfDisposed();
            if (!_deferredLoadingEnabled)
                return null;

            var values = KeyValues(owner, foreignKey.ThisKey, foreignKey.OtherKey);
            if (values is null)
                return null;

            var tracked = foreignKey.ReferencesPrimaryKey
                ? FindTrackedByKey(foreignKey.OtherType, values)
                : FindTrackedByValues(foreignKey.OtherType, foreignKey.OtherKey, values);

            if (tracked is not null && foreignKey.OtherType.IsInstanceOfType(tracked))
                return tracked;

            return LoadMatching(foreignKey.OtherType, foreignKey.OtherKey, new List<object?[]> { values }, null).FirstOrDefault();
        }

        /// <summary>
        /// Loads the entity a one-to-one parent-side navigation property
        /// ([InverseProperty]) refers to, for its first use, with one query.
        /// Null when there is none, or when deferred loading is off.
        /// </summary>
        /// <param name="owner">The entity that owns the navigation property.</param>
        /// <param name="reference">The navigation property.</param>
        /// <exception cref="ObjectDisposedException">The context has been disposed.</exception>
        private BaseEntity? LoadReverseReferenceOf(BaseEntity owner, ReverseReferenceInfo reference)
        {
            ThrowIfDisposed();
            if (!_deferredLoadingEnabled)
                return null;

            var values = KeyValues(owner, reference.ThisKey, reference.OtherKey);
            if (values is null)
                return null;

            return LoadMatching(reference.OtherType, reference.OtherKey, new List<object?[]> { values }, null).FirstOrDefault();
        }

        /// <summary>
        /// Loads the rows of an EntitySet collection, for its first use, with
        /// one query, applying any AssociateWith filter and ordering. Empty
        /// when the owner's key is NULL, or when deferred loading is off.
        /// </summary>
        /// <param name="owner">The entity that owns the collection.</param>
        /// <param name="collection">The collection property.</param>
        /// <exception cref="ObjectDisposedException">The context has been disposed.</exception>
        private IEnumerable<BaseEntity> LoadCollectionOf(BaseEntity owner, CollectionInfo collection)
        {
            ThrowIfDisposed();
            if (!_deferredLoadingEnabled)
                return Array.Empty<BaseEntity>();

            var association = collection.Association;
            var values = KeyValues(owner, association.OwnerKey, association.ChildKey);
            if (values is null)
                return Array.Empty<BaseEntity>();

            var operators = _loadOptions?.GetAssociation(owner.GetType(), collection.Property.Name);
            return LoadMatching(association.ChildType, association.ChildKey, new List<object?[]> { values }, operators);
        }

        /// <summary>
        /// Finds a tracked entity of a type whose given properties hold the
        /// given values - for a foreign key that refers to properties other
        /// than the primary key, which the identity map cannot look up.
        /// </summary>
        /// <param name="entityType">The entity type.</param>
        /// <param name="properties">The properties to compare.</param>
        /// <param name="values">The values, in the same order.</param>
        private BaseEntity? FindTrackedByValues(Type entityType, IReadOnlyList<PropertyInfo> properties, object?[] values)
        {
            foreach (var entity in _tracked)
            {
                if (!entityType.IsInstanceOfType(entity) || _deleteSet.Contains(entity))
                    continue;

                bool match = true;
                for (int i = 0; i < properties.Count && match; i++)
                    match = Equals(ValueConverter.ConvertValue(properties[i].GetValue(entity), properties[i].PropertyType),
                                   ValueConverter.ConvertValue(values[i], properties[i].PropertyType));

                if (match)
                    return entity;
            }

            return null;
        }

        /// <summary>
        /// The [ForeignKey] navigation property of the child type that a
        /// collection is the other side of: the only one that refers to the
        /// owner's type, or the one [InverseProperty] on the collection names.
        /// </summary>
        /// <param name="ownerMeta">The metadata of the type that owns the collection.</param>
        /// <param name="collection">The collection property.</param>
        /// <param name="childMeta">The metadata of the collection's element type.</param>
        internal static ForeignKeyInfo InverseForeignKey(EntityMetadata ownerMeta, CollectionInfo collection, EntityMetadata childMeta)
        {
            var ownerType = ownerMeta.EntityType;
            var candidates = childMeta.ForeignKeys
                .Where(fk => fk.Navigation.PropertyType.IsAssignableFrom(ownerType) || ownerType.IsAssignableFrom(fk.Navigation.PropertyType))
                .ToList();

            var inverse = collection.Property.GetCustomAttribute<InversePropertyAttribute>();
            if (inverse is not null)
                candidates = candidates.Where(fk => fk.Navigation.Name == inverse.Property).ToList();

            if (candidates.Count != 1)
                throw new InvalidOperationException(
                    $"Cannot tell which foreign key of {childMeta.EntityType.Name} the collection {ownerType.Name}.{collection.Property.Name} " +
                    $"is loaded through. Mark the collection [InverseProperty(\"...\")] with the name of {childMeta.EntityType.Name}'s " +
                    "[ForeignKey] navigation property.");

            return candidates[0];
        }

        /// <summary>
        /// Loads the entities of a type whose given columns hold one of the
        /// given sets of values (see <see cref="LoadMatchingOf{T}"/>).
        /// </summary>
        /// <param name="entityType">The entity type.</param>
        /// <param name="columns">The column properties matched.</param>
        /// <param name="keys">The values to match, one array per row wanted, in column order.</param>
        /// <param name="operators">AssociateWith operators to apply, or null.</param>
        private List<BaseEntity> LoadMatching(
            Type entityType,
            IReadOnlyList<PropertyInfo> columns,
            List<object?[]> keys,
            IReadOnlyList<(string Method, LambdaExpression Lambda)>? operators)
        {
            MethodInfo method;
            try
            {
                method = LoadMatchingMethod.MakeGenericMethod(entityType);
            }
            catch (ArgumentException)
            {
                throw new InvalidOperationException(
                    $"{entityType.Name} must be a non-abstract entity with a public parameterless constructor to be loaded.");
            }

            try
            {
                return (List<BaseEntity>)method.Invoke(this, new object?[] { columns, keys, operators })!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Loads the <typeparamref name="T"/> entities whose given columns hold
        /// one of the given sets of values: <c>WHERE col IN (...)</c> for a
        /// single column, an OR of ANDed comparisons for several. Large sets
        /// are split into several queries.
        /// </summary>
        /// <typeparam name="T">The entity type.</typeparam>
        /// <param name="columns">The column properties matched.</param>
        /// <param name="keys">The values to match, one array per row wanted, in column order.</param>
        /// <param name="operators">AssociateWith operators to apply, or null.</param>
        private List<BaseEntity> LoadMatchingOf<T>(
            IReadOnlyList<PropertyInfo> columns,
            List<object?[]> keys,
            IReadOnlyList<(string Method, LambdaExpression Lambda)>? operators)
            where T : BaseEntity, new()
        {
            var results = new List<BaseEntity>();
            int chunkSize = columns.Count == 1 ? 500 : 50;

            for (int start = 0; start < keys.Count; start += chunkSize)
            {
                var chunk = keys.Skip(start).Take(chunkSize).ToList();
                var row = Expression.Parameter(typeof(T), "x");
                Expression predicate;

                if (columns.Count == 1)
                {
                    var column = Expression.Property(row, columns[0]);
                    var valueType = Nullable.GetUnderlyingType(column.Type) ?? column.Type;

                    var values = Array.CreateInstance(valueType, chunk.Count);
                    for (int i = 0; i < chunk.Count; i++)
                        values.SetValue(ValueConverter.ConvertValue(chunk[i][0], valueType), i);

                    Expression item = column.Type == valueType ? column : Expression.Convert(column, valueType);
                    predicate = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), new[] { valueType }, Expression.Constant(values), item);
                }
                else
                {
                    Expression? any = null;
                    foreach (var key in chunk)
                    {
                        Expression? all = null;
                        for (int c = 0; c < columns.Count; c++)
                        {
                            var column = Expression.Property(row, columns[c]);
                            var value = Expression.Constant(ValueConverter.ConvertValue(key[c], column.Type), column.Type);
                            var equal = Expression.Equal(column, value);
                            all = all is null ? equal : Expression.AndAlso(all, equal);
                        }

                        any = any is null ? all! : Expression.OrElse(any, all!);
                    }

                    predicate = any!;
                }

                IQueryable<T> query = GetTable<T>().Where(Expression.Lambda<Func<T, bool>>(predicate, row));

                if (operators is not null)
                {
                    foreach (var (method, lambda) in operators)
                    {
                        var typeArguments = method == "Where"
                            ? new[] { typeof(T) }
                            : new[] { typeof(T), lambda.ReturnType };

                        query = query.Provider.CreateQuery<T>(
                            Expression.Call(typeof(Queryable), method, typeArguments, query.Expression, Expression.Quote(lambda)));
                    }
                }

                results.AddRange(query.ToList());
            }

            return results;
        }
    }
}
