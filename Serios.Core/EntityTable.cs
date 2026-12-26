using System.Collections;
using System.ComponentModel;
using System.Linq.Expressions;

namespace Serios.Core
{
    /// <summary>
    /// A table of a <see cref="DataContext"/>, returned by
    /// <see cref="DataContext.GetTable{T}"/> - the equivalent of LINQ to
    /// SQL's <c>Table&lt;T&gt;</c>. It is an <see cref="IQueryable{T}"/>: a
    /// query written on it is translated to SQL and runs only when it is
    /// enumerated (or a terminal operator such as Count or First is called),
    /// and runs again each time it is.
    /// <code>
    /// var page = dc.GetTable&lt;T&gt;()
    ///              .Where(x =&gt; x.Active)
    ///              .OrderBy(x =&gt; x.Name)
    ///              .Skip(20).Take(10)
    ///              .ToList();
    /// </code>
    /// It also registers inserts, deletes and attaches for its type, and
    /// reports what has changed on its tracked entities
    /// (<see cref="GetModifiedMembers"/>, <see cref="GetOriginalEntityState"/>).
    /// It is an <see cref="ITable"/> and an <see cref="ITable{TEntity}"/>, as
    /// LINQ to SQL's Table&lt;T&gt; is.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    public sealed class EntityTable<T> : IQueryable<T>, ITable, ITable<T>, IEntityTable, IListSource, IBindingListSource where T : BaseEntity, new()
    {
        private readonly DataContext _dc;

        /// <summary>The list data binding was last given (see <see cref="IListSource.GetList"/>).</summary>
        private IBindingList? _bindingList;

        /// <summary>
        /// Initializes a new instance of <see cref="EntityTable{T}"/> bound to the
        /// given <see cref="DataContext"/>.
        /// </summary>
        /// <param name="dc">The data context that owns this table.</param>
        public EntityTable(DataContext dc)
        {
            _dc = dc ?? throw new ArgumentNullException(nameof(dc));
            Expression = Expression.Constant(this);
        }

        /// <summary>The data context the table belongs to.</summary>
        public DataContext Context => _dc;

        /// <inheritdoc/>
        public Type ElementType => typeof(T);

        /// <inheritdoc/>
        public Expression Expression { get; }

        /// <inheritdoc/>
        public IQueryProvider Provider => _dc.LinqProvider;

        /// <inheritdoc/>
        DataContext IEntityTable.Context => _dc;

        /// <summary>
        /// True if changes to the table's entities cannot be saved: object
        /// tracking is off, or <typeparamref name="T"/> has no key.
        /// </summary>
        public bool IsReadOnly => !_dc.ObjectTrackingEnabled || EntityMetadata.For(typeof(T)).EffectiveKeyProperties.Count == 0;

        /// <summary>
        /// Runs <c>SELECT * FROM</c> the table and returns its rows. Rows
        /// already tracked by the context come back as the existing instances.
        /// </summary>
        public IEnumerator<T> GetEnumerator() => _dc.LinqProvider.ExecuteSequence<T>(Expression).GetEnumerator();

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>
        /// Marks an entity for insertion on the next call to
        /// <see cref="DataContext.SubmitChanges()"/>.
        /// </summary>
        /// <param name="entity">The entity to insert.</param>
        public void InsertOnSubmit(T entity) => _dc.InsertOnSubmit(entity);

        /// <summary>
        /// Marks an entity for deletion on the next call to
        /// <see cref="DataContext.SubmitChanges()"/>.
        /// </summary>
        /// <param name="entity">The entity to delete.</param>
        public void DeleteOnSubmit(T entity) => _dc.DeleteOnSubmit(entity);

        /// <summary>Marks several entities for insertion. See <see cref="DataContext.InsertOnSubmit"/>.</summary>
        /// <param name="entities">The entities to insert.</param>
        public void InsertAllOnSubmit(IEnumerable<T> entities) => _dc.InsertAllOnSubmit(entities);

        /// <summary>Marks several entities for deletion. See <see cref="DataContext.DeleteOnSubmit"/>.</summary>
        /// <param name="entities">The entities to delete.</param>
        public void DeleteAllOnSubmit(IEnumerable<T> entities) => _dc.DeleteAllOnSubmit(entities);

        /// <summary>Attaches an existing entity as unmodified. See <see cref="DataContext.Attach(BaseEntity)"/>.</summary>
        /// <param name="entity">The entity to attach.</param>
        public void Attach(T entity) => _dc.Attach(entity);

        /// <summary>Attaches an existing entity, optionally as modified. See <see cref="DataContext.Attach(BaseEntity, bool)"/>.</summary>
        /// <param name="entity">The entity to attach.</param>
        /// <param name="asModified">True to save every column on the next SubmitChanges.</param>
        public void Attach(T entity, bool asModified) => _dc.Attach(entity, asModified);

        /// <summary>Attaches an existing entity with its original values. See <see cref="DataContext.Attach(BaseEntity, BaseEntity)"/>.</summary>
        /// <param name="entity">The entity holding the current values.</param>
        /// <param name="original">An instance holding the original values.</param>
        public void Attach(T entity, T original) => _dc.Attach(entity, original);

        /// <summary>Attaches several existing entities as unmodified. See <see cref="DataContext.AttachAll(IEnumerable{BaseEntity})"/>.</summary>
        /// <param name="entities">The entities to attach.</param>
        public void AttachAll(IEnumerable<T> entities) => _dc.AttachAll(entities);

        /// <summary>Attaches several existing entities. See <see cref="DataContext.AttachAll(IEnumerable{BaseEntity}, bool)"/>.</summary>
        /// <param name="entities">The entities to attach.</param>
        /// <param name="asModified">True to save every column of each on the next SubmitChanges.</param>
        public void AttachAll(IEnumerable<T> entities, bool asModified) => _dc.AttachAll(entities, asModified);

        /// <summary>
        /// The columns of a tracked entity whose values have changed since it
        /// was loaded (or last saved), each with its current and original
        /// value, as LINQ to SQL's Table&lt;T&gt;.GetModifiedMembers returns
        /// them. A key column that was changed is included. Empty for an
        /// entity the context does not track, or one waiting to be inserted.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
        public ModifiedMemberInfo[] GetModifiedMembers(T entity) => _dc.GetModifiedMembersOf(entity);

        /// <summary>
        /// A new, untracked instance holding the column values a tracked
        /// entity had when it was loaded (or last saved), as LINQ to SQL's
        /// Table&lt;T&gt;.GetOriginalEntityState returns it. Navigation
        /// properties are not copied. For an entity waiting to be inserted,
        /// the copy holds its current values. Null for an entity the context
        /// does not track.
        /// </summary>
        /// <param name="entity">The entity.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
        public T? GetOriginalEntityState(T entity) => (T?)_dc.GetOriginalEntityStateOf(entity);

        /// <summary>Returns "Table(T)", as LINQ to SQL's Table&lt;T&gt; does.</summary>
        public override string ToString() => "Table(" + typeof(T).Name + ")";

        /// <summary>
        /// Runs <c>SELECT * FROM</c> the table and returns its rows as a new
        /// IBindingList for data binding, as LINQ to SQL's
        /// Table&lt;T&gt;.GetNewBindingList does: a row added to the list
        /// (through Add, or AddNew once it is committed) is registered for
        /// insertion, a row removed from it for deletion, and nothing is sent
        /// until SubmitChanges. The list can be sorted by any property.
        /// </summary>
        public IBindingList GetNewBindingList() => new TableBindingList<T>(this, this.ToList());

        /// <inheritdoc/>
        bool IListSource.ContainsListCollection => false;

        /// <summary>
        /// The list data binding shows when the table itself is bound (to a
        /// grid's DataSource, say): the one <see cref="GetNewBindingList"/>
        /// made the first time, reused from then on.
        /// </summary>
        IList IListSource.GetList() => _bindingList ??= GetNewBindingList();

        /// <inheritdoc/>
        IBindingList IBindingListSource.CreateBindingList(IEnumerable rows) => new TableBindingList<T>(this, rows.Cast<T>());

        /// <summary>Casts an entity passed to a non-generic <see cref="ITable"/> member to <typeparamref name="T"/>.</summary>
        /// <param name="entity">The entity.</param>
        /// <param name="parameterName">The parameter it was passed as, for the exception.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="entity"/> is not a <typeparamref name="T"/>.</exception>
        private static T Typed(object entity, string parameterName) => entity switch
        {
            null => throw new ArgumentNullException(parameterName),
            T typed => typed,
            _ => throw new ArgumentException($"The entity is a {entity.GetType().Name}, not a {typeof(T).Name}.", parameterName),
        };

        /// <summary>Casts the entities passed to a non-generic <see cref="ITable"/> member to <typeparamref name="T"/>.</summary>
        /// <param name="entities">The entities.</param>
        /// <param name="parameterName">The parameter they were passed as, for the exception.</param>
        /// <exception cref="ArgumentNullException"><paramref name="entities"/> is null.</exception>
        /// <exception cref="ArgumentException">An entity is not a <typeparamref name="T"/>.</exception>
        private static List<T> Typed(IEnumerable entities, string parameterName)
        {
            if (entities is null) throw new ArgumentNullException(parameterName);
            return entities.Cast<object>().Select(entity => Typed(entity, parameterName)).ToList();
        }

        /// <inheritdoc/>
        void ITable.InsertOnSubmit(object entity) => InsertOnSubmit(Typed(entity, nameof(entity)));

        /// <inheritdoc/>
        void ITable.InsertAllOnSubmit(IEnumerable entities) => InsertAllOnSubmit(Typed(entities, nameof(entities)));

        /// <inheritdoc/>
        void ITable.DeleteOnSubmit(object entity) => DeleteOnSubmit(Typed(entity, nameof(entity)));

        /// <inheritdoc/>
        void ITable.DeleteAllOnSubmit(IEnumerable entities) => DeleteAllOnSubmit(Typed(entities, nameof(entities)));

        /// <inheritdoc/>
        void ITable.Attach(object entity) => Attach(Typed(entity, nameof(entity)));

        /// <inheritdoc/>
        void ITable.Attach(object entity, bool asModified) => Attach(Typed(entity, nameof(entity)), asModified);

        /// <inheritdoc/>
        void ITable.Attach(object entity, object original) => Attach(Typed(entity, nameof(entity)), Typed(original, nameof(original)));

        /// <inheritdoc/>
        void ITable.AttachAll(IEnumerable entities) => AttachAll(Typed(entities, nameof(entities)));

        /// <inheritdoc/>
        void ITable.AttachAll(IEnumerable entities, bool asModified) => AttachAll(Typed(entities, nameof(entities)), asModified);

        /// <inheritdoc/>
        ModifiedMemberInfo[] ITable.GetModifiedMembers(object entity) => GetModifiedMembers(Typed(entity, nameof(entity)));

        /// <inheritdoc/>
        object? ITable.GetOriginalEntityState(object entity) => GetOriginalEntityState(Typed(entity, nameof(entity)));
    }
}
