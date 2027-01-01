using System.Linq.Expressions;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Async versions of the LINQ operators that run a query: they wait for the database without holding a
    /// thread. They work on queries made from a context (<c>dc.GetTable&lt;T&gt;()</c> and the operators chained
    /// on it) and throw <see cref="InvalidOperationException"/> on any other <see cref="IQueryable{T}"/>.
    ///
    /// A context is not thread-safe: do not start another operation on it before the one awaited has finished.
    /// Related rows that load options fetch, and navigation properties that load lazily, are still read
    /// synchronously. To use a TransactionScope across an await, create it with
    /// <c>TransactionScopeAsyncFlowOption.Enabled</c>.
    /// </summary>
    public static class QueryableAsyncExtensions
    {
        // ---- sequences -------------------------------------------------------------------

        /// <summary>Runs the query and returns its rows as a list.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<List<T>> ToListAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default)
        {
            var provider = ProviderOf(source);
            cancellationToken.ThrowIfCancellationRequested();
            return provider.ExecuteSequenceAsync<T>(source.Expression, cancellationToken);
        }

        /// <summary>Runs the query and returns its rows as an array.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static async Task<T[]> ToArrayAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            (await source.ToListAsync(cancellationToken).ConfigureAwait(false)).ToArray();

        // ---- element operators -----------------------------------------------------------

        /// <summary>The first row. Throws if there is none.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> FirstAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "First", null, cancellationToken);

        /// <summary>The first row that matches the condition. Throws if there is none.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> FirstAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "First", predicate, cancellationToken);

        /// <summary>The first row, or the default value if there is none.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T?>(source, "FirstOrDefault", null, cancellationToken);

        /// <summary>The first row that matches the condition, or the default value if there is none.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T?> FirstOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, T?>(source, "FirstOrDefault", predicate, cancellationToken);

        /// <summary>The only row. Throws if there is none or more than one.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> SingleAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "Single", null, cancellationToken);

        /// <summary>The only row that matches the condition. Throws if there is none or more than one.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> SingleAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "Single", predicate, cancellationToken);

        /// <summary>The only row, or the default value if there is none. Throws if there is more than one.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T?> SingleOrDefaultAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T?>(source, "SingleOrDefault", null, cancellationToken);

        /// <summary>The only row that matches the condition, or the default value if there is none. Throws if there is more than one.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T?> SingleOrDefaultAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, T?>(source, "SingleOrDefault", predicate, cancellationToken);

        // ---- counting and testing --------------------------------------------------------

        /// <summary>The number of rows.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<int> CountAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, int>(source, "Count", null, cancellationToken);

        /// <summary>The number of rows that match the condition.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<int> CountAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, int>(source, "Count", predicate, cancellationToken);

        /// <summary>The number of rows, as a long.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<long> LongCountAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, long>(source, "LongCount", null, cancellationToken);

        /// <summary>The number of rows that match the condition, as a long.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<long> LongCountAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, long>(source, "LongCount", predicate, cancellationToken);

        /// <summary>Whether the query returns any row.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<bool> AnyAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, bool>(source, "Any", null, cancellationToken);

        /// <summary>Whether any row matches the condition.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<bool> AnyAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, bool>(source, "Any", predicate, cancellationToken);

        /// <summary>Whether every row matches the condition.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="predicate">The condition.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<bool> AllAsync<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) =>
            Terminal<T, bool>(source, "All", predicate, cancellationToken);

        /// <summary>Whether the query returns a row equal to the item.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="item">The value to look for.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<bool> ContainsAsync<T>(this IQueryable<T> source, T item, CancellationToken cancellationToken = default)
        {
            var provider = ProviderOf(source);
            cancellationToken.ThrowIfCancellationRequested();

            var call = Expression.Call(
                null,
                Queryable<T>("Contains", 2),
                source.Expression,
                Expression.Constant(item, typeof(T)));

            return provider.ExecuteTerminalAsync<bool>(call, cancellationToken);
        }

        // ---- aggregates ------------------------------------------------------------------

        /// <summary>The smallest value in the query.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> MinAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "Min", null, cancellationToken, selectorless: true);

        /// <summary>The largest value in the query.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<T> MaxAsync<T>(this IQueryable<T> source, CancellationToken cancellationToken = default) =>
            Terminal<T, T>(source, "Max", null, cancellationToken, selectorless: true);

        /// <summary>The smallest value the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <typeparam name="TResult">The value type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<TResult> MinAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, TResult, TResult>(source, "Min", selector, cancellationToken);

        /// <summary>The largest value the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <typeparam name="TResult">The value type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<TResult> MaxAsync<T, TResult>(this IQueryable<T> source, Expression<Func<T, TResult>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, TResult, TResult>(source, "Max", selector, cancellationToken);

        /// <summary>The sum of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<int> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, int>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, int, int>(source, "Sum", selector, cancellationToken);

        /// <summary>The sum of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<long> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, long>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, long, long>(source, "Sum", selector, cancellationToken);

        /// <summary>The sum of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<decimal> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, decimal, decimal>(source, "Sum", selector, cancellationToken);

        /// <summary>The sum of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<double> SumAsync<T>(this IQueryable<T> source, Expression<Func<T, double>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, double, double>(source, "Sum", selector, cancellationToken);

        /// <summary>The average of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, int>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, int, double>(source, "Average", selector, cancellationToken);

        /// <summary>The average of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, long>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, long, double>(source, "Average", selector, cancellationToken);

        /// <summary>The average of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<decimal> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, decimal>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, decimal, decimal>(source, "Average", selector, cancellationToken);

        /// <summary>The average of the values the selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        public static Task<double> AverageAsync<T>(this IQueryable<T> source, Expression<Func<T, double>> selector, CancellationToken cancellationToken = default) =>
            Selecting<T, double, double>(source, "Average", selector, cancellationToken);

        // ---- plumbing --------------------------------------------------------------------

        /// <summary>The provider of a query made from a context; throws for any other query.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <param name="source">The query.</param>
        private static QueryProvider ProviderOf<T>(IQueryable<T> source)
        {
            if (source is null) throw new ArgumentNullException(nameof(source));

            return source.Provider as QueryProvider
                ?? throw new InvalidOperationException(
                    "The async operators run only on queries made from a Serios DataContext (for example dc.GetTable<T>()).");
        }

        /// <summary>The generic method definition of the Queryable operator with that name and argument count.</summary>
        /// <typeparam name="T">The element type to close the method over.</typeparam>
        /// <param name="name">The operator's name.</param>
        /// <param name="argumentCount">How many arguments, the source included.</param>
        /// <param name="selectorResult">For the overloads that take a selector, the type the selector returns.</param>
        private static MethodInfo Queryable<T>(string name, int argumentCount, Type? selectorResult = null)
        {
            foreach (var method in typeof(System.Linq.Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name != name || !method.IsGenericMethodDefinition)
                    continue;

                var parameters = method.GetParameters();
                if (parameters.Length != argumentCount)
                    continue;

                var generics = method.GetGenericArguments();

                if (selectorResult is null)
                {
                    if (generics.Length != 1)
                        continue;

                    // The predicate overloads, not FirstOrDefault(source, defaultValue) and the like.
                    if (parameters.Length == 2 && name != "Contains"
                        && !(parameters[1].ParameterType.IsGenericType
                             && parameters[1].ParameterType.GetGenericTypeDefinition() == typeof(Expression<>)))
                        continue;

                    return method.MakeGenericMethod(typeof(T));
                }

                // The selector overloads of Sum and Average are not generic in the result type:
                // Sum<T>(IQueryable<T>, Expression<Func<T, int>>) and so on.
                if (generics.Length == 1)
                {
                    var selectorType = parameters[1].ParameterType;               // Expression<Func<T, X>>
                    if (!selectorType.IsGenericType || selectorType.GetGenericTypeDefinition() != typeof(Expression<>))
                        continue;                                                 // for example Min(source, IComparer<T>)

                    var resultType = selectorType.GetGenericArguments()[0].GetGenericArguments()[1];

                    if (resultType == selectorResult)
                        return method.MakeGenericMethod(typeof(T));
                }
                else if (generics.Length == 2 && name is "Min" or "Max")
                {
                    return method.MakeGenericMethod(typeof(T), selectorResult);
                }
            }

            throw new InvalidOperationException($"No Queryable.{name} with {argumentCount} arguments was found.");
        }

        /// <summary>Runs an operator that takes the query and, optionally, a condition.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="name">The Queryable operator's name.</param>
        /// <param name="predicate">The condition, or null.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        /// <param name="selectorless">True for Min and Max over the elements themselves.</param>
        private static Task<TResult> Terminal<T, TResult>(
            IQueryable<T> source, string name, Expression<Func<T, bool>>? predicate,
            CancellationToken cancellationToken, bool selectorless = false)
        {
            var provider = ProviderOf(source);
            cancellationToken.ThrowIfCancellationRequested();

            Expression call;
            if (selectorless)
            {
                // Queryable.Min<T>(IQueryable<T>) / Max<T>(IQueryable<T>)
                var method = typeof(System.Linq.Queryable).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .First(m => m.Name == name && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1
                                && m.GetParameters().Length == 1)
                    .MakeGenericMethod(typeof(T));

                call = Expression.Call(null, method, source.Expression);
            }
            else if (predicate is null)
            {
                call = Expression.Call(null, Queryable<T>(name, 1), source.Expression);
            }
            else
            {
                call = Expression.Call(null, Queryable<T>(name, 2), source.Expression, Expression.Quote(predicate));
            }

            return provider.ExecuteTerminalAsync<TResult>(call, cancellationToken);
        }

        /// <summary>Runs Sum, Min, Max or Average over the values a selector gives.</summary>
        /// <typeparam name="T">The element type.</typeparam>
        /// <typeparam name="TSelected">The type the selector returns.</typeparam>
        /// <typeparam name="TResult">The operator's result type.</typeparam>
        /// <param name="source">The query.</param>
        /// <param name="name">The Queryable operator's name.</param>
        /// <param name="selector">Picks the value.</param>
        /// <param name="cancellationToken">Cancels the query.</param>
        private static Task<TResult> Selecting<T, TSelected, TResult>(
            IQueryable<T> source, string name, Expression<Func<T, TSelected>> selector, CancellationToken cancellationToken)
        {
            var provider = ProviderOf(source);
            if (selector is null) throw new ArgumentNullException(nameof(selector));
            cancellationToken.ThrowIfCancellationRequested();

            var call = Expression.Call(null, Queryable<T>(name, 2, typeof(TSelected)), source.Expression, Expression.Quote(selector));

            return provider.ExecuteTerminalAsync<TResult>(call, cancellationToken);
        }
    }
}
