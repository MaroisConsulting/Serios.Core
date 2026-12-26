namespace Serios.Core
{
    /// <summary>
    /// Maps one type of a single-table inheritance hierarchy to the
    /// discriminator value that identifies its rows. Put one on the ROOT class
    /// of the hierarchy for every class in it (the root included), and mark
    /// the discriminator column with [Discriminator]. Rows are then loaded as
    /// the class their discriminator value names, and a new entity's
    /// discriminator is set from its class when it is inserted. Mirrors
    /// LINQ-to-SQL's InheritanceMappingAttribute.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class InheritanceMappingAttribute : Attribute
    {
        /// <summary>Gets or sets the discriminator value that identifies rows of <see cref="Type"/>.</summary>
        public object Code { get; set; } = "";

        /// <summary>Gets or sets the class the rows with <see cref="Code"/> are loaded as.</summary>
        public Type Type { get; set; } = typeof(object);

        /// <summary>
        /// Gets or sets whether this is the type used for a row whose
        /// discriminator value matches no mapping. Exactly one mapping in a
        /// hierarchy must be the default.
        /// </summary>
        public bool IsDefault { get; set; }
    }

    /// <summary>
    /// Marks the column that holds the discriminator value of a single-table
    /// inheritance hierarchy (see <see cref="InheritanceMappingAttribute"/>).
    /// Put it on a property of the root class. Mirrors LINQ-to-SQL's
    /// ColumnAttribute.IsDiscriminator.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class DiscriminatorAttribute : Attribute
    {
    }
}
