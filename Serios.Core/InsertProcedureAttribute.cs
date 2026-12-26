namespace Serios.Core
{
    /// <summary>
    /// Routes INSERT for this entity type through a stored procedure instead
    /// of DataContext's auto-generated INSERT statement. Every non-key
    /// tracked property (plus any key column that isn't database-generated)
    /// is passed as a parameter named "@{PropertyName}" - the procedure's
    /// parameter names must match. If the entity has a single generated key,
    /// an additional output parameter named "@{KeyPropertyName}" is passed so
    /// the procedure can hand back the generated value the same way
    /// SCOPE_IDENTITY() does for the auto-generated path.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class InsertProcedureAttribute : Attribute
    {
        public string Name { get; }
        public InsertProcedureAttribute(string name) => Name = name;
    }

}
