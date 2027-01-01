using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Serios.Core
{
    /// <summary>
    /// Implemented by <see cref="EntityTable{T}"/>: the table a query starts
    /// from, and the context it belongs to.
    /// </summary>
    internal interface IEntityTable
    {
        /// <summary>The context the table belongs to.</summary>
        DataContext Context { get; }

        /// <summary>The entity type of the table's rows.</summary>
        Type ElementType { get; }
    }

    /// <summary>
    /// The LINQ provider behind <see cref="DataContext.GetTable{T}"/>. It
    /// builds deferred <see cref="IQueryable{T}"/> queries, and translates
    /// one to SQL when it is enumerated or a terminal operator (Count, First,
    /// Sum, ...) is called on it - as LINQ to SQL's Table&lt;T&gt; does.
    /// </summary>
    internal sealed class QueryProvider : IQueryProvider
    {
        private static readonly MethodInfo ExecuteTypedMethod =
            typeof(QueryProvider).GetMethod(nameof(ExecuteTyped), BindingFlags.NonPublic | BindingFlags.Instance)!;

        /// <summary>Creates the provider of a context.</summary>
        /// <param name="context">The context queries run on.</param>
        internal QueryProvider(DataContext context) => Context = context;

        /// <summary>The context queries run on.</summary>
        internal DataContext Context { get; }

        /// <inheritdoc/>
        public IQueryable CreateQuery(Expression expression)
        {
            var elementType = QueryTranslator.ElementTypeOf(expression.Type)
                ?? throw new ArgumentException("The expression is not a sequence.", nameof(expression));

            return (IQueryable)Activator.CreateInstance(typeof(Query<>).MakeGenericType(elementType), this, expression)!;
        }

        /// <inheritdoc/>
        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new Query<TElement>(this, expression);

        /// <inheritdoc/>
        public object? Execute(Expression expression)
        {
            try
            {
                return ExecuteTypedMethod.MakeGenericMethod(expression.Type).Invoke(this, new object[] { expression });
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>The generic <see cref="Execute{TResult}"/>, for the non-generic overload to call.</summary>
        /// <typeparam name="TResult">The result type.</typeparam>
        /// <param name="expression">The query.</param>
        private object? ExecuteTyped<TResult>(Expression expression) => Execute<TResult>(expression);

        /// <inheritdoc/>
        public TResult Execute<TResult>(Expression expression) =>
            new QueryTranslator(Context).ExecuteScalar<TResult>(expression);

        /// <summary>Runs a query that returns a sequence and returns its rows.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="expression">The query.</param>
        internal List<T> ExecuteSequence<T>(Expression expression) =>
            new QueryTranslator(Context).ExecuteSequence<T>(expression);

        /// <summary>Runs a query that returns a sequence without blocking the thread, and returns its rows.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="expression">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal Task<List<T>> ExecuteSequenceAsync<T>(Expression expression, CancellationToken cancellationToken) =>
            new QueryTranslator(Context).ExecuteSequenceAsync<T>(expression, cancellationToken);

        /// <summary>Runs a terminal operator (First, Count, Sum, ...) without blocking the thread.</summary>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="expression">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal Task<TResult> ExecuteTerminalAsync<TResult>(Expression expression, CancellationToken cancellationToken) =>
            new QueryTranslator(Context).ExecuteScalarAsync<TResult>(expression, cancellationToken);
    }

    /// <summary>
    /// A deferred query: nothing runs until it is enumerated, and it runs
    /// again each time it is.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    internal sealed class Query<T> : IOrderedQueryable<T>, System.ComponentModel.IListSource
    {
        private readonly QueryProvider _provider;

        /// <summary>The list data binding was last given.</summary>
        private IList? _bindingList;

        /// <summary>Creates a query.</summary>
        /// <param name="provider">The provider that runs it.</param>
        /// <param name="expression">The query's expression tree.</param>
        public Query(QueryProvider provider, Expression expression)
        {
            _provider = provider;
            Expression = expression;
        }

        /// <inheritdoc/>
        public Type ElementType => typeof(T);

        /// <inheritdoc/>
        public Expression Expression { get; }

        /// <inheritdoc/>
        public IQueryProvider Provider => _provider;

        /// <inheritdoc/>
        public IEnumerator<T> GetEnumerator() => _provider.ExecuteSequence<T>(Expression).GetEnumerator();

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>The SQL the query runs, as LINQ to SQL's query objects return.</summary>
        public override string ToString() => new QueryTranslator(_provider.Context).BuildCommand(Expression).Sql;

        /// <inheritdoc/>
        bool System.ComponentModel.IListSource.ContainsListCollection => false;

        /// <summary>
        /// The list data binding shows when the query is bound, as LINQ to
        /// SQL's queries give it: the query's results, sortable by any
        /// property. For a query of a table's entities, a row added to or
        /// removed from the list is registered for insertion or deletion on
        /// that table. The query runs the first time; the list is reused from
        /// then on.
        /// </summary>
        System.Collections.IList System.ComponentModel.IListSource.GetList()
        {
            if (_bindingList is not null)
                return _bindingList;

            var rows = this.ToList();
            var type = typeof(T);

            if (Serios.Core.Mapping.MetaModel.IsEntityType(type) && !type.IsAbstract && type.GetConstructor(Type.EmptyTypes) is not null &&
                _provider.Context.GetTable(type) is IBindingListSource table)
                return _bindingList = table.CreateBindingList(rows);

            return _bindingList = new SortableBindingList<T>(rows);
        }
    }


    /// <summary>How a table joins the tables before it in a FROM clause.</summary>
    internal enum JoinKind
    {
        /// <summary>The first table of the FROM clause.</summary>
        From,

        /// <summary>INNER JOIN ... ON: an explicit join, or one through a collection.</summary>
        Inner,

        /// <summary>LEFT OUTER JOIN ... ON: an explicit left join (join ... into g from x in g.DefaultIfEmpty()).</summary>
        Left,

        /// <summary>LEFT OUTER JOIN ... ON: the join behind a reference navigation property, written after its parent.</summary>
        Navigation,

        /// <summary>CROSS JOIN: SelectMany over another table.</summary>
        Cross,
    }

    /// <summary>What each row of a derived table is, which decides its columns.</summary>
    internal enum DerivedShape
    {
        /// <summary>A whole entity: the entity's own columns.</summary>
        Entity,

        /// <summary>A single value: one column, [v].</summary>
        Scalar,

        /// <summary>An object with members (an anonymous type or an object initialiser): one column per member, [m0], [m1], ...</summary>
        Members,
    }

    /// <summary>
    /// A query used as a table in a FROM clause - "(SELECT ...) AS [tN]" -
    /// or two queries combined by UNION, UNION ALL, INTERSECT or EXCEPT.
    /// </summary>
    internal sealed class DerivedTable
    {
        /// <summary>Creates a derived table.</summary>
        /// <param name="first">The query (or the first query of a set operation).</param>
        /// <param name="setOperator">UNION, UNION ALL, INTERSECT or EXCEPT; null for a single query.</param>
        /// <param name="second">The second query of a set operation, or null.</param>
        internal DerivedTable(QueryModel first, string? setOperator, QueryModel? second)
        {
            First = first;
            SetOperator = setOperator;
            Second = second;

            var body = first.Body;
            if (typeof(BaseEntity).IsAssignableFrom(body.Type))
            {
                Shape = DerivedShape.Entity;
            }
            else if (MembersOf(body) is { } members)
            {
                Shape = DerivedShape.Members;
                Members = members;
                Template = body;
            }
            else
            {
                Shape = DerivedShape.Scalar;
            }
        }

        /// <summary>The query (or the first query of a set operation).</summary>
        internal QueryModel First { get; }

        /// <summary>UNION, UNION ALL, INTERSECT or EXCEPT; null for a single query.</summary>
        internal string? SetOperator { get; }

        /// <summary>The second query of a set operation, or null.</summary>
        internal QueryModel? Second { get; }

        /// <summary>What each row is.</summary>
        internal DerivedShape Shape { get; }

        /// <summary>For <see cref="DerivedShape.Members"/>: the members' names, in column order.</summary>
        internal IReadOnlyList<string> Members { get; } = Array.Empty<string>();

        /// <summary>
        /// For <see cref="DerivedShape.Members"/>: the expression that built
        /// each row (a NewExpression or MemberInitExpression), used to build
        /// the same object again from the columns.
        /// </summary>
        internal Expression? Template { get; }

        /// <summary>
        /// The member names of an anonymous object or object initialiser, or
        /// null if the expression is neither.
        /// </summary>
        /// <param name="body">The expression.</param>
        internal static IReadOnlyList<string>? MembersOf(Expression body) => body switch
        {
            NewExpression { Members: not null } created when created.Members.Count > 0 =>
                created.Members.Select(m => m.Name.StartsWith("get_", StringComparison.Ordinal) ? m.Name.Substring(4) : m.Name).ToList(),
            MemberInitExpression init when init.NewExpression.Arguments.Count == 0 && init.Bindings.All(b => b is MemberAssignment) =>
                init.Bindings.Select(b => b.Member.Name).ToList(),
            _ => null,
        };

        /// <summary>
        /// The expression each member of an object-building expression is
        /// given, in the order of <paramref name="names"/>.
        /// </summary>
        /// <param name="body">A NewExpression or MemberInitExpression.</param>
        /// <param name="names">The member names wanted.</param>
        internal static IReadOnlyList<Expression> MemberValues(Expression body, IReadOnlyList<string> names)
        {
            var byName = new Dictionary<string, Expression>();

            if (body is NewExpression created && created.Members is not null)
            {
                for (int i = 0; i < created.Members.Count; i++)
                {
                    var name = created.Members[i].Name;
                    byName[name.StartsWith("get_", StringComparison.Ordinal) ? name.Substring(4) : name] = created.Arguments[i];
                }
            }
            else if (body is MemberInitExpression init)
            {
                foreach (var binding in init.Bindings.OfType<MemberAssignment>())
                    byName[binding.Member.Name] = binding.Expression;
            }

            return names.Select(n => byName.TryGetValue(n, out var value)
                    ? value
                    : throw new NotSupportedException($"The two sides of a set operation must have the same members; '{n}' is missing from one."))
                .ToList();
        }
    }

    /// <summary>
    /// The collection a GroupJoin gives each outer row ("join ... into g"):
    /// the inner query and the two keys, kept as expressions so that each use
    /// of the collection - a left join, a subquery, a list in the result -
    /// gets its own copy of the inner query.
    /// </summary>
    internal sealed class GroupJoinInfo
    {
        /// <summary>Creates the information.</summary>
        /// <param name="inner">The inner sequence's expression.</param>
        /// <param name="outerKey">The outer key, written over the outer query's sources.</param>
        /// <param name="innerKey">The inner key selector.</param>
        internal GroupJoinInfo(Expression inner, Expression outerKey, LambdaExpression innerKey)
        {
            Inner = inner;
            OuterKey = outerKey;
            InnerKey = innerKey;
        }

        /// <summary>The inner sequence's expression.</summary>
        internal Expression Inner { get; }

        /// <summary>The outer key, written over the outer query's sources.</summary>
        internal Expression OuterKey { get; }

        /// <summary>The inner key selector.</summary>
        internal LambdaExpression InnerKey { get; }
    }

    /// <summary>One table in a query's FROM clause: a database table, or a derived table.</summary>
    internal sealed class QuerySource
    {
        /// <summary>Creates a source.</summary>
        /// <param name="parameter">The parameter that stands for the source's rows in the query's expressions.</param>
        /// <param name="alias">The table's alias in the statement, e.g. [t0].</param>
        /// <param name="derived">The query the source reads from, or null for a database table.</param>
        internal QuerySource(ParameterExpression parameter, string alias, DerivedTable? derived = null)
        {
            Parameter = parameter;
            Alias = alias;
            Derived = derived;

            if (typeof(BaseEntity).IsAssignableFrom(parameter.Type) && (derived is null || derived.Shape == DerivedShape.Entity))
                Meta = EntityMetadata.For(parameter.Type);
        }

        /// <summary>The parameter that stands for the source's rows in the query's expressions.</summary>
        internal ParameterExpression Parameter { get; }

        /// <summary>The table's alias in the statement, e.g. [t0]. Unique within the statement, subqueries included.</summary>
        internal string Alias { get; }

        /// <summary>The query the source reads from, or null for a database table.</summary>
        internal DerivedTable? Derived { get; }

        /// <summary>The metadata of the source's entity type; null for a derived table of values.</summary>
        internal EntityMetadata? Meta { get; }

        /// <summary>The table-valued function the rows are read from, or null for a table or a derived table.</summary>
        internal ITableFunction? Function { get; set; }

        /// <summary>How the table joins the tables before it.</summary>
        internal JoinKind Kind { get; set; } = JoinKind.From;

        /// <summary>The ON condition of an INNER or LEFT OUTER JOIN; null otherwise.</summary>
        internal Expression? JoinCondition { get; set; }

        /// <summary>
        /// For the join behind a navigation property, the source the
        /// property belongs to; it must come first in the FROM clause.
        /// </summary>
        internal QuerySource? Parent { get; set; }
    }

    /// <summary>
    /// A query in the shape Serios can turn into one SELECT: the tables, the
    /// conditions, the grouping, the ordering, the paging, and what each row
    /// becomes. Every expression in it is written in terms of the sources'
    /// parameters - and, for a correlated subquery, of the parameters of the
    /// queries around it; after GroupBy, of the group's parameter.
    /// </summary>
    internal sealed class QueryModel
    {
        /// <summary>Creates a query over one table.</summary>
        /// <param name="first">The table.</param>
        internal QueryModel(QuerySource first)
        {
            Sources.Add(first);
            Body = first.Parameter;
        }

        /// <summary>The tables, in FROM order.</summary>
        internal List<QuerySource> Sources { get; } = new();

        /// <summary>The WHERE conditions, ANDed together.</summary>
        internal List<Expression> Wheres { get; } = new();

        /// <summary>The HAVING conditions (conditions added after GroupBy), ANDed together.</summary>
        internal List<Expression> Havings { get; } = new();

        /// <summary>
        /// For a subquery over a collection navigation property (or a
        /// GroupJoin's collection), the condition that ties its rows to the
        /// row that owns the collection.
        /// </summary>
        internal Expression? Correlation { get; set; }

        /// <summary>True when the collection is to be left-joined (DefaultIfEmpty).</summary>
        internal bool LeftJoin { get; set; }

        /// <summary>The query this one is a subquery of, or null for a top-level query.</summary>
        internal QueryModel? Outer { get; set; }

        /// <summary>The joins already added for navigation properties, by owning source and property.</summary>
        internal Dictionary<(QuerySource Parent, string Navigation), QuerySource> ReferenceJoins { get; } = new();

        /// <summary>The collections of the GroupJoins of the query, by the parameter that stands for them.</summary>
        internal Dictionary<ParameterExpression, GroupJoinInfo> GroupJoins { get; } = new();

        /// <summary>After GroupBy: the parameter that stands for a group (an IGrouping).</summary>
        internal ParameterExpression? GroupParameter { get; set; }

        /// <summary>After GroupBy: the grouping key, written over the sources.</summary>
        internal Expression? GroupKey { get; set; }

        /// <summary>After GroupBy: what each element of a group is, written over the sources.</summary>
        internal Expression? GroupElement { get; set; }

        /// <summary>The ORDER BY keys, most significant first.</summary>
        internal List<(Expression Key, bool Descending)> Orderings { get; } = new();

        /// <summary>
        /// The number of keys at the start of <see cref="Orderings"/> that
        /// belong to the latest OrderBy and its ThenBys; a ThenBy is inserted
        /// here, ahead of the keys of any earlier OrderBy.
        /// </summary>
        internal int CurrentOrderingEnd { get; set; }

        /// <summary>The number of rows to skip.</summary>
        internal int Skip { get; set; }

        /// <summary>The maximum number of rows to return, or null for all.</summary>
        internal int? Take { get; set; }

        /// <summary>True for SELECT DISTINCT.</summary>
        internal bool Distinct { get; set; }

        /// <summary>What each row becomes.</summary>
        internal Expression Body { get; set; }

        /// <summary>True if Skip or Take applies.</summary>
        internal bool IsPaged => Skip > 0 || Take is not null;

        /// <summary>True after GroupBy.</summary>
        internal bool IsGrouped => GroupParameter is not null;

        /// <summary>The index of the source a parameter stands for, or -1.</summary>
        /// <param name="parameter">A parameter.</param>
        internal int IndexOf(ParameterExpression parameter) => Sources.FindIndex(s => ReferenceEquals(s.Parameter, parameter));

        /// <summary>The source a parameter stands for, or null.</summary>
        /// <param name="parameter">A parameter.</param>
        internal QuerySource? Find(ParameterExpression parameter) => Sources.Find(s => ReferenceEquals(s.Parameter, parameter));
    }

    /// <summary>
    /// How the rows of a projection are read: which columns are read as
    /// values, which sources are read as whole entities, and the compiled
    /// function that turns them into each result.
    /// </summary>
    internal sealed class ProjectionPlan
    {
        /// <summary>Creates a plan.</summary>
        /// <param name="columnCount">The number of value columns at the start of each row.</param>
        /// <param name="entities">The sources read as whole entities, and their types.</param>
        /// <param name="sourceCount">The size of the entity array handed to the projector.</param>
        /// <param name="projector">A Func&lt;object?[], BaseEntity?[], TResult&gt;.</param>
        internal ProjectionPlan(int columnCount, IReadOnlyList<(int Source, Type Type)> entities, int sourceCount, Delegate projector)
        {
            ColumnCount = columnCount;
            Entities = entities;
            SourceCount = sourceCount;
            Projector = projector;
        }

        /// <summary>The number of value columns at the start of each row.</summary>
        internal int ColumnCount { get; }

        /// <summary>The sources read as whole entities, and their types.</summary>
        internal IReadOnlyList<(int Source, Type Type)> Entities { get; }

        /// <summary>The size of the entity array handed to the projector.</summary>
        internal int SourceCount { get; }

        /// <summary>A Func&lt;object?[], BaseEntity?[], TResult&gt; that builds one result.</summary>
        internal Delegate Projector { get; }
    }

    /// <summary>A translated query: its SQL, its parameters and how to read its rows.</summary>
    internal sealed class QueryCommand
    {
        /// <summary>Creates a translated query.</summary>
        /// <param name="sql">The SQL.</param>
        /// <param name="parameters">The parameter values, by name.</param>
        /// <param name="plan">How to read a projection; null when each row is one whole entity.</param>
        internal QueryCommand(string sql, List<KeyValuePair<string, object?>> parameters, ProjectionPlan? plan)
        {
            Sql = sql;
            Parameters = parameters;
            Plan = plan;
        }

        /// <summary>The SQL.</summary>
        internal string Sql { get; }

        /// <summary>The parameter values, by name.</summary>
        internal List<KeyValuePair<string, object?>> Parameters { get; }

        /// <summary>How to read a projection; null when each row is one whole entity.</summary>
        internal ProjectionPlan? Plan { get; }
    }

    /// <summary>
    /// Turns a LINQ expression tree into a <see cref="QueryModel"/>, the
    /// model into SQL, and runs it. One translator handles one statement.
    ///
    /// Supported operators: Where, OrderBy / OrderByDescending / ThenBy /
    /// ThenByDescending, Skip, Take, Select, Distinct, GroupBy, Join,
    /// GroupJoin (with DefaultIfEmpty, a left join), SelectMany over another
    /// table or a collection navigation property, Union, Concat, Intersect,
    /// Except, OfType, Cast, and the terminal operators First,
    /// FirstOrDefault, Single, SingleOrDefault, Count, LongCount, Any, All,
    /// Contains, Sum, Min, Max and Average. An operator that SQL cannot apply
    /// directly to what comes before it (a Where after Take, say) runs over
    /// a derived table.
    ///
    /// Inside conditions, orderings, join keys and aggregates: columns,
    /// reference navigation properties (a LEFT OUTER JOIN), collection
    /// navigation properties and other queries with Any, All, Contains,
    /// Count, Sum, Min, Max and Average (a correlated subquery), group
    /// aggregates, arithmetic, string, date and Math functions, ?: and ??,
    /// is / as, and comparisons of entities. Anything else throws
    /// <see cref="NotSupportedException"/> rather than quietly running in
    /// memory.
    /// </summary>
    internal sealed partial class QueryTranslator
    {
        private static readonly MethodInfo ColumnValueMethod =
            typeof(QueryTranslator).GetMethod(nameof(ColumnValue), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static readonly MethodInfo GroupsInMemoryMethod =
            typeof(QueryTranslator).GetMethod(nameof(GroupsInMemory), BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly MethodInfo JoinedItemsMethod =
            typeof(QueryTranslator).GetMethod(nameof(JoinedItems), BindingFlags.NonPublic | BindingFlags.Static)!;

        private readonly DataContext _context;
        private int _aliasCount;

        /// <summary>Creates a translator for one query.</summary>
        /// <param name="context">The context the query runs on.</param>
        internal QueryTranslator(DataContext context) => _context = context;

        // ---- entry points ----------------------------------------------------------------

        /// <summary>Translates and runs a query that returns a sequence.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="expression">The query.</param>
        internal List<T> ExecuteSequence<T>(Expression expression)
        {
            var model = Translate(expression);

            if (NeedsGroupsInMemory(model))
                return RunGroupsInMemory(model).Cast<T>().ToList();

            return _context.ReadQuery<T>(BuildSequence(model));
        }

        /// <summary>Translates a query that returns a sequence, without running it.</summary>
        /// <param name="expression">The query.</param>
        internal QueryCommand BuildCommand(Expression expression)
        {
            var model = Translate(expression);

            // Groups whose elements are needed are made in memory from the rows of this query.
            if (NeedsGroupsInMemory(model))
                model = UngroupedRows(model);

            return BuildSequence(model);
        }

        /// <summary>
        /// Translates and runs a query that ends in a terminal operator: First,
        /// FirstOrDefault, Single, SingleOrDefault, Count, LongCount, Any, All,
        /// Contains, Sum, Min, Max or Average.
        /// </summary>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="expression">The query.</param>
        internal TResult ExecuteScalar<TResult>(Expression expression)
        {
            var plan = PlanTerminal<TResult>(expression);

            if (plan.Immediate is not null)
                return plan.Immediate();

            return plan.FromRows is not null
                ? plan.FromRows(_context.ReadQuery<TResult>(plan.Command!))
                : plan.FromValue!(_context.ExecuteQueryScalar(plan.Command!));
        }

        /// <summary>
        /// <see cref="ExecuteScalar{TResult}"/> without blocking the thread on the database. The translation is
        /// the same code; only the way the command runs differs. Operators that are answered without a query
        /// (a row the context already tracks) or that group in memory run as the synchronous method does.
        /// </summary>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="expression">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal async Task<TResult> ExecuteScalarAsync<TResult>(Expression expression, CancellationToken cancellationToken)
        {
            var plan = PlanTerminal<TResult>(expression);

            if (plan.Immediate is not null)
                return plan.Immediate();

            if (plan.FromRows is not null)
                return plan.FromRows(await _context.ReadQueryAsync<TResult>(plan.Command!, cancellationToken).ConfigureAwait(false));

            return plan.FromValue!(await _context.ExecuteQueryScalarAsync(plan.Command!, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>Translates and runs a query that returns a sequence, without blocking the thread on the database.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="expression">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        internal async Task<List<T>> ExecuteSequenceAsync<T>(Expression expression, CancellationToken cancellationToken)
        {
            var model = Translate(expression);

            // Groups made in memory read their rows through the synchronous path.
            if (NeedsGroupsInMemory(model))
                return RunGroupsInMemory(model).Cast<T>().ToList();

            return await _context.ReadQueryAsync<T>(BuildSequence(model), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// How to answer a terminal operator: either the answer itself (<see cref="Immediate"/>), or a command to
        /// run and a function that turns what it returns - its rows, or one value - into the answer. Splitting the
        /// translation from the running is what lets the synchronous and asynchronous methods share it.
        /// </summary>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        private sealed class TerminalPlan<TResult>
        {
            /// <summary>Answers without a query, or (for groups made in memory) runs its own queries; null if a command is to run.</summary>
            public Func<TResult>? Immediate;

            /// <summary>The command to run.</summary>
            public QueryCommand? Command;

            /// <summary>Turns the rows of <see cref="Command"/> into the answer, if the command returns rows.</summary>
            public Func<List<TResult>, TResult>? FromRows;

            /// <summary>Turns the value <see cref="Command"/> returns into the answer, if it returns one value.</summary>
            public Func<object?, TResult>? FromValue;
        }

        /// <summary>Translates a terminal operator into the plan for answering it.</summary>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="expression">The query.</param>
        private TerminalPlan<TResult> PlanTerminal<TResult>(Expression expression)
        {
            if (expression is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable))
                throw Unsupported(expression);

            var name = call.Method.Name;

            // Only the (source) and (source, lambda) overloads are translated - not,
            // for example, FirstOrDefault(source, predicate, defaultValue).
            if (call.Arguments.Count > 2 || (name == "Contains" && call.Arguments.Count != 2))
                throw Unsupported(call);

            // table.Single(x => x.Key == value): answered from the identity map
            // when the context already tracks that row, as in LINQ to SQL.
            if (name is "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" && FindTrackedByKey(call) is { } tracked)
                return new TerminalPlan<TResult> { Immediate = () => (TResult)(object)tracked };

            var model = Translate(call.Arguments[0]);

            // Counting groups needs only their keys, which GROUP BY gives.
            if (name is "Count" or "LongCount" or "Any" && model.IsGrouped && model.Body == model.GroupParameter)
                model.Body = Expression.Property(model.GroupParameter!, "Key");

            // Groups made in memory: the operator runs in memory on them too.
            if (NeedsGroupsInMemory(model))
            {
                var groupedModel = model;
                return new TerminalPlan<TResult>
                {
                    Immediate = () =>
                    {
                        var results = RunGroupsInMemory(groupedModel);
                        var elementType = groupedModel.Body.Type;
                        var queryable = typeof(Queryable).GetMethods()
                            .First(m => m.Name == nameof(Queryable.AsQueryable) && m.IsGenericMethodDefinition)
                            .MakeGenericMethod(elementType)
                            .Invoke(null, new object[] { CastList(results, elementType) })!;

                        var arguments = new List<Expression> { Expression.Constant(queryable, typeof(IQueryable<>).MakeGenericType(elementType)) };
                        arguments.AddRange(call.Arguments.Skip(1));
                        return (TResult)Expression.Lambda(Expression.Call(call.Method, arguments)).Compile().DynamicInvoke()!;
                    },
                };
            }

            switch (name)
            {
                case "First":
                case "FirstOrDefault":
                case "Single":
                case "SingleOrDefault":
                {
                    if (call.Arguments.Count == 2)
                        model = Where(model, Lambda(call.Arguments[1]), name);

                    if (model.IsGrouped && model.Body == model.GroupParameter)
                        model = Wrap(model);

                    // One row answers First; two are enough to tell Single there is more than one.
                    int limit = name.StartsWith("First", StringComparison.Ordinal) ? 1 : 2;
                    model.Take = model.Take is int take ? Math.Min(take, limit) : limit;

                    return new TerminalPlan<TResult>
                    {
                        Command = BuildSequence(model),
                        FromRows = rows => name switch
                        {
                            "First" => rows.First(),
                            "FirstOrDefault" => rows.FirstOrDefault()!,
                            "Single" => rows.Single(),
                            _ => rows.SingleOrDefault()!,
                        },
                    };
                }

                case "Count":
                case "LongCount":
                {
                    if (call.Arguments.Count == 2)
                        model = Where(model, Lambda(call.Arguments[1]), name);

                    return new TerminalPlan<TResult>
                    {
                        Command = BuildCount(model),
                        FromValue = count => (TResult)ValueConverter.ConvertValue(count, typeof(TResult))!,
                    };
                }

                case "Any":
                {
                    if (call.Arguments.Count == 2)
                        model = Where(model, Lambda(call.Arguments[1]), name);

                    return new TerminalPlan<TResult>
                    {
                        Command = BuildExists(model),
                        FromValue = found => (TResult)(object)ExistsResult(found),
                    };
                }

                case "All":
                {
                    // Every row matches when no row fails to match.
                    if (model.IsPaged)
                        model = Wrap(model);

                    var predicate = Substitute(Lambda(call.Arguments[1]), model.Body);
                    AddCondition(model, Expression.Not(predicate));

                    return new TerminalPlan<TResult>
                    {
                        Command = BuildExists(model),
                        FromValue = found => (TResult)(object)!ExistsResult(found),
                    };
                }

                case "Contains":
                {
                    // query.Contains(item): is there a row equal to the item?
                    if (model.IsPaged)
                        model = Wrap(model);

                    var item = call.Arguments[1];
                    AddCondition(model, Expression.Equal(model.Body, item.Type == model.Body.Type ? item : Expression.Convert(item, model.Body.Type)));

                    return new TerminalPlan<TResult>
                    {
                        Command = BuildExists(model),
                        FromValue = found => (TResult)(object)ExistsResult(found),
                    };
                }

                case "Sum":
                case "Min":
                case "Max":
                case "Average":
                    return new TerminalPlan<TResult>
                    {
                        Command = BuildAggregate(model, name, call.Arguments.Count == 2 ? Lambda(call.Arguments[1]) : null),
                        FromValue = result => AggregateResult<TResult>(result, name),
                    };
            }

            throw Unsupported(call);
        }

        // ---- expression tree -> model ------------------------------------------------------

        /// <summary>A new source for an entity type, with the statement's next alias.</summary>
        /// <param name="entityType">The entity type.</param>
        private QuerySource NewSource(Type entityType)
        {
            var alias = NextAlias("t");
            return new QuerySource(Expression.Parameter(entityType, alias.Trim('[', ']')), alias);
        }

        /// <summary>The statement's next alias with the given prefix, e.g. [t3].</summary>
        /// <param name="prefix">The prefix.</param>
        private string NextAlias(string prefix)
        {
            var alias = "[" + prefix + _aliasCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            _aliasCount++;
            return alias;
        }

        /// <summary>Builds the model of a query expression.</summary>
        /// <param name="e">The query expression.</param>
        private QueryModel Translate(Expression e)
        {
            if (e is ConstantExpression { Value: IEntityTable table })
            {
                if (!ReferenceEquals(table.Context, _context))
                    throw new NotSupportedException("A query cannot combine tables of different DataContext instances.");

                var source = NewSource(table.ElementType);
                source.Function = table as ITableFunction;
                return new QueryModel(source);
            }

            if (e is MethodCallExpression call && call.Method.DeclaringType == typeof(Queryable))
                return TranslateCall(call);

            // A query written inline, e.g. "dc.GetTable<T>()" inside a query expression:
            // it can be evaluated on its own, and gives a query of this provider.
            if (!HasFreeParameters(e))
            {
                var value = Evaluate(e);
                if (value is IQueryable query && query.Provider is QueryProvider && !ReferenceEquals(query.Expression, e))
                    return Translate(query.Expression);
            }

            throw Unsupported(e);
        }

        /// <summary>Applies one Queryable operator to the model of its source.</summary>
        /// <param name="call">The operator call.</param>
        private QueryModel TranslateCall(MethodCallExpression call)
        {
            var name = call.Method.Name;
            var args = call.Arguments;

            // The overloads that take an IEqualityComparer or IComparer have no SQL equivalent.
            if (args.Skip(1).Any(a => IsComparer(a.Type)))
                throw Unsupported(call);

            switch (name)
            {
                case "Where" when args.Count == 2:
                    return Where(Translate(args[0]), Lambda(args[1]), name);

                case "OrderBy" when args.Count == 2:
                case "OrderByDescending" when args.Count == 2:
                case "ThenBy" when args.Count == 2:
                case "ThenByDescending" when args.Count == 2:
                {
                    var model = Translate(args[0]);
                    if (model.IsPaged)
                        model = Wrap(model);

                    AddOrdering(model, name, Substitute(Lambda(args[1]), model.Body));
                    return model;
                }

                case "Skip" when args.Count == 2 && args[1].Type == typeof(int):
                {
                    var model = Translate(args[0]);
                    int count = Math.Max(0, Convert.ToInt32(Evaluate(args[1]), System.Globalization.CultureInfo.InvariantCulture));

                    if (model.Take is int take)
                        model.Take = Math.Max(0, take - count);

                    model.Skip += count;
                    return model;
                }

                case "Take" when args.Count == 2 && args[1].Type == typeof(int):
                {
                    var model = Translate(args[0]);
                    int count = Math.Max(0, Convert.ToInt32(Evaluate(args[1]), System.Globalization.CultureInfo.InvariantCulture));

                    model.Take = model.Take is int take ? Math.Min(take, count) : count;
                    return model;
                }

                case "Select" when args.Count == 2:
                {
                    var model = Translate(args[0]);
                    var selector = Lambda(args[1]);
                    if (selector.Parameters.Count != 1)
                        throw Unsupported(call);

                    // DISTINCT applies to what was selected before; a new projection works on its rows.
                    if (model.Distinct)
                        model = Wrap(model);

                    model.Body = Substitute(selector, model.Body);
                    return model;
                }

                case "Distinct" when args.Count == 1:
                {
                    var model = Translate(args[0]);
                    if (model.IsPaged || model.IsGrouped && model.Body == model.GroupParameter)
                        model = Wrap(model);

                    // As in LINQ to SQL, an ordering before Distinct does not survive it:
                    // order after Distinct instead.
                    model.Orderings.Clear();
                    model.CurrentOrderingEnd = 0;
                    model.Distinct = true;
                    return model;
                }

                case "GroupBy" when args.Count >= 2 && args.Count <= 4:
                    return GroupBy(call);

                case "Join" when args.Count == 5:
                {
                    var outer = Joinable(Translate(args[0]));
                    var inner = Joinable(Translate(args[1]));

                    var outerKey = Substitute(Lambda(args[2]), outer.Body);
                    var innerKey = Substitute(Lambda(args[3]), inner.Body);
                    var outerBody = outer.Body;

                    Merge(outer, inner, KeyEquality(outerKey, innerKey));
                    outer.Body = Substitute(Lambda(args[4]), outerBody, inner.Body);
                    return outer;
                }

                case "GroupJoin" when args.Count == 5:
                {
                    // join ... into g: each outer row gets the matching inner rows as a collection,
                    // which a later SelectMany (with DefaultIfEmpty for a left join), an aggregate,
                    // or the result itself uses.
                    var outer = Joinable(Translate(args[0]));
                    var innerType = ElementTypeOf(args[1].Type) ?? throw Unsupported(call);

                    var collection = Expression.Parameter(typeof(IEnumerable<>).MakeGenericType(innerType), "g");
                    outer.GroupJoins[collection] = new GroupJoinInfo(args[1], Substitute(Lambda(args[2]), outer.Body), Lambda(args[3]));
                    outer.Body = Substitute(Lambda(args[4]), outer.Body, collection);
                    return outer;
                }

                case "SelectMany" when args.Count == 2 || args.Count == 3:
                {
                    var outer = Joinable(Translate(args[0]));

                    var collection = Lambda(args[1]);
                    if (collection.Parameters.Count != 1)
                        throw Unsupported(call);

                    var outerBody = outer.Body;
                    QueryModel inner;

                    if (ContainsParameter(collection.Body, collection.Parameters[0]))
                    {
                        // Over a collection of the outer row: a collection navigation property, a
                        // GroupJoin's collection, or another query whose Where refers to the row.
                        var navigation = Substitute(collection, outerBody);
                        var child = TranslateCollection(navigation, outer);

                        if (child is null || !ReferenceEquals(child.Outer, outer))
                            throw new NotSupportedException(
                                "SelectMany is supported over another table, a collection navigation property of the query's rows, " +
                                "or the collection of a join ... into.");

                        if (child.IsPaged || child.Distinct || child.IsGrouped)
                            throw new NotSupportedException("Skip, Take, Distinct and GroupBy are not supported on the collection of a SelectMany.");

                        var first = child.Sources[0];

                        if (child.LeftJoin)
                        {
                            // DefaultIfEmpty: a LEFT OUTER JOIN, whose conditions all belong in its ON clause.
                            var on = child.Correlation
                                ?? throw new NotSupportedException("DefaultIfEmpty is supported on the collection of a join ... into or a collection navigation property.");

                            foreach (var where in child.Wheres)
                                on = Expression.AndAlso(on, where);

                            first.Kind = JoinKind.Left;
                            first.JoinCondition = on;
                            child.Wheres.Clear();
                        }
                        else
                        {
                            // A collection navigation property (or join ... into) joins on its key; another
                            // query whose Where refers to the outer row is a cross join narrowed by that Where.
                            first.Kind = child.Correlation is null ? JoinKind.Cross : JoinKind.Inner;
                            first.JoinCondition = child.Correlation;
                        }

                        child.Correlation = null;
                        child.Outer = null;

                        outer.Sources.AddRange(child.Sources);
                        outer.Wheres.AddRange(child.Wheres);
                        inner = child;
                    }
                    else
                    {
                        inner = Joinable(Translate(StripConvert(collection.Body)));
                        Merge(outer, inner, null);
                    }

                    outer.Body = args.Count == 3
                        ? Substitute(Lambda(args[2]), outerBody, inner.Body)
                        : inner.Body;
                    return outer;
                }

                case "Union" when args.Count == 2:
                case "Concat" when args.Count == 2:
                case "Intersect" when args.Count == 2:
                case "Except" when args.Count == 2:
                {
                    var first = Translate(args[0]);
                    var second = Translate(args[1]);

                    if (NeedsGroupsInMemory(first) || NeedsGroupsInMemory(second) ||
                        (first.IsGrouped && first.Body == first.GroupParameter) || (second.IsGrouped && second.Body == second.GroupParameter))
                        throw new NotSupportedException($"{name} of groups is not supported. Select the groups' keys and aggregates first.");

                    var setOperator = name switch
                    {
                        "Union" => "UNION",
                        "Concat" => "UNION ALL",
                        "Intersect" => "INTERSECT",
                        _ => "EXCEPT",
                    };

                    var table = new DerivedTable(first, setOperator, second);
                    if (new DerivedTable(second, null, null).Shape != table.Shape)
                        throw new NotSupportedException($"The two sides of {name} must select the same kind of rows.");

                    var alias = NextAlias("t");
                    return new QueryModel(new QuerySource(Expression.Parameter(first.Body.Type, alias.Trim('[', ']')), alias, table));
                }

                case "OfType" when args.Count == 1:
                case "Cast" when args.Count == 1:
                {
                    var model = Translate(args[0]);
                    var target = call.Method.GetGenericArguments()[0];
                    return ConvertElements(model, target, filter: name == "OfType");
                }

                case "AsQueryable" when args.Count == 1:
                    return Translate(args[0]);
            }

            throw Unsupported(call);
        }

        /// <summary>
        /// OfType&lt;T&gt; / Cast&lt;T&gt;: the elements as <typeparamref name="T"/> -
        /// for OfType, only the rows of that class of an inheritance hierarchy.
        /// </summary>
        /// <param name="model">The query.</param>
        /// <param name="target">The type converted to.</param>
        /// <param name="filter">True for OfType: keep only the rows of the type.</param>
        private QueryModel ConvertElements(QueryModel model, Type target, bool filter)
        {
            var type = model.Body.Type;
            if (target == type)
                return model;

            if (target.IsAssignableFrom(type))
            {
                model.Body = Expression.Convert(model.Body, target);
                return model;
            }

            if (!IsEntity(type) || !type.IsAssignableFrom(target))
            {
                if (!filter && (IsNumeric(type) || Nullable.GetUnderlyingType(target) == type || Nullable.GetUnderlyingType(type) == target))
                {
                    model.Body = Expression.Convert(model.Body, target);
                    return model;
                }

                throw new NotSupportedException($"{(filter ? "OfType" : "Cast")}<{target.Name}> is not supported on a sequence of {type.Name}.");
            }

            if (filter)
            {
                if (model.IsPaged)
                    model = Wrap(model);

                AddCondition(model, Expression.TypeIs(model.Body, target));
            }

            model.Body = Expression.Convert(model.Body, target);
            return model;
        }

        /// <summary>
        /// GroupBy in its four forms: (key), (key, element), (key, result) and
        /// (key, element, result). After it, the query's body is the group -
        /// or the result selector applied to the group - and conditions are
        /// HAVING conditions.
        /// </summary>
        /// <param name="call">The GroupBy call.</param>
        private QueryModel GroupBy(MethodCallExpression call)
        {
            var args = call.Arguments;
            var model = Translate(args[0]);

            if (model.IsPaged || model.Distinct || model.IsGrouped)
                model = Wrap(model);

            var keySelector = Lambda(args[1]);
            LambdaExpression? elementSelector = null;
            LambdaExpression? resultSelector = null;

            if (args.Count == 3)
            {
                var third = Lambda(args[2]);
                if (third.Parameters.Count == 1)
                    elementSelector = third;
                else
                    resultSelector = third;
            }
            else if (args.Count == 4)
            {
                elementSelector = Lambda(args[2]);
                resultSelector = Lambda(args[3]);
            }

            var key = Substitute(keySelector, model.Body);
            var element = elementSelector is null ? model.Body : Substitute(elementSelector, model.Body);

            var group = Expression.Parameter(typeof(IGrouping<,>).MakeGenericType(key.Type, element.Type), "g");

            model.GroupParameter = group;
            model.GroupKey = key;
            model.GroupElement = element;

            // An ordering of the rows means nothing for the groups.
            model.Orderings.Clear();
            model.CurrentOrderingEnd = 0;

            // The result selector's key is the group's Key, so it can be used both in SQL and in memory.
            model.Body = resultSelector is null
                ? group
                : Substitute(resultSelector, Expression.Property(group, "Key"), group);

            return model;
        }

        /// <summary>
        /// Builds the model of a sequence used inside a condition or a
        /// projection - the source of an Any, Count, Sum, Contains, ... - as a
        /// subquery of <paramref name="scope"/>: a collection navigation
        /// property of one of the query's rows, the collection of a
        /// join ... into, or another query, possibly narrowed by Where,
        /// projected by Select, filtered by OfType or made a left join by
        /// DefaultIfEmpty. Returns null if the expression is none of these.
        /// </summary>
        /// <param name="e">The sequence expression.</param>
        /// <param name="scope">The query it is used in.</param>
        private QueryModel? TranslateCollection(Expression e, QueryModel scope)
        {
            e = StripConvert(e);

            if (e is MethodCallExpression call &&
                (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(Queryable)))
            {
                var args = call.Arguments;
                switch (call.Method.Name)
                {
                    case "Where" when args.Count == 2:
                    {
                        var model = TranslateCollection(args[0], scope);
                        if (model is null) return null;

                        var predicate = Lambda(args[1]);
                        if (predicate.Parameters.Count != 1)
                            throw Unsupported(call);

                        if (model.IsPaged)
                            throw new NotSupportedException("Where after Skip or Take is not supported inside a condition.");

                        AddCondition(model, Substitute(predicate, model.Body));
                        return model;
                    }

                    case "Select" when args.Count == 2:
                    {
                        var model = TranslateCollection(args[0], scope);
                        if (model is null) return null;

                        var selector = Lambda(args[1]);
                        if (selector.Parameters.Count != 1)
                            throw Unsupported(call);

                        model.Body = Substitute(selector, model.Body);
                        return model;
                    }

                    case "OfType" when args.Count == 1:
                    case "Cast" when args.Count == 1:
                    {
                        var model = TranslateCollection(args[0], scope);
                        return model is null ? null : ConvertElements(model, call.Method.GetGenericArguments()[0], filter: call.Method.Name == "OfType");
                    }

                    case "DefaultIfEmpty" when args.Count == 1:
                    {
                        var model = TranslateCollection(args[0], scope);
                        if (model is not null)
                            model.LeftJoin = true;
                        return model;
                    }

                    case "AsEnumerable" when args.Count == 1:
                    case "AsQueryable" when args.Count == 1:
                        return TranslateCollection(args[0], scope);
                }
            }

            // g from "join ... into g": the inner rows whose key equals the outer row's key.
            if (e is ParameterExpression parameter && FindGroupJoin(parameter, scope) is { } groupJoin)
            {
                var model = Translate(groupJoin.Inner);
                if (model.IsPaged || model.Distinct || model.IsGrouped)
                    throw new NotSupportedException("Skip, Take, Distinct and GroupBy are not supported on the inner sequence of a join ... into.");

                model.Correlation = KeyEquality(groupJoin.OuterKey, Substitute(groupJoin.InnerKey, model.Body));
                model.Outer = scope;
                return model;
            }

            // x.Children: the child rows whose foreign key holds x's key.
            if (e is MemberExpression { Member: PropertyInfo property } member && member.Expression is not null &&
                property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(EntitySet<>))
            {
                if (!IsRowExpression(member.Expression, scope))
                    return null;

                var ownerMeta = EntityMetadata.For(member.Expression.Type);
                var collection = ownerMeta.Collections.FirstOrDefault(c => c.Property.Name == property.Name);
                if (collection is null)
                    return null;

                var association = collection.Association;
                var childType = association.ChildType;
                var ownerKeys = association.OwnerKey;

                // The owner may be typed as a base class of the type that declares the key properties.
                Expression ownerRow = ownerKeys.All(k => k.DeclaringType!.IsAssignableFrom(member.Expression.Type))
                    ? member.Expression
                    : Expression.Convert(member.Expression, collection.OwnerType);

                var child = NewSource(childType);
                Expression? correlation = null;
                for (int i = 0; i < ownerKeys.Count; i++)
                {
                    var equal = Equal(Expression.Property(child.Parameter, association.ChildKey[i]), Expression.Property(ownerRow, ownerKeys[i]));
                    correlation = correlation is null ? equal : Expression.AndAlso(correlation, equal);
                }

                return new QueryModel(child) { Correlation = correlation, Outer = scope };
            }

            // Another query, e.g. dc.GetTable<T>().Where(x => x.Fk == row.Key).
            if (typeof(IQueryable).IsAssignableFrom(e.Type))
            {
                var model = Translate(e);
                model.Outer = scope;
                return model;
            }

            return null;
        }

        /// <summary>The GroupJoin collection a parameter stands for, in the query or a query around it, or null.</summary>
        /// <param name="parameter">The parameter.</param>
        /// <param name="scope">The query.</param>
        private static GroupJoinInfo? FindGroupJoin(ParameterExpression parameter, QueryModel scope)
        {
            for (var model = scope; model is not null; model = model.Outer)
            {
                if (model.GroupJoins.TryGetValue(parameter, out var info))
                    return info;
            }

            return null;
        }

        /// <summary>
        /// True if an expression stands for a row of the query or of a query
        /// around it: a source parameter, possibly followed by reference
        /// navigation properties.
        /// </summary>
        /// <param name="e">The expression.</param>
        /// <param name="scope">The query.</param>
        private static bool IsRowExpression(Expression e, QueryModel scope)
        {
            e = StripConvert(e);
            while (e is MemberExpression member && member.Expression is not null && typeof(BaseEntity).IsAssignableFrom(member.Type))
                e = StripConvert(member.Expression);

            if (e is not ParameterExpression parameter)
                return false;

            for (var model = scope; model is not null; model = model.Outer)
            {
                if (model.Find(parameter) is not null)
                    return true;
            }

            return false;
        }

        /// <summary>Adds an OrderBy, OrderByDescending, ThenBy or ThenByDescending key.</summary>
        /// <param name="model">The model.</param>
        /// <param name="name">The operator.</param>
        /// <param name="key">The key, written over the sources.</param>
        private static void AddOrdering(QueryModel model, string name, Expression key)
        {
            bool descending = name.EndsWith("Descending", StringComparison.Ordinal);

            // A new OrderBy becomes the main ordering, and its ThenBys follow it;
            // the keys of any earlier OrderBy are kept after them, as tie-breakers.
            if (name.StartsWith("OrderBy", StringComparison.Ordinal))
            {
                model.Orderings.Insert(0, (key, descending));
                model.CurrentOrderingEnd = 1;
            }
            else
            {
                model.Orderings.Insert(model.CurrentOrderingEnd, (key, descending));
                model.CurrentOrderingEnd++;
            }
        }

        /// <summary>
        /// Adds a Where (or a terminal operator's predicate) to a query. After
        /// Skip or Take, the query is first made a derived table, as the
        /// condition applies to the rows it returns.
        /// </summary>
        /// <param name="model">The query.</param>
        /// <param name="predicate">The predicate.</param>
        /// <param name="operatorName">The operator, for the error message.</param>
        /// <returns>The query the condition was added to.</returns>
        private QueryModel Where(QueryModel model, LambdaExpression predicate, string operatorName)
        {
            if (predicate.Parameters.Count != 1)
                throw new NotSupportedException($"{operatorName} with an index parameter is not supported.");

            if (model.IsPaged)
                model = Wrap(model);

            AddCondition(model, Substitute(predicate, model.Body));
            return model;
        }

        /// <summary>
        /// Adds a condition, already written over the sources, to the model:
        /// to WHERE, or after GroupBy to HAVING.
        /// </summary>
        /// <param name="model">The model.</param>
        /// <param name="condition">The condition.</param>
        private static void AddCondition(QueryModel model, Expression condition)
        {
            if (model.IsGrouped)
                model.Havings.Add(condition);
            else
                model.Wheres.Add(condition);
        }

        /// <summary>
        /// A query that can be one side of a join: itself, or - after Skip,
        /// Take, Distinct or GroupBy - a derived table of it.
        /// </summary>
        /// <param name="model">The query.</param>
        private QueryModel Joinable(QueryModel model) =>
            model.IsPaged || model.Distinct || model.IsGrouped ? Wrap(model) : model;

        /// <summary>
        /// Makes a query a derived table - "SELECT ... FROM (the query) AS [tN]" -
        /// so that operators SQL applies before paging, DISTINCT or GROUP BY
        /// (a WHERE, an ORDER BY, a join) can apply to its results. The new
        /// query's rows are the old query's rows, and keep the old ordering
        /// where it can be expressed over them.
        /// </summary>
        /// <param name="inner">The query.</param>
        private QueryModel Wrap(QueryModel inner)
        {
            if (NeedsGroupsInMemory(inner) || (inner.IsGrouped && inner.Body == inner.GroupParameter))
                throw new NotSupportedException(
                    "This query needs the elements of each group, which are made in memory; an operator after it cannot run in SQL. " +
                    "Call AsEnumerable() first.");

            var table = new DerivedTable(inner, null, null);
            var alias = NextAlias("t");
            var source = new QuerySource(Expression.Parameter(inner.Body.Type, alias.Trim('[', ']')), alias, table);
            var outer = new QueryModel(source) { Outer = inner.Outer };

            foreach (var (key, descending) in inner.Orderings)
            {
                var mapped = OrderingOverDerived(key, inner, table, source.Parameter);
                if (mapped is null)
                    break;   // the rest only broke ties of a key that is gone

                outer.Orderings.Add((mapped, descending));
            }

            outer.CurrentOrderingEnd = outer.Orderings.Count;
            return outer;
        }

        /// <summary>
        /// An ordering key of a query written over the rows of a derived table
        /// of it, or null if it cannot be: for whole entities, the same key; for
        /// objects with members, the member the key was selected as; for single
        /// values, the value itself.
        /// </summary>
        /// <param name="key">The key, written over the inner query's sources.</param>
        /// <param name="inner">The inner query.</param>
        /// <param name="table">The derived table.</param>
        /// <param name="row">The parameter for the derived table's rows.</param>
        private static Expression? OrderingOverDerived(Expression key, QueryModel inner, DerivedTable table, ParameterExpression row)
        {
            switch (table.Shape)
            {
                case DerivedShape.Entity when StripConvert(inner.Body) is ParameterExpression entity && inner.Find(entity) is not null:
                {
                    var collector = new ParameterCollector();
                    collector.Visit(key);
                    if (collector.Parameters.Any(p => p != entity && !collector.Declared.Contains(p)))
                        return null;

                    Expression replacement = entity.Type == row.Type ? row : Expression.Convert(row, entity.Type);
                    return new ParameterReplacer(new Dictionary<ParameterExpression, Expression> { [entity] = replacement }).Visit(key);
                }

                case DerivedShape.Members:
                {
                    var values = DerivedTable.MemberValues(inner.Body, table.Members);
                    for (int i = 0; i < values.Count; i++)
                    {
                        if (values[i].ToString() == key.ToString())
                            return Expression.Property(row, table.Members[i]);
                    }

                    return null;
                }

                case DerivedShape.Scalar:
                    return inner.Body.ToString() == key.ToString() ? row : null;
            }

            return null;
        }

        /// <summary>
        /// Adds another query's tables and conditions to a model, joining its
        /// first table on the given condition (a cross join when null).
        /// </summary>
        /// <param name="outer">The model joined to.</param>
        /// <param name="inner">The query joined.</param>
        /// <param name="condition">The ON condition, or null for a cross join.</param>
        private static void Merge(QueryModel outer, QueryModel inner, Expression? condition)
        {
            inner.Sources[0].Kind = condition is null ? JoinKind.Cross : JoinKind.Inner;
            inner.Sources[0].JoinCondition = condition;
            outer.Sources.AddRange(inner.Sources);
            outer.Wheres.AddRange(inner.Wheres);
            outer.Orderings.AddRange(inner.Orderings);

            foreach (var pair in inner.GroupJoins)
                outer.GroupJoins[pair.Key] = pair.Value;
        }

        /// <summary>
        /// The condition that two join keys are equal: a single comparison, or
        /// one per member for composite keys written as anonymous objects
        /// (<c>new { a.X, a.Y } equals new { b.X, b.Y }</c>).
        /// </summary>
        /// <param name="outerKey">The first sequence's key.</param>
        /// <param name="innerKey">The second sequence's key.</param>
        private static Expression KeyEquality(Expression outerKey, Expression innerKey)
        {
            if (outerKey is NewExpression outerNew && innerKey is NewExpression innerNew)
            {
                if (outerNew.Arguments.Count != innerNew.Arguments.Count || outerNew.Arguments.Count == 0)
                    throw new NotSupportedException("The two keys of a join must have the same members.");

                Expression? all = null;
                for (int i = 0; i < outerNew.Arguments.Count; i++)
                {
                    var equal = Equal(outerNew.Arguments[i], innerNew.Arguments[i]);
                    all = all is null ? equal : Expression.AndAlso(all, equal);
                }

                return all!;
            }

            return Equal(outerKey, innerKey);
        }

        /// <summary>An equality between two values, lifting one side to Nullable if only the other is.</summary>
        /// <param name="left">The first value.</param>
        /// <param name="right">The second value.</param>
        private static Expression Equal(Expression left, Expression right)
        {
            if (left.Type != right.Type)
            {
                if (Nullable.GetUnderlyingType(left.Type) == right.Type)
                    right = Expression.Convert(right, left.Type);
                else if (Nullable.GetUnderlyingType(right.Type) == left.Type)
                    left = Expression.Convert(left, right.Type);
                else
                    throw new NotSupportedException($"A key of type {left.Type.Name} cannot be compared with one of type {right.Type.Name}.");
            }

            return Expression.Equal(left, right);
        }

        // ---- groups made in memory -------------------------------------------------------

        /// <summary>
        /// True if a grouped query needs each group's elements, not just its
        /// key and aggregates: it returns the groups themselves, or a
        /// projection uses a group as a whole (<c>new { g.Key, Items = g }</c>).
        /// Such a query reads the rows with their keys and groups them in
        /// memory, as LINQ to SQL does.
        /// </summary>
        /// <param name="model">The query.</param>
        private static bool NeedsGroupsInMemory(QueryModel model)
        {
            if (!model.IsGrouped)
                return false;

            // Grouping by a whole entity (x => x.Parent): the rows are read with
            // the entity and grouped by it in memory, where the identity map
            // makes one object of each row.
            var groupKey = model.GroupKey!;
            var parts = DerivedTable.MembersOf(groupKey) is { } names ? DerivedTable.MemberValues(groupKey, names) : new[] { groupKey };
            if (parts.Any(part => IsEntity(part.Type)))
                return true;

            var group = model.GroupParameter!;
            var finder = new WholeGroupFinder(group);

            finder.Visit(model.Body);
            foreach (var having in model.Havings) finder.Visit(having);
            foreach (var (key, _) in model.Orderings) finder.Visit(key);

            return finder.Found;
        }

        /// <summary>
        /// The query of the rows a grouped query groups: each row as a
        /// (key, element) pair, without the grouping.
        /// </summary>
        /// <param name="model">The grouped query.</param>
        private static QueryModel UngroupedRows(QueryModel model)
        {
            var pairType = typeof(KeyValuePair<,>).MakeGenericType(model.GroupKey!.Type, model.GroupElement!.Type);
            var constructor = pairType.GetConstructor(new[] { model.GroupKey.Type, model.GroupElement.Type })!;

            var rows = new QueryModel(model.Sources[0]) { Outer = model.Outer };
            rows.Sources.Clear();
            rows.Sources.AddRange(model.Sources);
            rows.Wheres.AddRange(model.Wheres);
            foreach (var pair in model.GroupJoins)
                rows.GroupJoins[pair.Key] = pair.Value;

            rows.Body = Expression.New(constructor, model.GroupKey, model.GroupElement);
            return rows;
        }

        /// <summary>
        /// Runs a grouped query whose groups are needed whole: reads the rows
        /// with their keys, groups them in memory, and applies the HAVING
        /// conditions, the ordering, the paging and the projection to the
        /// groups in memory.
        /// </summary>
        /// <param name="model">The grouped query.</param>
        /// <returns>The results, as objects of the query's element type.</returns>
        private System.Collections.IList RunGroupsInMemory(QueryModel model)
        {
            var method = GroupsInMemoryMethod.MakeGenericMethod(model.GroupKey!.Type, model.GroupElement!.Type);
            try
            {
                return (System.Collections.IList)method.Invoke(this, new object[] { model })!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>The generic body of <see cref="RunGroupsInMemory"/>.</summary>
        /// <typeparam name="TKey">The key type.</typeparam>
        /// <typeparam name="TElement">The element type.</typeparam>
        /// <param name="model">The grouped query.</param>
        private System.Collections.IList GroupsInMemory<TKey, TElement>(QueryModel model)
        {
            var group = model.GroupParameter!;
            var rows = _context.ReadQuery<KeyValuePair<TKey, TElement>>(BuildSequence(UngroupedRows(model)));

            IEnumerable<IGrouping<TKey, TElement>> groups = rows.GroupBy(r => r.Key, r => r.Value).ToList();

            foreach (var having in model.Havings)
            {
                var test = Expression.Lambda<Func<IGrouping<TKey, TElement>, bool>>(having, group).Compile();
                groups = groups.Where(test).ToList();
            }

            if (model.Orderings.Count > 0)
            {
                IOrderedEnumerable<IGrouping<TKey, TElement>>? ordered = null;
                foreach (var (key, descending) in model.Orderings)
                {
                    var selector = Expression.Lambda<Func<IGrouping<TKey, TElement>, object?>>(Expression.Convert(key, typeof(object)), group).Compile();
                    ordered = ordered is null
                        ? (descending ? groups.OrderByDescending(selector) : groups.OrderBy(selector))
                        : (descending ? ordered.ThenByDescending(selector) : ordered.ThenBy(selector));
                }

                groups = ordered!.ToList();
            }

            if (model.Skip > 0)
                groups = groups.Skip(model.Skip);
            if (model.Take is int take)
                groups = groups.Take(take);

            var resultType = model.Body.Type;
            var results = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(resultType))!;
            var project = Expression.Lambda(model.Body, group).Compile();

            foreach (var g in groups)
                results.Add(project.DynamicInvoke(g));

            if (model.Distinct)
                results = CastList(results.Cast<object?>().Distinct().ToList(), resultType);

            return results;
        }

        /// <summary>A List&lt;T&gt; of the given element type holding the items.</summary>
        /// <param name="items">The items.</param>
        /// <param name="elementType">The element type.</param>
        private static System.Collections.IList CastList(System.Collections.IEnumerable items, Type elementType)
        {
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
            foreach (var item in items)
                list.Add(item);
            return list;
        }

        /// <summary>
        /// The rows of a join ... into collection for one outer row, when the
        /// collection itself is part of the result (<c>select new { c, Orders = g }</c>):
        /// the inner query, narrowed to the rows whose key equals the outer
        /// row's key. Runs a query per outer row, as LINQ to SQL does.
        /// </summary>
        /// <typeparam name="TInner">The inner element type.</typeparam>
        /// <param name="inner">The inner query.</param>
        /// <param name="innerKey">The inner key selector.</param>
        /// <param name="key">The outer row's key: a value, or an anonymous object for a composite key.</param>
        private static IEnumerable<TInner> JoinedItems<TInner>(IQueryable<TInner> inner, LambdaExpression innerKey, object? key)
        {
            var row = Expression.Parameter(typeof(TInner), "x");
            var keyBody = Substitute(innerKey, row);

            Expression condition;
            if (keyBody is NewExpression composite && composite.Members is not null && key is not null)
            {
                Expression? all = null;
                for (int i = 0; i < composite.Arguments.Count; i++)
                {
                    var name = composite.Members[i].Name;
                    name = name.StartsWith("get_", StringComparison.Ordinal) ? name.Substring(4) : name;
                    var value = key.GetType().GetProperty(name)?.GetValue(key);

                    var equal = Expression.Equal(composite.Arguments[i], Expression.Constant(value, composite.Arguments[i].Type));
                    all = all is null ? equal : Expression.AndAlso(all, equal);
                }

                condition = all ?? Expression.Constant(true);
            }
            else
            {
                condition = Expression.Equal(keyBody, Expression.Constant(key, keyBody.Type));
            }

            return inner.Where(Expression.Lambda<Func<TInner, bool>>(condition, row)).ToList();
        }

        // ---- running ---------------------------------------------------------------------

        /// <summary>
        /// The source a query's body reads as a whole entity - the body is the
        /// source's parameter, possibly cast to a class of its hierarchy - or -1.
        /// </summary>
        /// <param name="model">The query.</param>
        private static int EntitySourceOfBody(QueryModel model)
        {
            var body = model.Body;
            if (body is UnaryExpression { NodeType: ExpressionType.Convert } convert && IsEntity(convert.Type))
                body = convert.Operand;

            if (body is not ParameterExpression parameter)
                return -1;

            int index = model.IndexOf(parameter);

            // A left-joined row can be missing; the projection reader turns that into null.
            return index >= 0 && model.Sources[index].Meta is not null && !model.IsGrouped &&
                   model.Sources[index].Kind is not (JoinKind.Left or JoinKind.Navigation)
                ? index
                : -1;
        }

        /// <summary>The SELECT for a query that returns rows.</summary>
        /// <param name="model">The query.</param>
        private QueryCommand BuildSequence(QueryModel model)
        {
            _parameters = new List<KeyValuePair<string, object?>>();

            string selectList;
            ProjectionPlan? plan = null;

            int entitySource = EntitySourceOfBody(model);
            if (entitySource >= 0)
                selectList = model.Sources[entitySource].Alias + ".*";
            else
                plan = BuildProjection(model, out selectList);

            var sql = SelectStatement(model, selectList, model.Distinct, includeOrdering: true);
            return new QueryCommand(sql, _parameters, plan);
        }

        /// <summary>
        /// The SELECT COUNT(*) for a query. Paging, DISTINCT and GROUP BY are
        /// counted over a derived table, so they are honoured.
        /// </summary>
        /// <param name="model">The query.</param>
        private QueryCommand BuildCount(QueryModel model)
        {
            _parameters = new List<KeyValuePair<string, object?>>();

            if (!model.IsPaged && !model.Distinct && !model.IsGrouped)
                return new QueryCommand(SelectStatement(model, "COUNT(*)", false, includeOrdering: false), _parameters, null);

            string selectList = "1 AS [c0]";
            if (model.Distinct)
            {
                int entitySource = EntitySourceOfBody(model);
                if (entitySource >= 0)
                {
                    selectList = model.Sources[entitySource].Alias + ".*";
                }
                else
                {
                    var plan = BuildProjection(model, out selectList);

                    // Two tables' columns in one derived table can repeat a name, which SQL Server rejects.
                    if (plan.Entities.Count > 1)
                        throw new NotSupportedException(
                            "Counting distinct rows of a projection that holds more than one whole entity is not supported. " +
                            "Project the key columns instead.");
                }
            }

            var inner = SelectStatement(model, selectList, model.Distinct, includeOrdering: model.IsPaged);
            return new QueryCommand("SELECT COUNT(*) FROM (" + inner + ") AS [q]", _parameters, null);
        }

        /// <summary>Builds SELECT CASE WHEN EXISTS (...) for a query.</summary>
        /// <param name="model">The query.</param>
        private QueryCommand BuildExists(QueryModel model)
        {
            _parameters = new List<KeyValuePair<string, object?>>();

            // DISTINCT does not change whether there is a row; an ordering only matters with paging.
            var inner = SelectStatement(model, "1 AS [c0]", false, includeOrdering: model.IsPaged);
            return new QueryCommand("SELECT CASE WHEN EXISTS (" + inner + ") THEN 1 ELSE 0 END", _parameters, null);
        }

        /// <summary>Reads the value <see cref="BuildExists"/>'s command returns.</summary>
        /// <param name="result">The value the command returned.</param>
        private static bool ExistsResult(object? result) =>
            Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture) != 0;

        /// <summary>
        /// Builds Sum, Min, Max or Average over a value. As in LINQ to SQL, an
        /// aggregate with no rows to work on is NULL, which throws for a
        /// non-nullable result type: cast the value to a nullable type
        /// (<c>Sum(x =&gt; (int?)x.Qty)</c>) to get null instead.
        /// </summary>
        /// <typeparam name="TResult">The aggregate's result type.</typeparam>
        /// <param name="model">The query.</param>
        /// <param name="name">The operator: Sum, Min, Max or Average.</param>
        /// <param name="selector">The value selector, or null to aggregate the query's own elements.</param>
        private QueryCommand BuildAggregate(QueryModel model, string name, LambdaExpression? selector)
        {
            if (selector is not null && model.Distinct)
                model = Wrap(model);

            _parameters = new List<KeyValuePair<string, object?>>();

            var value = selector is null ? model.Body : Substitute(selector, model.Body);
            value = ExpandGroupKey(value, model);

            int subqueriesBefore = _subqueryCount;
            var operand = Value(value, model);

            // SQL Server cannot aggregate an expression that contains a subquery or an
            // aggregate of a group; those go through a derived table too.
            bool needsDerivedTable = _subqueryCount != subqueriesBefore || model.IsGrouped;

            string sql;
            if (!model.IsPaged && !model.Distinct && !needsDerivedTable)
            {
                sql = SelectStatement(model, AggregateSql(name, operand, value.Type), false, includeOrdering: false);
            }
            else
            {
                var inner = SelectStatement(model, operand + " AS [v]", model.Distinct, includeOrdering: model.IsPaged);
                sql = "SELECT " + AggregateSql(name, "[q].[v]", value.Type) + " FROM (" + inner + ") AS [q]";
            }

            return new QueryCommand(sql, _parameters, null);
        }

        /// <summary>
        /// Reads the value an aggregate's command returns. As in LINQ to SQL, an aggregate with no
        /// rows to work on is NULL, which throws for a non-nullable result type.
        /// </summary>
        /// <typeparam name="TResult">The aggregate's result type.</typeparam>
        /// <param name="result">The value the command returned.</param>
        /// <param name="name">The operator: Sum, Min, Max or Average.</param>
        private static TResult AggregateResult<TResult>(object? result, string name)
        {
            if (result is null || result is DBNull)
            {
                if (default(TResult) is not null)
                    throw new InvalidOperationException(
                        $"{name} returned NULL (there were no rows, or every value was NULL), which cannot be returned as " +
                        $"{typeof(TResult).Name}. Cast the value to {typeof(TResult).Name}? to get null instead.");

                return default!;
            }

            return (TResult)ValueConverter.ConvertValue(result, typeof(TResult))!;
        }

        /// <summary>
        /// SUM / MIN / MAX / AVG of a value. AVG of an integer value is
        /// computed in floating point, as .NET's Average is.
        /// </summary>
        /// <param name="name">The operator: Sum, Min, Max or Average.</param>
        /// <param name="operand">The value's SQL.</param>
        /// <param name="valueType">The value's CLR type.</param>
        private static string AggregateSql(string name, string operand, Type valueType)
        {
            var type = Nullable.GetUnderlyingType(valueType) ?? valueType;

            if (name == "Average" && type != typeof(decimal) && type != typeof(double) && type != typeof(float))
                operand = "CAST(" + operand + " AS FLOAT)";

            // SQL Server has no MIN or MAX of a bit.
            if (type == typeof(bool))
                operand = "CAST(" + operand + " AS INT)";

            var function = name switch { "Sum" => "SUM", "Min" => "MIN", "Max" => "MAX", "Average" => "AVG", _ => throw new NotSupportedException(name) };
            return function + "(" + operand + ")";
        }

        /// <summary>
        /// Reads a value column of a projected row, converted to the member's
        /// type. NULL becomes null, and throws for a non-nullable value type,
        /// as it does when an entity is loaded.
        /// </summary>
        /// <typeparam name="TValue">The member's type.</typeparam>
        /// <param name="values">The row's value columns.</param>
        /// <param name="index">The column's index.</param>
        /// <param name="expression">The member, for the error message.</param>
        private static TValue ColumnValue<TValue>(object?[] values, int index, string expression)
        {
            var value = values[index];
            if (value is null)
            {
                if (default(TValue) is not null)
                    throw new InvalidOperationException(
                        $"The value of '{expression}' is NULL, which cannot be returned as {typeof(TValue).Name}. " +
                        $"Use {typeof(TValue).Name}? instead.");

                return default!;
            }

            return (TValue)ValueConverter.ConvertValue(value, typeof(TValue))!;
        }

        /// <summary>The name of the marker column that comes before a source's columns in a projection.</summary>
        /// <param name="source">The source's index.</param>
        internal static string EntityMarker(int source) => "__s" + source.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // ---- helpers -----------------------------------------------------------------------

        /// <summary>
        /// The element type of a sequence type (IQueryable&lt;T&gt;,
        /// IEnumerable&lt;T&gt;, ...), or null if it is not one.
        /// </summary>
        /// <param name="sequenceType">The type.</param>
        internal static Type? ElementTypeOf(Type sequenceType)
        {
            if (sequenceType.IsGenericType && sequenceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return sequenceType.GetGenericArguments()[0];

            foreach (var type in sequenceType.GetInterfaces())
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    return type.GetGenericArguments()[0];
            }

            return null;
        }

        /// <summary>True for IEqualityComparer&lt;T&gt; and IComparer&lt;T&gt;.</summary>
        /// <param name="type">The type.</param>
        private static bool IsComparer(Type type) =>
            type.IsGenericType &&
            (type.GetGenericTypeDefinition() == typeof(IEqualityComparer<>) || type.GetGenericTypeDefinition() == typeof(IComparer<>));

        /// <summary>The lambda of an operator argument (quoted in a Queryable call).</summary>
        /// <param name="e">The argument.</param>
        private static LambdaExpression Lambda(Expression e)
        {
            while (e.NodeType == ExpressionType.Quote)
                e = ((UnaryExpression)e).Operand;

            return e as LambdaExpression ?? throw Unsupported(e);
        }

        /// <summary>
        /// The body of a lambda with its parameters replaced by the given
        /// expressions, simplified so that reading a member of an object the
        /// query itself created (<c>new { c, o }.c</c>) is the member's own
        /// expression (<c>c</c>).
        /// </summary>
        /// <param name="lambda">The lambda.</param>
        /// <param name="values">An expression for each parameter.</param>
        private static Expression Substitute(LambdaExpression lambda, params Expression[] values)
        {
            var map = new Dictionary<ParameterExpression, Expression>();
            for (int i = 0; i < lambda.Parameters.Count; i++)
                map[lambda.Parameters[i]] = values[i];

            var replaced = new ParameterReplacer(map).Visit(lambda.Body)!;
            return new MemberSimplifier().Visit(replaced)!;
        }

        /// <summary>
        /// An expression with each <c>g.Key</c> of a grouped query replaced by
        /// the grouping key itself, so it can be translated over the sources.
        /// </summary>
        /// <param name="e">The expression.</param>
        /// <param name="model">The query.</param>
        private static Expression ExpandGroupKey(Expression e, QueryModel model)
        {
            if (!model.IsGrouped)
                return e;

            var expanded = new GroupKeyExpander(model.GroupParameter!, model.GroupKey!).Visit(e)!;
            return new MemberSimplifier().Visit(expanded)!;
        }

        /// <summary>
        /// The entity the context already tracks that a First, FirstOrDefault,
        /// Single or SingleOrDefault over a table looks up by its key - the
        /// condition, given to the operator or to a Where directly on the table,
        /// is the key properties' equality with values and nothing else - or
        /// null if the query is not of that form or the row is not tracked
        /// (the query then runs as usual).
        /// </summary>
        /// <param name="call">The operator call.</param>
        private BaseEntity? FindTrackedByKey(MethodCallExpression call)
        {
            if (!_context.ObjectTrackingEnabled)
                return null;

            var source = call.Arguments[0];
            var predicate = call.Arguments.Count == 2 ? Lambda(call.Arguments[1]) : null;

            if (predicate is null && source is MethodCallExpression { Method.Name: "Where" } whereCall &&
                whereCall.Method.DeclaringType == typeof(Queryable) && whereCall.Arguments.Count == 2)
            {
                predicate = Lambda(whereCall.Arguments[1]);
                source = whereCall.Arguments[0];
            }

            if (predicate is null || predicate.Parameters.Count != 1)
                return null;

            if (source is not ConstantExpression { Value: IEntityTable table } || table is ITableFunction || !ReferenceEquals(table.Context, _context))
                return null;

            var keys = EntityMetadata.For(table.ElementType).EffectiveKeyProperties;
            if (keys.Count == 0)
                return null;

            var parameter = predicate.Parameters[0];
            var values = new object?[keys.Count];
            var found = new bool[keys.Count];

            var terms = new List<Expression>();
            void Split(Expression e)
            {
                if (e.NodeType == ExpressionType.AndAlso)
                {
                    Split(((BinaryExpression)e).Left);
                    Split(((BinaryExpression)e).Right);
                }
                else
                {
                    terms.Add(e);
                }
            }

            Split(predicate.Body);

            foreach (var term in terms)
            {
                if (term is not BinaryExpression { NodeType: ExpressionType.Equal } equal)
                    return null;

                var property = KeyMember(equal.Left, parameter);
                var other = equal.Right;
                if (property is null)
                {
                    property = KeyMember(equal.Right, parameter);
                    other = equal.Left;
                }

                if (property is null || HasFreeParameters(other))
                    return null;

                int index = -1;
                for (int i = 0; i < keys.Count; i++)
                {
                    if (keys[i].Name == property.Name)
                        index = i;
                }

                if (index < 0 || found[index])
                    return null;

                values[index] = Evaluate(other);
                found[index] = true;
            }

            return found.All(f => f) ? _context.FindTrackedEntity(table.ElementType, values) : null;
        }

        /// <summary>The property of a row a member access reads - <c>x.Prop</c> for the given parameter - or null.</summary>
        /// <param name="e">The expression.</param>
        /// <param name="parameter">The row parameter.</param>
        private static PropertyInfo? KeyMember(Expression e, ParameterExpression parameter) =>
            StripConvert(e) is MemberExpression { Member: PropertyInfo property, Expression: ParameterExpression owner } && owner == parameter
                ? property
                : null;

        /// <summary>Removes conversions around an expression.</summary>
        /// <param name="e">The expression.</param>
        private static Expression StripConvert(Expression e)
        {
            while (e.NodeType == ExpressionType.Convert || e.NodeType == ExpressionType.ConvertChecked || e.NodeType == ExpressionType.TypeAs)
                e = ((UnaryExpression)e).Operand;
            return e;
        }

        /// <summary>True if the expression contains the given parameter.</summary>
        /// <param name="e">The expression.</param>
        /// <param name="parameter">The parameter.</param>
        private static bool ContainsParameter(Expression e, ParameterExpression parameter)
        {
            var collector = new ParameterCollector();
            collector.Visit(e);
            return collector.Parameters.Contains(parameter);
        }

        /// <summary>
        /// True if the expression uses a parameter it does not declare itself
        /// - that is, it depends on the rows of the query and cannot simply
        /// be evaluated.
        /// </summary>
        /// <param name="e">The expression.</param>
        private static bool HasFreeParameters(Expression e)
        {
            var collector = new ParameterCollector();
            collector.Visit(e);
            return collector.Parameters.Any(p => !collector.Declared.Contains(p));
        }

        /// <summary>Evaluates an expression that does not depend on any row.</summary>
        /// <param name="e">The expression.</param>
        private static object? Evaluate(Expression e)
        {
            if (e is ConstantExpression constant)
                return constant.Value;

            return Expression.Lambda(e).Compile().DynamicInvoke();
        }

        /// <summary>The exception for an expression Serios cannot translate.</summary>
        /// <param name="e">The expression.</param>
        private static NotSupportedException Unsupported(Expression e) =>
            new NotSupportedException(
                $"Serios cannot translate '{e}' to SQL. Queries support Where, OrderBy, ThenBy, Skip, Take, Select, Distinct, " +
                "GroupBy, Join, GroupJoin, SelectMany, Union, Concat, Intersect, Except, OfType, Cast, and First, Single, Count, " +
                "Any, All, Contains, Sum, Min, Max and Average; inside them, columns, navigation properties, arithmetic, and common " +
                "string, date and Math functions. Call AsEnumerable() to continue in memory, or use ExecuteQuery for hand-written SQL.");

        // ---- visitors ----------------------------------------------------------------------

        /// <summary>Replaces parameters with expressions.</summary>
        private sealed class ParameterReplacer : ExpressionVisitor
        {
            private readonly Dictionary<ParameterExpression, Expression> _map;

            /// <summary>Creates a replacer.</summary>
            /// <param name="map">The expression each parameter is replaced with.</param>
            internal ParameterReplacer(Dictionary<ParameterExpression, Expression> map) => _map = map;

            /// <inheritdoc/>
            protected override Expression VisitParameter(ParameterExpression node) =>
                _map.TryGetValue(node, out var value) ? value : node;
        }

        /// <summary>Replaces <c>g.Key</c> of a group parameter with the grouping key.</summary>
        private sealed class GroupKeyExpander : ExpressionVisitor
        {
            private readonly ParameterExpression _group;
            private readonly Expression _key;

            /// <summary>Creates an expander.</summary>
            /// <param name="group">The group parameter.</param>
            /// <param name="key">The grouping key.</param>
            internal GroupKeyExpander(ParameterExpression group, Expression key)
            {
                _group = group;
                _key = key;
            }

            /// <inheritdoc/>
            protected override Expression VisitMember(MemberExpression node) =>
                node.Expression == _group && node.Member.Name == "Key" ? _key : base.VisitMember(node);
        }

        /// <summary>
        /// Finds a use of a group parameter other than its Key and an
        /// aggregate over it (Count, Sum, ..., also after Where / Select).
        /// </summary>
        private sealed class WholeGroupFinder : ExpressionVisitor
        {
            private readonly ParameterExpression _group;

            /// <summary>Creates a finder.</summary>
            /// <param name="group">The group parameter.</param>
            internal WholeGroupFinder(ParameterExpression group) => _group = group;

            /// <summary>True once a use of the whole group has been seen.</summary>
            internal bool Found { get; private set; }

            /// <inheritdoc/>
            protected override Expression VisitMember(MemberExpression node) =>
                node.Expression == _group && node.Member.Name == "Key" ? node : base.VisitMember(node);

            /// <inheritdoc/>
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                if (IsGroupAggregate(node, _group))
                {
                    // The aggregate's own lambdas may still use the group as a whole.
                    foreach (var argument in node.Arguments.Skip(1))
                        Visit(argument);

                    var source = node.Arguments[0];
                    while (source is MethodCallExpression chained && chained.Method.DeclaringType == typeof(Enumerable))
                    {
                        foreach (var argument in chained.Arguments.Skip(1))
                            Visit(argument);
                        source = chained.Arguments[0];
                    }

                    return node;
                }

                return base.VisitMethodCall(node);
            }

            /// <inheritdoc/>
            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (node == _group)
                    Found = true;
                return node;
            }
        }

        /// <summary>
        /// True if a call is an aggregate (Count, LongCount, Sum, Min, Max,
        /// Average, Any, All) over a group, possibly after Where, Select and
        /// Distinct.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="group">The group parameter.</param>
        private static bool IsGroupAggregate(MethodCallExpression call, ParameterExpression group)
        {
            if (call.Method.DeclaringType != typeof(Enumerable) ||
                call.Method.Name is not ("Count" or "LongCount" or "Sum" or "Min" or "Max" or "Average" or "Any" or "All"))
                return false;

            var source = StripConvert(call.Arguments[0]);
            while (source is MethodCallExpression chained && chained.Method.DeclaringType == typeof(Enumerable) &&
                   chained.Method.Name is "Where" or "Select" or "Distinct")
                source = StripConvert(chained.Arguments[0]);

            return source == group;
        }

        /// <summary>
        /// Replaces a member read from an object created in the expression
        /// (an anonymous type, or an object initialiser) with the expression
        /// the member was given.
        /// </summary>
        private sealed class MemberSimplifier : ExpressionVisitor
        {
            /// <inheritdoc/>
            protected override Expression VisitMember(MemberExpression node)
            {
                var inner = Visit(node.Expression);

                switch (inner)
                {
                    case NewExpression created when created.Members is not null:
                        for (int i = 0; i < created.Members.Count; i++)
                        {
                            if (SameMember(created.Members[i], node.Member))
                                return As(created.Arguments[i], node.Type);
                        }
                        break;

                    case MemberInitExpression init:
                        foreach (var binding in init.Bindings)
                        {
                            if (binding is MemberAssignment assignment && SameMember(assignment.Member, node.Member))
                                return As(assignment.Expression, node.Type);
                        }
                        break;
                }

                return node.Update(inner);
            }

            /// <summary>The expression, converted to the given type if it is of another.</summary>
            /// <param name="e">The expression.</param>
            /// <param name="type">The type wanted.</param>
            private static Expression As(Expression e, Type type) => e.Type == type ? e : Expression.Convert(e, type);

            /// <summary>
            /// True if two members are the same - comparing by name, as an
            /// anonymous type's constructor may list its property getters
            /// (get_X) rather than its properties.
            /// </summary>
            /// <param name="a">One member.</param>
            /// <param name="b">The other member.</param>
            private static bool SameMember(MemberInfo a, MemberInfo b)
            {
                if (a == b) return true;
                if (a.DeclaringType != b.DeclaringType) return false;

                static string Name(MemberInfo m) =>
                    m.Name.StartsWith("get_", StringComparison.Ordinal) ? m.Name.Substring(4) : m.Name;

                return Name(a) == Name(b);
            }
        }

        /// <summary>Collects the parameters used in an expression, and those declared by its nested lambdas.</summary>
        private sealed class ParameterCollector : ExpressionVisitor
        {
            /// <summary>Every parameter used.</summary>
            internal HashSet<ParameterExpression> Parameters { get; } = new();

            /// <summary>Every parameter declared by a nested lambda.</summary>
            internal HashSet<ParameterExpression> Declared { get; } = new();

            /// <inheritdoc/>
            protected override Expression VisitParameter(ParameterExpression node)
            {
                Parameters.Add(node);
                return node;
            }

            /// <inheritdoc/>
            protected override Expression VisitLambda<T>(Expression<T> node)
            {
                foreach (var p in node.Parameters)
                    Declared.Add(p);

                return base.VisitLambda(node);
            }
        }
    }
}
