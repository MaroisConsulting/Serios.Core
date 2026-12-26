using System.Linq.Expressions;

namespace Serios.Core
{
    /// <summary>
    /// A query written once as a function of a context and its arguments, to
    /// run many times - LINQ to SQL's CompiledQuery:
    /// <code>
    /// static readonly Func&lt;MyDataContext, string, IQueryable&lt;Customer&gt;&gt; ByRegion =
    ///     CompiledQuery.Compile((MyDataContext db, string region) =&gt;
    ///         db.GetTable&lt;Customer&gt;().Where(c =&gt; c.Region == region));
    ///
    /// var east = ByRegion(dc, "East").ToList();
    /// </code>
    /// The function can return a query (it runs when enumerated, as any
    /// query does) or a single result (First, Count, Sum, ..., which runs
    /// when the function is called). It takes the context and up to fifteen
    /// arguments, as LINQ to SQL's does. The expression is compiled once;
    /// Serios translates the query to SQL on each call, which is quick next
    /// to the database round trip, because the SQL depends on the argument
    /// values - a null argument is compared with IS NULL, and a list argument
    /// becomes an IN list of its length.
    /// </summary>
    public static class CompiledQuery
    {
        /// <summary>Compiles a query that takes only the context.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TResult> Compile<TContext, TResult>(Expression<Func<TContext, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and one argument.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TResult> Compile<TContext, TArg1, TResult>(Expression<Func<TContext, TArg1, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and two arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TResult> Compile<TContext, TArg1, TArg2, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and three arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TResult> Compile<TContext, TArg1, TArg2, TArg3, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and four arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and five arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and six arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and seven arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and eight arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and nine arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and ten arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and eleven arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TArg11">The eleventh argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and twelve arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TArg11">The eleventh argument's type.</typeparam>
        /// <typeparam name="TArg12">The twelfth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and thirteen arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TArg11">The eleventh argument's type.</typeparam>
        /// <typeparam name="TArg12">The twelfth argument's type.</typeparam>
        /// <typeparam name="TArg13">The thirteenth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and fourteen arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TArg11">The eleventh argument's type.</typeparam>
        /// <typeparam name="TArg12">The twelfth argument's type.</typeparam>
        /// <typeparam name="TArg13">The thirteenth argument's type.</typeparam>
        /// <typeparam name="TArg14">The fourteenth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();

        /// <summary>Compiles a query that takes the context and fifteen arguments.</summary>
        /// <typeparam name="TContext">The context type.</typeparam>
        /// <typeparam name="TArg1">The first argument's type.</typeparam>
        /// <typeparam name="TArg2">The second argument's type.</typeparam>
        /// <typeparam name="TArg3">The third argument's type.</typeparam>
        /// <typeparam name="TArg4">The fourth argument's type.</typeparam>
        /// <typeparam name="TArg5">The fifth argument's type.</typeparam>
        /// <typeparam name="TArg6">The sixth argument's type.</typeparam>
        /// <typeparam name="TArg7">The seventh argument's type.</typeparam>
        /// <typeparam name="TArg8">The eighth argument's type.</typeparam>
        /// <typeparam name="TArg9">The ninth argument's type.</typeparam>
        /// <typeparam name="TArg10">The tenth argument's type.</typeparam>
        /// <typeparam name="TArg11">The eleventh argument's type.</typeparam>
        /// <typeparam name="TArg12">The twelfth argument's type.</typeparam>
        /// <typeparam name="TArg13">The thirteenth argument's type.</typeparam>
        /// <typeparam name="TArg14">The fourteenth argument's type.</typeparam>
        /// <typeparam name="TArg15">The fifteenth argument's type.</typeparam>
        /// <typeparam name="TResult">The query's result.</typeparam>
        /// <param name="query">The query.</param>
        public static Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TArg15, TResult> Compile<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TArg15, TResult>(
            Expression<Func<TContext, TArg1, TArg2, TArg3, TArg4, TArg5, TArg6, TArg7, TArg8, TArg9, TArg10, TArg11, TArg12, TArg13, TArg14, TArg15, TResult>> query)
            where TContext : DataContext =>
            (query ?? throw new ArgumentNullException(nameof(query))).Compile();
    }
}
