namespace Serios.Core
{
    /// <summary>
    /// Names the field a mapped property stores its value in, as the Storage
    /// setting of LINQ to SQL's [Column] and [Association] does. Serios
    /// writes that field directly when it loads a row, refreshes an entity or
    /// copies a generated key, so the property's setter - and any logic in it,
    /// such as change notification or a foreign-key guard - does not run.
    ///
    /// It is only needed when Serios cannot find the field itself: the field
    /// behind an auto-property, and a field named like the property with a
    /// leading underscore and the same type, are found without it. It also
    /// makes a property without a setter a column.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public sealed class StorageAttribute : Attribute
    {
        /// <summary>Names the field.</summary>
        /// <param name="name">The field's name.</param>
        public StorageAttribute(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

        /// <summary>The field's name.</summary>
        public string Name { get; }
    }
}
