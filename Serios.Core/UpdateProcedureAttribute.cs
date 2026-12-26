namespace Serios.Core
{
    /// <summary>
    /// Routes UPDATE for this entity type through a stored procedure instead
    /// of DataContext's auto-generated UPDATE statement. Every changed
    /// property plus every key column is passed as a parameter named
    /// "@{PropertyName}".
    ///
    /// NOTE: [ConcurrencyCheck] is NOT automatically enforced here - a
    /// procedure-backed update's WHERE clause (and whether it reports a
    /// conflict) is entirely up to the procedure's own implementation. If you
    /// need concurrency checking with a custom update procedure, the
    /// procedure itself needs to check the concurrency column and report
    /// zero rows affected on a conflict (SET NOCOUNT OFF, or an explicit
    /// output parameter) - DataContext only surfaces a ChangeConflictException
    /// when the procedure reports zero rows affected.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class UpdateProcedureAttribute : Attribute
    {
        public string Name { get; }
        public UpdateProcedureAttribute(string name) => Name = name;
    }

}
