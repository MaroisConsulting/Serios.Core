using System.Collections;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Serios.Core.Mapping;

namespace Serios.Core
{
    /// <summary>
    /// The rest of LINQ to SQL's DataContext surface: tables and queries of a
    /// type known only at run time, reading an open data reader, the mapping
    /// model, change inspection, and [Function] procedure and function
    /// methods.
    /// </summary>
    public partial class DataContext
    {
        /// <summary>
        /// The mapping of this context type - its tables, their entity types,
        /// columns and associations, and its [Function] methods - as LINQ to
        /// SQL's DataContext.Mapping describes it. The tables are those the
        /// context declares as <see cref="EntityTable{T}"/> or
        /// <see cref="ITable{TEntity}"/> fields and properties, and those their
        /// associations lead to. Built once per context type.
        /// </summary>
        public MetaModel Mapping
        {
            get
            {
                ThrowIfDisposed();
                return MetaModel.For(GetType());
            }
        }

        /// <summary>
        /// Returns the table of an entity type known only at run time, as LINQ
        /// to SQL's GetTable(Type) does. The result is the same
        /// <see cref="EntityTable{T}"/> <see cref="GetTable{T}"/> returns, seen
        /// through the non-generic <see cref="ITable"/>; it can be queried with
        /// the non-generic Queryable operators, or cast to
        /// <c>IQueryable&lt;T&gt;</c>.
        /// </summary>
        /// <param name="type">The entity type.</param>
        /// <exception cref="ArgumentNullException"><paramref name="type"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// <paramref name="type"/> does not derive from <see cref="BaseEntity"/>,
        /// or is abstract or has no public parameterless constructor.
        /// </exception>
        public ITable GetTable(Type type)
        {
            ThrowIfDisposed();
            if (type is null) throw new ArgumentNullException(nameof(type));

            if (!MetaModel.IsEntityType(type))
                throw new ArgumentException($"{type.Name} is not an entity type: it does not derive from BaseEntity.", nameof(type));

            if (type.IsAbstract || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null)
                throw new ArgumentException($"{type.Name} cannot have a table: it must be a non-abstract class with a public parameterless constructor.", nameof(type));

            if (!_tables.TryGetValue(type, out var table))
            {
                table = (ITable)Activator.CreateInstance(typeof(EntityTable<>).MakeGenericType(type), this)!;
                _tables[type] = table;
            }

            return table;
        }

        /// <summary>
        /// Executes a SQL query with <c>{0}</c>, <c>{1}</c>, ... placeholders and
        /// returns its rows as <paramref name="elementType"/>, as
        /// <see cref="ExecuteQuery{TResult}"/> does for a type known at compile
        /// time. Mirrors LINQ to SQL's ExecuteQuery(Type, string, object[]).
        /// </summary>
        /// <param name="elementType">The type each row becomes.</param>
        /// <param name="query">The SQL query, with {0}, {1}, ... placeholders.</param>
        /// <param name="parameters">The values for the placeholders.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public IEnumerable ExecuteQuery(Type elementType, string query, params object?[] parameters)
        {
            ThrowIfDisposed();
            if (elementType is null) throw new ArgumentNullException(nameof(elementType));

            return (IEnumerable)InvokeGeneric(nameof(ExecuteQuery), elementType, query, parameters)!;
        }

        /// <summary>
        /// Turns the rows of a data reader you executed yourself into
        /// <typeparamref name="TResult"/>, as LINQ to SQL's Translate does:
        /// tracked entities for an entity type (rows the context already
        /// tracks come back as the existing instances), plain objects with
        /// columns matched to properties by name for any other class, or the
        /// first column for a scalar type. The reader's current result set is
        /// read to its end before this returns; the reader is left open and
        /// remains yours to dispose. Load options are not applied, as the
        /// reader may still hold the connection; navigation properties load on
        /// first use as usual.
        /// </summary>
        /// <typeparam name="TResult">The type each row becomes.</typeparam>
        /// <param name="reader">The reader, positioned before the first row of a result set.</param>
        /// <exception cref="ArgumentNullException"><paramref name="reader"/> is null.</exception>
        public IEnumerable<TResult> Translate<TResult>(DbDataReader reader)
        {
            ThrowIfDisposed();
            if (reader is null) throw new ArgumentNullException(nameof(reader));

            return ReadAny<TResult>(reader);
        }

        /// <summary>
        /// Turns the rows of a data reader you executed yourself into
        /// <paramref name="elementType"/>, as <see cref="Translate{TResult}"/>
        /// does for a type known at compile time.
        /// </summary>
        /// <param name="elementType">The type each row becomes.</param>
        /// <param name="reader">The reader, positioned before the first row of a result set.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public IEnumerable Translate(Type elementType, DbDataReader reader)
        {
            ThrowIfDisposed();
            if (elementType is null) throw new ArgumentNullException(nameof(elementType));
            if (reader is null) throw new ArgumentNullException(nameof(reader));

            return (IEnumerable)InvokeGeneric(nameof(ReadAny), elementType, reader)!;
        }

        /// <summary>
        /// Reads every result set of a data reader you executed yourself, to be
        /// turned into objects in order with
        /// <see cref="IMultipleResults.GetResult{TElement}"/>, as LINQ to SQL's
        /// Translate(DbDataReader) does. The result sets are read into memory
        /// before this returns, which closes the reader. ReturnValue is null.
        /// </summary>
        /// <param name="reader">The reader, positioned before its first result set.</param>
        /// <exception cref="ArgumentNullException"><paramref name="reader"/> is null.</exception>
        public IMultipleResults Translate(DbDataReader reader)
        {
            ThrowIfDisposed();
            if (reader is null) throw new ArgumentNullException(nameof(reader));

            return new MultipleResults(this, ReadResultSets(reader), null);
        }

        /// <summary>
        /// Calls the stored procedure or scalar function a [Function] method
        /// of this context stands for, with the method's arguments, as LINQ to
        /// SQL's ExecuteMethodCall does. Call it from the method's body:
        /// <code>
        /// var result = ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, a, b);
        /// </code>
        /// For a stored procedure ([Function] without IsComposable), the
        /// result's ReturnValue is:
        ///  - an <see cref="ISingleResult{T}"/> for a method returning one -
        ///    tracked entities for an entity type, plain objects or a scalar
        ///    column otherwise - with the procedure's RETURN value;
        ///  - an <see cref="IMultipleResults"/> for a method returning one,
        ///    every result set read into memory;
        ///  - the procedure's RETURN value for any other method (an int).
        /// A ref or out parameter is sent as an INPUT/OUTPUT or OUTPUT
        /// parameter; read what came back with
        /// <see cref="IExecuteResult.GetParameterValue"/>.
        ///
        /// For a scalar function ([Function(IsComposable = true)]), the
        /// function is run with <c>SELECT name(@a, @b, ...)</c> and ReturnValue
        /// is its value. The same method used inside a query is called in the
        /// query's SQL instead.
        /// </summary>
        /// <param name="instance">The context the method belongs to; pass <c>this</c>.</param>
        /// <param name="methodInfo">The [Function] method.</param>
        /// <param name="parameters">The method's arguments, in order.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">The number of arguments does not match the method's parameters.</exception>
        /// <exception cref="InvalidOperationException">
        /// The method is not marked [Function]; or it is a table-valued
        /// function (it returns IQueryable&lt;T&gt;), which is called with
        /// <see cref="CreateMethodCallQuery{TResult}"/>; or a function has a
        /// ref or out parameter.
        /// </exception>
        protected internal IExecuteResult ExecuteMethodCall(object instance, MethodInfo methodInfo, params object?[] parameters)
        {
            ThrowIfDisposed();
            var function = FunctionOf(instance, methodInfo, parameters);
            var returnType = methodInfo.ReturnType;

            using var cmd = CreateCommand();

            if (function.IsComposable)
            {
                if (IsQueryableType(returnType))
                    throw new InvalidOperationException(
                        $"{methodInfo.Name} is a table-valued function: call it with CreateMethodCallQuery, not ExecuteMethodCall.");

                ThrowIfFunctionHasOutputs(function);

                var arguments = new List<string>();
                for (int i = 0; i < parameters.Length; i++)
                    arguments.Add(AddMethodParameter(cmd, function.Parameters[i], parameters[i]).ParameterName);

                cmd.CommandText = "SELECT " + function.MappedName + "(" + string.Join(", ", arguments) + ")";
                cmd.CommandType = CommandType.Text;

                object? value;
                using (UseConnection())
                {
                    LogCommand(cmd);
                    value = cmd.ExecuteScalar();
                }

                return new ExecuteResult(ConvertResult(value, returnType), parameters.ToArray());
            }

            cmd.CommandText = function.MappedName;
            cmd.CommandType = CommandType.StoredProcedure;

            var sent = new IDbDataParameter[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
                sent[i] = AddMethodParameter(cmd, function.Parameters[i], parameters[i]);

            var returnParameter = AddReturnValueParameter(cmd);

            object? result;
            if (returnType == typeof(IMultipleResults))
            {
                List<DataTable> resultSets;
                using (UseConnection())
                {
                    LogCommand(cmd);
                    using var reader = cmd.ExecuteReader();
                    resultSets = ReadResultSets(reader);
                }

                result = new MultipleResults(this, resultSets, ReturnValueOf(returnParameter));
            }
            else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(ISingleResult<>))
            {
                var rowType = returnType.GetGenericArguments()[0];

                object rows;
                using (UseConnection())
                {
                    LogCommand(cmd);
                    using var reader = cmd.ExecuteReader();
                    rows = InvokeGeneric(nameof(ReadRows), rowType, reader)!;
                }

                // Related rows are loaded once the reader is closed.
                ApplyLoadOptions(((IEnumerable)rows).OfType<BaseEntity>());
                result = InvokeGeneric(nameof(NewSingleResult), rowType, rows, ReturnValueOf(returnParameter));
            }
            else
            {
                using (UseConnection())
                {
                    LogCommand(cmd);
                    cmd.ExecuteNonQuery();
                }

                var returnValue = ReturnValueOf(returnParameter);
                result = returnType == typeof(void) || returnType == typeof(object) ? returnValue : ConvertResult(returnValue, returnType);
            }

            // Output values are only available once the rows have been read.
            var values = new object?[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var meta = function.Parameters[i];
                values[i] = meta.IsOutput ? ConvertResult(sent[i].Value, meta.ParameterType) : parameters[i];
            }

            return new ExecuteResult(result, values);
        }

        /// <summary>
        /// The query of a table-valued function a [Function(IsComposable =
        /// true)] method of this context stands for, called with the method's
        /// arguments, as LINQ to SQL's CreateMethodCallQuery returns it. Call
        /// it from the method's body:
        /// <code>
        /// return CreateMethodCallQuery&lt;T&gt;(this, (MethodInfo)MethodBase.GetCurrentMethod()!, a, b);
        /// </code>
        /// For an entity type the query is deferred and composable like a
        /// table: Where, OrderBy, joins and the rest are translated into one
        /// SELECT that reads <c>FROM name(@a, @b, ...)</c>. For any other type
        /// the function's rows are read with <c>SELECT * FROM name(...)</c> each
        /// time the query is enumerated, and operators applied to it run in
        /// memory.
        /// </summary>
        /// <typeparam name="TResult">The type of the function's rows.</typeparam>
        /// <param name="instance">The context the method belongs to; pass <c>this</c>.</param>
        /// <param name="methodInfo">The [Function] method.</param>
        /// <param name="parameters">The method's arguments, in order.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">The number of arguments does not match the method's parameters.</exception>
        /// <exception cref="InvalidOperationException">
        /// The method is not marked [Function(IsComposable = true)], or has a
        /// ref or out parameter.
        /// </exception>
        protected internal IQueryable<TResult> CreateMethodCallQuery<TResult>(object instance, MethodInfo methodInfo, params object?[] parameters)
        {
            ThrowIfDisposed();
            var function = FunctionOf(instance, methodInfo, parameters);

            if (!function.IsComposable)
                throw new InvalidOperationException(
                    $"{methodInfo.Name} is a stored procedure ([Function] without IsComposable = true): call it with ExecuteMethodCall.");

            ThrowIfFunctionHasOutputs(function);

            var type = typeof(TResult);
            var arguments = parameters.ToArray();

            if (MetaModel.IsEntityType(type) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null)
            {
                return (IQueryable<TResult>)Activator.CreateInstance(
                    typeof(FunctionTable<>).MakeGenericType(type),
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new object[] { this, function.MappedName, arguments },
                    CultureInfo.InvariantCulture)!;
            }

            return RunTableFunction<TResult>(function.MappedName, arguments).AsQueryable();
        }

        /// <summary>
        /// The SQL name of a scalar database function of a context - a method
        /// of a DataContext subclass marked [Function(IsComposable = true)]
        /// that does not return a query - or null for any other method. Used
        /// by the query translator to call the function in SQL.
        /// </summary>
        /// <param name="method">The method.</param>
        internal static string? ScalarFunctionName(MethodInfo method)
        {
            if (method.DeclaringType is null || !typeof(DataContext).IsAssignableFrom(method.DeclaringType))
                return null;

            var attribute = method.GetCustomAttribute<FunctionAttribute>();
            if (attribute is null || !attribute.IsComposable)
                return null;

            if (method.ReturnType == typeof(void) || IsQueryableType(method.ReturnType))
                return null;

            return string.IsNullOrEmpty(attribute.Name) ? method.Name : attribute.Name;
        }

        /// <summary>
        /// The columns of a tracked entity that have changed since it was
        /// loaded or last saved. Empty for an entity the context does not
        /// track, or one waiting to be inserted.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
        internal ModifiedMemberInfo[] GetModifiedMembersOf(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();

            return _trackedSet.Contains(entity) && !_insertSet.Contains(entity)
                ? entity.GetModifiedMembers().ToArray()
                : Array.Empty<ModifiedMemberInfo>();
        }

        /// <summary>
        /// A new, untracked copy of an entity holding the values it had when
        /// it was loaded or last saved (its current values if it is waiting to
        /// be inserted), or null if the context does not track it.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
        internal BaseEntity? GetOriginalEntityStateOf(BaseEntity entity)
        {
            if (entity is null) throw new ArgumentNullException(nameof(entity));
            ThrowIfDisposed();

            return _trackedSet.Contains(entity) || _insertSet.Contains(entity) ? entity.CreateOriginalCopy() : null;
        }

        /// <summary>Checks the arguments of a [Function] method call and returns the method's mapping.</summary>
        /// <param name="instance">The context the method belongs to.</param>
        /// <param name="methodInfo">The method.</param>
        /// <param name="parameters">The arguments.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">The number of arguments does not match the method's parameters.</exception>
        /// <exception cref="InvalidOperationException">The method is not marked [Function].</exception>
        private MetaFunction FunctionOf(object instance, MethodInfo methodInfo, object?[] parameters)
        {
            if (instance is null) throw new ArgumentNullException(nameof(instance));
            if (methodInfo is null) throw new ArgumentNullException(nameof(methodInfo));
            if (parameters is null) throw new ArgumentNullException(nameof(parameters));

            var function = Mapping.GetFunction(methodInfo)
                ?? throw new InvalidOperationException($"{methodInfo.Name} is not a [Function] method of {GetType().Name}.");

            if (parameters.Length != function.Parameters.Count)
                throw new ArgumentException(
                    $"{methodInfo.Name} takes {function.Parameters.Count} parameter(s), but {parameters.Length} value(s) were passed.",
                    nameof(parameters));

            return function;
        }

        /// <summary>Throws if a function (rather than a stored procedure) has a ref or out parameter.</summary>
        /// <param name="function">The function.</param>
        /// <exception cref="InvalidOperationException">A parameter is ref or out.</exception>
        private static void ThrowIfFunctionHasOutputs(MetaFunction function)
        {
            var output = function.Parameters.FirstOrDefault(p => p.IsOutput);
            if (output is not null)
                throw new InvalidOperationException(
                    $"{function.Name} is a function, which cannot have a ref or out parameter ('{output.Name}'); only a stored procedure can.");
        }

        /// <summary>True for IQueryable and IQueryable&lt;T&gt;.</summary>
        /// <param name="type">The type.</param>
        private static bool IsQueryableType(Type type) => typeof(IQueryable).IsAssignableFrom(type);

        /// <summary>
        /// Adds the database parameter of one parameter of a [Function]
        /// method: named <c>@</c> + its mapped name, typed by [Parameter(DbType
        /// = "...")] when given, and an OUTPUT (out) or INPUT/OUTPUT (ref)
        /// parameter for a by-reference one.
        /// </summary>
        /// <param name="cmd">The command.</param>
        /// <param name="parameter">The method parameter's mapping.</param>
        /// <param name="value">The argument.</param>
        private static IDbDataParameter AddMethodParameter(IDbCommand cmd, MetaParameter parameter, object? value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@" + parameter.MappedName;

            bool isOut = parameter.IsOutput && parameter.Parameter.IsOut;
            if (parameter.IsOutput)
                p.Direction = isOut ? ParameterDirection.Output : ParameterDirection.InputOutput;

            p.Value = isOut ? DBNull.Value : ValueConverter.ToParameterValue(value);

            var underlying = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;

            if (parameter.DbType is not null && ParseDbType(parameter.DbType) is { } declared)
            {
                p.DbType = declared.Type;
                if (declared.Size is { } size)
                    p.Size = size;
                if (declared.Precision is { } precision)
                    p.Precision = precision;
                if (declared.Scale is { } scale)
                    p.Scale = scale;
            }
            else if (parameter.IsOutput)
            {
                p.DbType = ToDbType(parameter.ParameterType);
                if (underlying == typeof(string) || underlying == typeof(byte[]))
                    p.Size = -1;    // (n)varchar(max) / varbinary(max): any length fits
            }
            else if (p.Value is DateTime)
            {
                p.DbType = DbType.DateTime2;
            }

            cmd.Parameters.Add(p);
            return p;
        }

        /// <summary>
        /// Reads a SQL Server type name as written in [Parameter(DbType =
        /// "...")] - "Int", "NVarChar(50)", "Decimal(18, 2)", "VarBinary(MAX)",
        /// optionally followed by "NOT NULL" and the like - into an ADO.NET
        /// type, size, precision and scale. Null for a name it does not know.
        /// </summary>
        /// <param name="text">The type as written.</param>
        internal static (DbType Type, int? Size, byte? Precision, byte? Scale)? ParseDbType(string text)
        {
            var trimmed = text.Trim();
            int open = trimmed.IndexOf('(');
            int space = trimmed.IndexOf(' ');

            int nameEnd = trimmed.Length;
            if (open >= 0) nameEnd = open;
            if (space >= 0 && space < nameEnd) nameEnd = space;

            var name = trimmed.Substring(0, nameEnd).Trim().ToUpperInvariant();

            var arguments = new List<string>();
            if (open >= 0)
            {
                int close = trimmed.IndexOf(')', open);
                if (close > open)
                    arguments.AddRange(trimmed.Substring(open + 1, close - open - 1).Split(',').Select(a => a.Trim()));
            }

            DbType? type = name switch
            {
                "BIGINT" => DbType.Int64,
                "INT" => DbType.Int32,
                "SMALLINT" => DbType.Int16,
                "TINYINT" => DbType.Byte,
                "BIT" => DbType.Boolean,
                "DECIMAL" or "NUMERIC" => DbType.Decimal,
                "MONEY" or "SMALLMONEY" => DbType.Currency,
                "FLOAT" => DbType.Double,
                "REAL" => DbType.Single,
                "DATE" => DbType.Date,
                "DATETIME" or "SMALLDATETIME" => DbType.DateTime,
                "DATETIME2" => DbType.DateTime2,
                "DATETIMEOFFSET" => DbType.DateTimeOffset,
                "TIME" => DbType.Time,
                "UNIQUEIDENTIFIER" => DbType.Guid,
                "NVARCHAR" or "NTEXT" or "XML" => DbType.String,
                "NCHAR" => DbType.StringFixedLength,
                "VARCHAR" or "TEXT" => DbType.AnsiString,
                "CHAR" => DbType.AnsiStringFixedLength,
                "VARBINARY" or "BINARY" or "IMAGE" or "ROWVERSION" or "TIMESTAMP" => DbType.Binary,
                "SQL_VARIANT" => DbType.Object,
                _ => null,
            };

            if (type is null)
                return null;

            int? size = null;
            byte? precision = null;
            byte? scale = null;

            if (type == DbType.Decimal)
            {
                if (arguments.Count > 0 && byte.TryParse(arguments[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
                    precision = p;
                if (arguments.Count > 1 && byte.TryParse(arguments[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
                    scale = s;
            }
            else if (arguments.Count > 0)
            {
                if (string.Equals(arguments[0], "MAX", StringComparison.OrdinalIgnoreCase))
                    size = -1;
                else if (int.TryParse(arguments[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    size = n;
            }

            return (type.Value, size, precision, scale);
        }

        /// <summary>
        /// Converts a value read from the database to a method's return or
        /// parameter type: null (or DBNull) becomes null, or the default value
        /// of a non-nullable value type.
        /// </summary>
        /// <param name="value">The value read.</param>
        /// <param name="type">The type wanted.</param>
        private static object? ConvertResult(object? value, Type type)
        {
            if (value is null || value is DBNull)
                return type.IsValueType && Nullable.GetUnderlyingType(type) is null ? Activator.CreateInstance(type) : null;

            return ValueConverter.ConvertValue(value, type);
        }

        /// <summary>
        /// Reads a table-valued function's rows as plain objects (or a scalar
        /// column) each time it is enumerated: <c>SELECT * FROM name(@p0, ...)</c>.
        /// </summary>
        /// <typeparam name="TResult">The type each row becomes.</typeparam>
        /// <param name="functionName">The function's name, as written into the SQL.</param>
        /// <param name="arguments">The arguments, in order; a null is written as NULL.</param>
        private IEnumerable<TResult> RunTableFunction<TResult>(string functionName, object?[] arguments)
        {
            List<TResult> rows;
            using (var cmd = CreateCommand())
            {
                var names = new List<string>();
                for (int i = 0; i < arguments.Length; i++)
                {
                    if (arguments[i] is null)
                    {
                        names.Add("NULL");
                        continue;
                    }

                    var name = "@p" + i.ToString(CultureInfo.InvariantCulture);
                    AddParameter(cmd, name, arguments[i]);
                    names.Add(name);
                }

                cmd.CommandText = "SELECT * FROM " + functionName + "(" + string.Join(", ", names) + ")";
                cmd.CommandType = CommandType.Text;

                using (UseConnection())
                {
                    LogCommand(cmd);
                    using var reader = cmd.ExecuteReader();
                    rows = ProjectAll<TResult>(reader);
                }
            }

            foreach (var row in rows)
                yield return row;
        }

        /// <summary>
        /// Reads every result set of a reader into memory, in order. The reader
        /// is closed after the last one.
        /// </summary>
        /// <param name="reader">The reader, before its first result set.</param>
        private static List<DataTable> ReadResultSets(IDataReader reader)
        {
            var resultSets = new List<DataTable>();

            // DataTable.Load reads one result set and moves the reader on to
            // the next; the reader is closed after the last one.
            do
            {
                var table = new DataTable();
                table.Load(reader);
                resultSets.Add(table);
            }
            while (!reader.IsClosed);

            return resultSets;
        }

        /// <summary>Reads the reader's current result set as a list of <typeparamref name="T"/>.</summary>
        /// <typeparam name="T">The type each row becomes.</typeparam>
        /// <param name="reader">The reader, before its first row.</param>
        private List<T> ReadRows<T>(IDataReader reader) => ReadAny<T>(reader).ToList();

        /// <summary>Wraps rows and a RETURN value as an <see cref="ISingleResult{T}"/>.</summary>
        /// <typeparam name="T">The type of the rows.</typeparam>
        /// <param name="rows">The rows.</param>
        /// <param name="returnValue">The procedure's RETURN value.</param>
        private static ISingleResult<T> NewSingleResult<T>(List<T> rows, object? returnValue) => new SingleResult<T>(rows, returnValue);

        /// <summary>
        /// Calls a generic method of DataContext - the one generic method of
        /// the given name - for a type known only at run time, on this
        /// context. An exception the method throws is rethrown as it is, not
        /// wrapped.
        /// </summary>
        /// <param name="name">The method's name.</param>
        /// <param name="typeArgument">The type argument.</param>
        /// <param name="arguments">The method's arguments.</param>
        /// <exception cref="ArgumentException">The type cannot be used as the method's type argument.</exception>
        private object? InvokeGeneric(string name, Type typeArgument, params object?[] arguments)
        {
            var definition = typeof(DataContext)
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(m => m.Name == name && m.IsGenericMethodDefinition);

            MethodInfo method;
            try
            {
                method = definition.MakeGenericMethod(typeArgument);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException($"{typeArgument.Name} cannot be used as the type of the rows.", nameof(typeArgument));
            }

            try
            {
                return method.Invoke(method.IsStatic ? null : this, arguments);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
