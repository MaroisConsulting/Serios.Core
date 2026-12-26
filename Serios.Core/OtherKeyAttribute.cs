namespace Serios.Core
{
    /// <summary>
    /// Names the properties of the other entity that a relationship's foreign
    /// key refers to, when they are not its primary key - LINQ to SQL's
    /// OtherKey. The properties must hold unique values (a unique key).
    ///
    /// On a [ForeignKey] navigation property it names properties of the
    /// referenced entity:
    /// <code>
    /// [ForeignKey(nameof(ParentCode)), OtherKey(nameof(TParent.Code))]
    /// public TParent? Parent { get; set; }
    /// </code>
    /// On an EntitySet&lt;T&gt; collection it names properties of the entity
    /// that owns the collection. Several properties are separated by commas,
    /// in the order of the foreign key's properties.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class OtherKeyAttribute : Attribute
    {
        /// <summary>Names the properties.</summary>
        /// <param name="names">The property names, separated by commas.</param>
        public OtherKeyAttribute(string names) => Names = names ?? throw new ArgumentNullException(nameof(names));

        /// <summary>The property names, separated by commas.</summary>
        public string Names { get; }
    }
}
