using System.Collections;
using System.Linq.Expressions;

namespace Serios.Core
{
    /// <summary>
    /// A table source that is a call of a table-valued function rather than a
    /// table: the translator writes <c>name(@a, @b, ...)</c> where it would
    /// write the table's name.
    /// </summary>
    internal interface ITableFunction
    {
        /// <summary>The function's name, written into the SQL as given.</summary>
        string FunctionName { get; }

        /// <summary>The arguments, in order; each is sent as a parameter (a null as NULL).</summary>
        IReadOnlyList<object?> Arguments { get; }
    }

    /// <summary>
    /// The query <see cref="DataContext.CreateMethodCallQuery{TResult}"/>
    /// returns for a table-valued function whose rows are entities. Like a
    /// table, it is a deferred <see cref="IQueryable{T}"/>: a query written on
    /// it becomes one SELECT that reads from the function, and runs each time
    /// it is enumerated.
    /// </summary>
    /// <typeparam name="T">The entity type of the function's rows.</typeparam>
    internal sealed class FunctionTable<T> : IQueryable<T>, IEntityTable, ITableFunction where T : BaseEntity, new()
    {
        private readonly DataContext _dc;

        /// <summary>Creates the query of one call of a function.</summary>
        /// <param name="dc">The data context the function belongs to.</param>
        /// <param name="functionName">The function's name, as written into the SQL.</param>
        /// <param name="arguments">The arguments, in order.</param>
        internal FunctionTable(DataContext dc, string functionName, object?[] arguments)
        {
            _dc = dc;
            FunctionName = functionName;
            Arguments = arguments.ToList();
            Expression = Expression.Constant(this);
        }

        /// <inheritdoc/>
        public string FunctionName { get; }

        /// <inheritdoc/>
        public IReadOnlyList<object?> Arguments { get; }

        /// <inheritdoc/>
        public Type ElementType => typeof(T);

        /// <inheritdoc/>
        public Expression Expression { get; }

        /// <inheritdoc/>
        public IQueryProvider Provider => _dc.LinqProvider;

        /// <inheritdoc/>
        DataContext IEntityTable.Context => _dc;

        /// <summary>Runs <c>SELECT * FROM</c> the function and returns its rows.</summary>
        public IEnumerator<T> GetEnumerator() => _dc.LinqProvider.ExecuteSequence<T>(Expression).GetEnumerator();

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Returns the function's name and argument count.</summary>
        public override string ToString() => FunctionName + "(" + Arguments.Count + " argument(s))";
    }
}
