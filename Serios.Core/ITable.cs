using System.Collections;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// A table of a <see cref="DataContext"/> whose entity type is known only
    /// at run time, returned by <see cref="DataContext.GetTable(Type)"/>.
    /// Mirrors LINQ to SQL's ITable: it is an <see cref="IQueryable"/>, and it
    /// registers inserts, deletes and attaches for its type. Every
    /// <see cref="EntityTable{T}"/> is one.
    /// </summary>
    public interface ITable : IQueryable
    {
        /// <summary>The data context the table belongs to.</summary>
        DataContext Context { get; }

        /// <summary>
        /// True if changes to the table's entities cannot be saved: object
        /// tracking is off, or the entity type has no key.
        /// </summary>
        bool IsReadOnly { get; }

        /// <summary>Marks an entity for insertion on the next SubmitChanges.</summary>
        /// <param name="entity">The entity to insert.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        void InsertOnSubmit(object entity);

        /// <summary>Marks several entities for insertion on the next SubmitChanges.</summary>
        /// <param name="entities">The entities to insert.</param>
        /// <exception cref="ArgumentException">An entity is not of the table's type.</exception>
        void InsertAllOnSubmit(IEnumerable entities);

        /// <summary>Marks a tracked entity for deletion on the next SubmitChanges.</summary>
        /// <param name="entity">The entity to delete.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        void DeleteOnSubmit(object entity);

        /// <summary>Marks several tracked entities for deletion on the next SubmitChanges.</summary>
        /// <param name="entities">The entities to delete.</param>
        /// <exception cref="ArgumentException">An entity is not of the table's type.</exception>
        void DeleteAllOnSubmit(IEnumerable entities);

        /// <summary>Attaches an existing entity as unmodified.</summary>
        /// <param name="entity">The entity to attach.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        void Attach(object entity);

        /// <summary>Attaches an existing entity, optionally as modified.</summary>
        /// <param name="entity">The entity to attach.</param>
        /// <param name="asModified">True to save every column on the next SubmitChanges.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        void Attach(object entity, bool asModified);

        /// <summary>Attaches an existing entity together with an instance holding its original values.</summary>
        /// <param name="entity">The entity holding the current values.</param>
        /// <param name="original">An instance holding the original values.</param>
        /// <exception cref="ArgumentException">An entity is not of the table's type.</exception>
        void Attach(object entity, object original);

        /// <summary>Attaches several existing entities as unmodified.</summary>
        /// <param name="entities">The entities to attach.</param>
        /// <exception cref="ArgumentException">An entity is not of the table's type.</exception>
        void AttachAll(IEnumerable entities);

        /// <summary>Attaches several existing entities, optionally as modified.</summary>
        /// <param name="entities">The entities to attach.</param>
        /// <param name="asModified">True to save every column of each on the next SubmitChanges.</param>
        /// <exception cref="ArgumentException">An entity is not of the table's type.</exception>
        void AttachAll(IEnumerable entities, bool asModified);

        /// <summary>
        /// The columns of a tracked entity whose values have changed since it
        /// was loaded (or last saved), each with its current and original
        /// value. Empty for an entity the context does not track, or one that
        /// is waiting to be inserted.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        ModifiedMemberInfo[] GetModifiedMembers(object entity);

        /// <summary>
        /// A new, untracked instance holding the values a tracked entity had
        /// when it was loaded (or last saved); for an entity waiting to be
        /// inserted, its current values. Null for an entity the context does
        /// not track.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentException">The entity is not of the table's type.</exception>
        object? GetOriginalEntityState(object entity);
    }

    /// <summary>
    /// The typed table operations LINQ to SQL's ITable&lt;TEntity&gt; has: a
    /// queryable that can insert, delete and attach entities. Every
    /// <see cref="EntityTable{T}"/> is one, so code can depend on this
    /// interface and be given a table or a stand-in for tests.
    /// </summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    public interface ITable<TEntity> : IQueryable<TEntity> where TEntity : class
    {
        /// <summary>Marks an entity for insertion on the next SubmitChanges.</summary>
        /// <param name="entity">The entity to insert.</param>
        void InsertOnSubmit(TEntity entity);

        /// <summary>Attaches an existing entity as unmodified.</summary>
        /// <param name="entity">The entity to attach.</param>
        void Attach(TEntity entity);

        /// <summary>Marks a tracked entity for deletion on the next SubmitChanges.</summary>
        /// <param name="entity">The entity to delete.</param>
        void DeleteOnSubmit(TEntity entity);
    }

    /// <summary>
    /// One changed column of an entity, as returned by
    /// <see cref="EntityTable{T}.GetModifiedMembers"/>. Mirrors LINQ to SQL's
    /// ModifiedMemberInfo.
    /// </summary>
    public readonly struct ModifiedMemberInfo
    {
        /// <summary>Creates the description of a changed column.</summary>
        /// <param name="member">The column property.</param>
        /// <param name="currentValue">Its value now.</param>
        /// <param name="originalValue">Its value when the entity was loaded or last saved.</param>
        internal ModifiedMemberInfo(MemberInfo member, object? currentValue, object? originalValue)
        {
            Member = member;
            CurrentValue = currentValue;
            OriginalValue = originalValue;
        }

        /// <summary>The column property.</summary>
        public MemberInfo Member { get; }

        /// <summary>The property's value now.</summary>
        public object? CurrentValue { get; }

        /// <summary>The property's value when the entity was loaded or last saved.</summary>
        public object? OriginalValue { get; }

        /// <summary>Returns the property name with both values.</summary>
        public override string ToString() => $"{Member.Name}: {OriginalValue ?? "null"} -> {CurrentValue ?? "null"}";
    }
}
