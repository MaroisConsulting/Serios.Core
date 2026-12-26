namespace Serios.Core
{
    /// <summary>
    /// Marks a method of a <see cref="DataContext"/> subclass as a call to a
    /// stored procedure or a database function, as LINQ to SQL's [Function]
    /// does. The method's body hands its arguments to
    /// <see cref="DataContext.ExecuteMethodCall"/> (a stored procedure or a
    /// scalar function) or <see cref="DataContext.CreateMethodCallQuery{TResult}"/>
    /// (a table-valued function):
    /// <code>
    /// [Function(Name = "dbo.ProcedureName")]
    /// public ISingleResult&lt;T&gt; ProcedureName(int? id, ref int? total)
    /// {
    ///     var result = ExecuteMethodCall(this, (MethodInfo)MethodBase.GetCurrentMethod()!, id, total);
    ///     total = (int?)result.GetParameterValue(1);
    ///     return (ISingleResult&lt;T&gt;)result.ReturnValue!;
    /// }
    /// </code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class FunctionAttribute : Attribute
    {
        /// <summary>
        /// The procedure's or function's name in the database, with its schema
        /// (for example "dbo.Name"). It is written into the SQL as given. The
        /// method's name if not set.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// True for a function - scalar or table-valued - which is called
        /// inside a SELECT and can be used inside a query; false (the default)
        /// for a stored procedure.
        /// </summary>
        public bool IsComposable { get; set; }
    }

    /// <summary>
    /// Gives a parameter of a [Function] method its database name or type, as
    /// LINQ to SQL's [Parameter] does.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = false, Inherited = false)]
    public sealed class ParameterAttribute : Attribute
    {
        /// <summary>The database parameter's name, with or without the @. The C# parameter's name if not set.</summary>
        public string? Name { get; set; }

        /// <summary>
        /// The database type, for example "Int", "NVarChar(50)" or
        /// "VarBinary(MAX)". The type and size are sent with the parameter;
        /// without it they come from the C# type, and a string or byte[]
        /// OUTPUT parameter is declared at its largest size.
        /// </summary>
        public string? DbType { get; set; }
    }

    /// <summary>
    /// Names one of the row types a [Function] method returning
    /// <see cref="IMultipleResults"/> can produce, as LINQ to SQL's
    /// [ResultType] does. Serios does not need it to read the results - the
    /// type is given to <see cref="IMultipleResults.GetResult{TElement}"/> -
    /// but it is reported by <see cref="Mapping.MetaFunction.ResultRowTypes"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public sealed class ResultTypeAttribute : Attribute
    {
        /// <summary>Names a row type.</summary>
        /// <param name="type">The row type.</param>
        public ResultTypeAttribute(Type type) => Type = type ?? throw new ArgumentNullException(nameof(type));

        /// <summary>The row type.</summary>
        public Type Type { get; }
    }
}
