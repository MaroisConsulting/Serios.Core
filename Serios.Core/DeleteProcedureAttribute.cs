namespace Serios.Core
{
    /// <summary>
    /// Routes DELETE for this entity type through a stored procedure instead
    /// of DataContext's auto-generated DELETE statement. Every key column is
    /// passed as a parameter named "@{PropertyName}".
    ///
    /// Same concurrency caveat as UpdateProcedureAttribute: enforcement is up
    /// to the procedure's own implementation.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DeleteProcedureAttribute : Attribute
    {
        public string Name { get; }
        public DeleteProcedureAttribute(string name) => Name = name;
    }
}
