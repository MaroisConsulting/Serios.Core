namespace Serios.Core
{
    /// <summary>
    /// The non-generic view of an <see cref="OutputParameter{T}"/> that
    /// DataContext uses to add it to a command and read its value back.
    /// </summary>
    internal interface IOutputParameter
    {
        /// <summary>The CLR type of the value.</summary>
        Type ValueType { get; }

        /// <summary>True if a value is sent in as well as read back (an INPUT/OUTPUT parameter).</summary>
        bool IsInputOutput { get; }

        /// <summary>The value sent in, for an INPUT/OUTPUT parameter.</summary>
        object? InputValue { get; }

        /// <summary>The parameter size to declare; 0 for the default.</summary>
        int Size { get; }

        /// <summary>Stores the value the procedure handed back.</summary>
        /// <param name="databaseValue">The parameter's value after execution.</param>
        void SetValue(object? databaseValue);
    }

    /// <summary>
    /// An OUTPUT (or INPUT/OUTPUT) parameter of a stored procedure. Pass it in
    /// the parameter object like any other value; once the call has run,
    /// <see cref="Value"/> holds what the procedure returned in it. This is
    /// Serios's counterpart of a <c>ref</c> parameter on a LINQ to SQL
    /// procedure method.
    /// <code>
    /// var total = new OutputParameter&lt;int&gt;();
    /// var rows = dc.ExecuteSproc&lt;Order&gt;("dbo.GetOrders", new { customerId = 7, total });
    /// int count = total.Value;
    /// </code>
    /// </summary>
    /// <typeparam name="T">The parameter's CLR type.</typeparam>
    public sealed class OutputParameter<T> : IOutputParameter
    {
        private readonly bool _isInputOutput;

        /// <summary>Creates an OUTPUT parameter: nothing is sent in.</summary>
        public OutputParameter()
        {
        }

        /// <summary>Creates an INPUT/OUTPUT parameter that sends <paramref name="value"/> in.</summary>
        /// <param name="value">The value to send.</param>
        public OutputParameter(T value)
        {
            Value = value;
            _isInputOutput = true;
        }

        /// <summary>
        /// Gets or sets the value: the value sent in (for an INPUT/OUTPUT
        /// parameter) before the call, the procedure's value after it. A NULL
        /// comes back as default(<typeparamref name="T"/>).
        /// </summary>
        public T Value { get; set; } = default!;

        /// <summary>
        /// Gets or sets the declared size of a string or binary parameter. 0
        /// (the default) declares the largest size, (n)varchar(max) or
        /// varbinary(max), which accepts any length the procedure returns.
        /// </summary>
        public int Size { get; set; }

        /// <inheritdoc/>
        Type IOutputParameter.ValueType => typeof(T);

        /// <inheritdoc/>
        bool IOutputParameter.IsInputOutput => _isInputOutput;

        /// <inheritdoc/>
        object? IOutputParameter.InputValue => Value;

        /// <inheritdoc/>
        int IOutputParameter.Size => Size;

        /// <inheritdoc/>
        void IOutputParameter.SetValue(object? databaseValue) =>
            Value = databaseValue is null || databaseValue is DBNull
                ? default!
                : (T)ValueConverter.ConvertValue(databaseValue, typeof(T))!;

        /// <summary>Returns the value as text.</summary>
        public override string ToString() => Value?.ToString() ?? "";
    }
}
