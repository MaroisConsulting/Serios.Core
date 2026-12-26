using System.Collections;
using System.Data;

namespace Serios.Core
{
    /// <summary>
    /// The value a stored procedure RETURNed. Mirrors LINQ-to-SQL's IFunctionResult.
    /// </summary>
    public interface IFunctionResult
    {
        /// <summary>Gets the procedure's RETURN value, or null if it returned none.</summary>
        object? ReturnValue { get; }
    }

    /// <summary>
    /// The rows of a stored procedure that returns one result set, together
    /// with its RETURN value. Mirrors LINQ-to-SQL's ISingleResult&lt;T&gt;.
    /// </summary>
    /// <typeparam name="T">The type of the rows.</typeparam>
    public interface ISingleResult<out T> : IEnumerable<T>, IFunctionResult, IDisposable
    {
    }

    /// <summary>
    /// The result sets of a stored procedure that returns more than one,
    /// read in order with <see cref="GetResult{TElement}"/>, together with its
    /// RETURN value. Mirrors LINQ-to-SQL's IMultipleResults.
    /// </summary>
    public interface IMultipleResults : IFunctionResult, IDisposable
    {
        /// <summary>
        /// Returns the next result set as <typeparamref name="TElement"/>:
        /// tracked entities for an entity type, plain objects or a scalar
        /// column otherwise (as for DataContext.ExecuteQuery).
        /// </summary>
        /// <typeparam name="TElement">The type each row becomes.</typeparam>
        /// <exception cref="InvalidOperationException">Every result set has already been read.</exception>
        IEnumerable<TElement> GetResult<TElement>();
    }

    /// <summary>
    /// What <see cref="DataContext.ExecuteMethodCall"/> returns for a call of
    /// a [Function] method: the method's result and the values its ref and
    /// out parameters came back with. Mirrors LINQ to SQL's IExecuteResult.
    /// </summary>
    public interface IExecuteResult : IDisposable
    {
        /// <summary>
        /// The method's result: an <see cref="ISingleResult{T}"/> or
        /// <see cref="IMultipleResults"/> for a procedure that returns rows, the
        /// RETURN value for any other procedure, or the function's value for a
        /// scalar function. Cast it to the method's return type.
        /// </summary>
        object? ReturnValue { get; }

        /// <summary>
        /// The value a parameter of the method holds after the call: for a ref
        /// or out parameter, what the procedure handed back (null for NULL);
        /// for any other parameter, the value passed in.
        /// </summary>
        /// <param name="parameterIndex">The parameter's position in the method's parameter list, from 0.</param>
        /// <exception cref="ArgumentOutOfRangeException">The method has no parameter at that position.</exception>
        object? GetParameterValue(int parameterIndex);
    }

    /// <summary>The <see cref="IExecuteResult"/> DataContext.ExecuteMethodCall returns.</summary>
    internal sealed class ExecuteResult : IExecuteResult
    {
        private readonly object?[] _parameterValues;

        /// <summary>Wraps a call's result and parameter values.</summary>
        /// <param name="returnValue">The method's result.</param>
        /// <param name="parameterValues">Each parameter's value after the call.</param>
        internal ExecuteResult(object? returnValue, object?[] parameterValues)
        {
            ReturnValue = returnValue;
            _parameterValues = parameterValues;
        }

        /// <inheritdoc/>
        public object? ReturnValue { get; }

        /// <inheritdoc/>
        public object? GetParameterValue(int parameterIndex)
        {
            if (parameterIndex < 0 || parameterIndex >= _parameterValues.Length)
                throw new ArgumentOutOfRangeException(nameof(parameterIndex), $"The method has {_parameterValues.Length} parameter(s).");

            return _parameterValues[parameterIndex];
        }

        /// <summary>Nothing to release: everything was read before this was returned.</summary>
        public void Dispose()
        {
        }
    }

    /// <summary>The <see cref="ISingleResult{T}"/> DataContext.ExecuteSproc returns.</summary>
    /// <typeparam name="T">The type of the rows.</typeparam>
    internal sealed class SingleResult<T> : ISingleResult<T>
    {
        private readonly List<T> _rows;

        /// <summary>Wraps the rows that were read and the RETURN value.</summary>
        /// <param name="rows">The rows.</param>
        /// <param name="returnValue">The procedure's RETURN value.</param>
        internal SingleResult(List<T> rows, object? returnValue)
        {
            _rows = rows;
            ReturnValue = returnValue;
        }

        /// <inheritdoc/>
        public object? ReturnValue { get; }

        /// <inheritdoc/>
        public IEnumerator<T> GetEnumerator() => _rows.GetEnumerator();

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => _rows.GetEnumerator();

        /// <summary>Nothing to release: the rows were read before this was returned.</summary>
        public void Dispose()
        {
        }
    }

    /// <summary>
    /// The <see cref="IMultipleResults"/> DataContext.ExecuteSprocMultiple
    /// returns. Every result set is read into memory while the procedure
    /// runs, so the connection is not held open while the caller works
    /// through them; each one is turned into objects when it is asked for.
    /// </summary>
    internal sealed class MultipleResults : IMultipleResults
    {
        private readonly DataContext _context;
        private readonly List<DataTable> _resultSets;
        private int _next;

        /// <summary>Wraps the buffered result sets and the RETURN value.</summary>
        /// <param name="context">The context that ran the procedure, which materializes entities.</param>
        /// <param name="resultSets">The result sets, in order.</param>
        /// <param name="returnValue">The procedure's RETURN value.</param>
        internal MultipleResults(DataContext context, List<DataTable> resultSets, object? returnValue)
        {
            _context = context;
            _resultSets = resultSets;
            ReturnValue = returnValue;
        }

        /// <inheritdoc/>
        public object? ReturnValue { get; }

        /// <inheritdoc/>
        public IEnumerable<TElement> GetResult<TElement>()
        {
            if (_next >= _resultSets.Count)
                throw new InvalidOperationException("The procedure returned no more result sets.");

            return _context.ReadResultSet<TElement>(_resultSets[_next++]);
        }

        /// <summary>Releases the buffered result sets.</summary>
        public void Dispose()
        {
            foreach (var table in _resultSets)
                table.Dispose();

            _resultSets.Clear();
        }
    }
}
