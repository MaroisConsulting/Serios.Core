namespace Serios.Core
{
    /// <summary>
    /// The non-generic view of an <see cref="EntityRef{TEntity}"/> that
    /// DataContext uses to look at a reference WITHOUT loading it (SubmitChanges
    /// walks the object graph and must never run a query to do so), and to
    /// give it the source it loads from. EntityRef is a struct, so a caller
    /// that changes one through this interface writes the boxed value back to
    /// its field.
    /// </summary>
    internal interface IEntityRef
    {
        /// <summary>True once the value has been loaded or explicitly assigned.</summary>
        bool HasLoadedValue { get; }

        /// <summary>
        /// The referenced entity if it has been loaded or assigned (which may
        /// be null); null if it has not. Never triggers a load.
        /// </summary>
        BaseEntity? LoadedEntity { get; }

        /// <summary>
        /// Stores a value loaded on the reference's behalf (by load options),
        /// marking it loaded, without running any fix-up.
        /// </summary>
        /// <param name="entity">The referenced entity, or null.</param>
        void SetLoadedEntity(BaseEntity? entity);

        /// <summary>
        /// Gives the reference the source it loads from on first use, if it
        /// has neither a value nor a source of its own yet.
        /// </summary>
        /// <param name="loader">Returns the referenced entity, or null.</param>
        /// <returns>True if the source was set.</returns>
        bool TrySetLoader(Func<BaseEntity?> loader);
    }

    /// <summary>
    /// The field behind a navigation property to a single related entity -
    /// LINQ to SQL's EntityRef&lt;TEntity&gt;. Like LINQ to SQL's, it is a
    /// struct: a field of this type needs no initializer, and an entity class
    /// declares it and reads and writes its <see cref="Entity"/>:
    /// <code>
    /// private EntityRef&lt;TParent&gt; _parent;
    ///
    /// [ForeignKey(nameof(ParentId))]
    /// public TParent? Parent
    /// {
    ///     get =&gt; _parent.Entity;
    ///     set { ... _parent.Entity = value; ... }
    /// }
    /// </code>
    /// When a DataContext loads (or attaches) the entity, it gives the field
    /// its source, so the related entity loads the first time
    /// <see cref="Entity"/> is read. A reference that already has a value, or
    /// a source of its own (from the constructor taking a loader), is left
    /// alone.
    ///
    /// Always use the field itself (<c>_parent.Entity</c>), never a copy of
    /// it: a copy loads and assigns separately from the field.
    /// </summary>
    /// <typeparam name="TEntity">The type of the related entity.</typeparam>
    public struct EntityRef<TEntity> : IEntityRef where TEntity : BaseEntity
    {
        private Func<TEntity?>? _loader;
        private TEntity? _entity;
        private bool _hasValue;

        /// <summary>Creates a reference that holds an entity (or null), as if it had been assigned.</summary>
        /// <param name="entity">The entity, or null.</param>
        public EntityRef(TEntity? entity)
        {
            _loader = null;
            _entity = entity;
            _hasValue = true;
        }

        /// <summary>
        /// Creates a reference that loads its entity from a sequence on first
        /// use: the sequence's only element, or null if it is empty. Mirrors
        /// LINQ to SQL's EntityRef(IEnumerable&lt;TEntity&gt;).
        /// </summary>
        /// <param name="source">The sequence.</param>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        public EntityRef(IEnumerable<TEntity> source)
        {
            if (source is null) throw new ArgumentNullException(nameof(source));

            _loader = () => source.SingleOrDefault();
            _entity = null;
            _hasValue = false;
        }

        /// <summary>Creates a copy of another reference, in the same state.</summary>
        /// <param name="entityRef">The reference to copy.</param>
        public EntityRef(EntityRef<TEntity> entityRef)
        {
            _loader = entityRef._loader;
            _entity = entityRef._entity;
            _hasValue = entityRef._hasValue;
        }

        /// <summary>
        /// Creates a reference that loads its entity through a delegate on
        /// first use. A DataContext does not replace this source.
        /// </summary>
        /// <param name="loader">Returns the entity, or null.</param>
        public EntityRef(Func<TEntity?> loader)
        {
            _loader = loader;
            _entity = null;
            _hasValue = false;
        }

        /// <summary>
        /// The related entity, loaded from the reference's source the first
        /// time it is read (null if there is no source). Setting it assigns the
        /// value; keeping the other side of the relationship and the foreign
        /// key in step is the navigation property's job.
        /// </summary>
        public TEntity? Entity
        {
            get
            {
                if (!_hasValue && _loader is not null)
                {
                    var loader = _loader;
                    _loader = null;
                    _entity = loader();
                    _hasValue = true;
                }

                return _entity;
            }
            set
            {
                _entity = value;
                _loader = null;
                _hasValue = true;
            }
        }

        /// <summary>True once the value has been loaded or assigned. Reading this never triggers a load.</summary>
        public bool HasLoadedOrAssignedValue => _hasValue;

        /// <summary>The same as <see cref="HasLoadedOrAssignedValue"/>.</summary>
        public bool HasLoadedValue => _hasValue;

        /// <inheritdoc/>
        BaseEntity? IEntityRef.LoadedEntity => _hasValue ? _entity : null;

        /// <inheritdoc/>
        void IEntityRef.SetLoadedEntity(BaseEntity? entity)
        {
            _entity = (TEntity?)entity;
            _loader = null;
            _hasValue = true;
        }

        /// <inheritdoc/>
        bool IEntityRef.TrySetLoader(Func<BaseEntity?> loader)
        {
            if (_hasValue || _loader is not null)
                return false;

            _loader = () => (TEntity?)loader();
            return true;
        }
    }
}
