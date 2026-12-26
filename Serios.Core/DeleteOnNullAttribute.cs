namespace Serios.Core
{
    /// <summary>
    /// On a [ForeignKey] navigation property: when the property is set to
    /// null - typically because the entity was removed from its parent's
    /// EntitySet - SubmitChanges deletes the entity rather than leaving a row
    /// without a parent. Mirrors LINQ to SQL's Association(DeleteOnNull = true).
    ///
    /// Without it, removing an entity whose foreign key cannot be null from
    /// its parent throws at SubmitChanges, as in LINQ to SQL.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class DeleteOnNullAttribute : Attribute
    {
    }
}
