using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Serios.Core
{
    /// <summary>
    /// The non-generic view of an <see cref="EntitySet{T}"/> that DataContext
    /// uses to look at a collection WITHOUT loading it: SubmitChanges has to
    /// walk the object graph, and must never run a query to do so.
    /// </summary>
    internal interface IEntitySet
    {
        /// <summary>True once the contents have been loaded, or the set was created already loaded.</summary>
        bool HasLoadedOrAssignedValues { get; }

        /// <summary>
        /// The items currently in the set if it has been loaded; an empty
        /// sequence if it has not. Never triggers a load.
        /// </summary>
        IEnumerable<BaseEntity> LoadedItems { get; }

        /// <summary>
        /// Fills the set with items loaded on its behalf (by load options),
        /// marking it loaded, without running onAdd for each one.
        /// </summary>
        /// <param name="items">The items.</param>
        void SetLoadedItems(IEnumerable<BaseEntity> items);

        /// <summary>
        /// Gives the set the source its contents load from on first use, if it
        /// has neither contents nor a source of its own yet.
        /// </summary>
        /// <param name="loader">Returns the contents.</param>
        /// <returns>True if the source was set.</returns>
        bool TrySetDeferredSource(Func<IEnumerable<BaseEntity>> loader);
    }

    /// <summary>
    /// The "many" side of a relationship - LINQ to SQL's EntitySet&lt;T&gt;:
    /// a list of related entities that loads on first use, and keeps both
    /// sides of the relationship in step through its onAdd / onRemove
    /// callbacks (typically wired to set the item's own navigation property).
    ///
    /// It is a full <see cref="IList{T}"/> (Add, Insert, Remove, RemoveAt,
    /// Clear, the indexer, ...), and reports every change through
    /// <see cref="CollectionChanged"/> (which WPF binding listens to) and
    /// <see cref="ListChanged"/>; <see cref="GetNewBindingList"/> gives a
    /// WinForms-style IBindingList kept in step with it.
    ///
    /// Reentrancy is handled the same way LINQ to SQL's does: an item is added
    /// to the list BEFORE onAdd runs, and removed BEFORE onRemove runs. So
    /// when the callback (the navigation property's setter) calls back into
    /// this set for the same item, the second call finds it already there (or
    /// already gone) and does nothing - no infinite loop, and setting both
    /// sides of a relationship is safe.
    /// </summary>
    /// <typeparam name="T">The entity type of the items.</typeparam>
    public class EntitySet<T> : IList<T>, IList, INotifyCollectionChanged, IEntitySet where T : BaseEntity
    {
        private readonly Action<T>? _onAdd;
        private readonly Action<T>? _onRemove;
        private Func<IEnumerable<T>>? _loader;
        private List<T> _items;
        private bool _isLoaded;

        /// <summary>
        /// Creates an empty set with no source, as LINQ to SQL's constructor
        /// does - the backing field's initializer in an entity's constructor.
        /// When a DataContext loads (or attaches) the entity, it gives the set
        /// its source, so the related rows load the first time the set is
        /// used. For an entity the context does not track, the set simply
        /// starts empty.
        /// </summary>
        /// <param name="onAdd">
        /// Invoked after an item is added - wire it to set the item's own
        /// navigation property back to the owning entity.
        /// </param>
        /// <param name="onRemove">
        /// Invoked after an item is removed - wire it to clear the item's own
        /// navigation property.
        /// </param>
        public EntitySet(Action<T>? onAdd = null, Action<T>? onRemove = null)
        {
            _items = new List<T>();
            _onAdd = onAdd;
            _onRemove = onRemove;
        }

        /// <summary>
        /// Creates a set that loads its contents through the given delegate on
        /// first use. A DataContext does not replace this source. See the
        /// other constructor for onAdd / onRemove.
        /// </summary>
        /// <param name="loader">Returns the set's contents.</param>
        /// <param name="onAdd">Invoked after an item is added.</param>
        /// <param name="onRemove">Invoked after an item is removed.</param>
        public EntitySet(Func<IEnumerable<T>>? loader, Action<T>? onAdd = null, Action<T>? onRemove = null)
        {
            _items = new List<T>();
            _loader = loader;
            _onAdd = onAdd;
            _onRemove = onRemove;
        }

        /// <summary>Raised after every change to the set's contents (WPF binding listens to it).</summary>
        public event NotifyCollectionChangedEventHandler? CollectionChanged;

        /// <summary>Raised after every change to the set's contents, as LINQ to SQL's EntitySet does.</summary>
        public event ListChangedEventHandler? ListChanged;

        /// <summary>
        /// True once the contents have been loaded, or the set has been
        /// changed (an item added, removed or assigned). Reading this never
        /// triggers a load.
        /// </summary>
        public bool HasLoadedOrAssignedValues => _isLoaded;

        /// <summary>True while the set has a source that has not been loaded yet.</summary>
        public bool IsDeferred => !_isLoaded && _loader is not null;

        /// <summary>The number of items; reading it loads the set.</summary>
        public int Count
        {
            get
            {
                EnsureLoaded();
                return _items.Count;
            }
        }

        /// <summary>Always false: the set can be changed.</summary>
        public bool IsReadOnly => false;

        /// <summary>The item at a position; setting it replaces the item there (onRemove for the old one, onAdd for the new one).</summary>
        /// <param name="index">The position.</param>
        public T this[int index]
        {
            get
            {
                EnsureLoaded();
                return _items[index];
            }
            set
            {
                EnsureLoaded();
                if (value is null) throw new ArgumentNullException(nameof(value));

                var old = _items[index];
                if (ReferenceEquals(old, value)) return;

                if (_items.Contains(value))
                    throw new InvalidOperationException("The entity is already in the set.");

                _items[index] = value;
                _onRemove?.Invoke(old);
                _onAdd?.Invoke(value);

                Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Replace, value, old, index),
                      new ListChangedEventArgs(ListChangedType.ItemChanged, index));
            }
        }

        /// <summary>Loads the set now, if it has not been loaded.</summary>
        public void Load() => EnsureLoaded();

        /// <summary>
        /// Gives the set the source its contents load from on first use, as
        /// LINQ to SQL's SetSource does.
        /// </summary>
        /// <param name="entitySource">The contents.</param>
        /// <exception cref="InvalidOperationException">The set has already been loaded or assigned, or already has a source.</exception>
        public void SetSource(IEnumerable<T> entitySource)
        {
            if (entitySource is null) throw new ArgumentNullException(nameof(entitySource));
            if (_isLoaded || _loader is not null)
                throw new InvalidOperationException("The EntitySet has already been loaded or assigned, so its source cannot be set.");

            _loader = () => entitySource;
            _isLoaded = false;
        }

        /// <summary>
        /// Adds an item if not already present, then invokes onAdd - added to
        /// the list first, so a reentrant Add for the same item (from onAdd's
        /// own fix-up calling back in) does nothing.
        /// </summary>
        /// <param name="item">The item.</param>
        public void Add(T item)
        {
            EnsureLoaded();
            if (item is null || _items.Contains(item)) return;

            _items.Add(item);
            _onAdd?.Invoke(item);

            int index = _items.IndexOf(item);
            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, index),
                  new ListChangedEventArgs(ListChangedType.ItemAdded, index));
        }

        /// <summary>Adds several items (see <see cref="Add"/>).</summary>
        /// <param name="collection">The items.</param>
        public void AddRange(IEnumerable<T> collection)
        {
            if (collection is null) throw new ArgumentNullException(nameof(collection));

            foreach (var item in collection.ToList())
                Add(item);
        }

        /// <summary>Inserts an item at a position, if not already present, then invokes onAdd.</summary>
        /// <param name="index">The position.</param>
        /// <param name="item">The item.</param>
        public void Insert(int index, T item)
        {
            EnsureLoaded();
            if (item is null || _items.Contains(item)) return;

            _items.Insert(index, item);
            _onAdd?.Invoke(item);

            int at = _items.IndexOf(item);
            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, item, at),
                  new ListChangedEventArgs(ListChangedType.ItemAdded, at));
        }

        /// <summary>
        /// Removes an item if present, then invokes onRemove - removed from the
        /// list first, so a reentrant Remove for the same item does nothing.
        /// </summary>
        /// <param name="item">The item.</param>
        /// <returns>True if the item was in the set.</returns>
        public bool Remove(T item)
        {
            EnsureLoaded();
            if (item is null) return false;

            int index = _items.IndexOf(item);
            if (index < 0) return false;

            _items.RemoveAt(index);
            _onRemove?.Invoke(item);

            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, item, index),
                  new ListChangedEventArgs(ListChangedType.ItemDeleted, index));
            return true;
        }

        /// <summary>Removes the item at a position (see <see cref="Remove"/>).</summary>
        /// <param name="index">The position.</param>
        public void RemoveAt(int index)
        {
            EnsureLoaded();
            Remove(_items[index]);
        }

        /// <summary>Removes every item, invoking onRemove for each.</summary>
        public void Clear()
        {
            EnsureLoaded();
            if (_items.Count == 0) return;

            var removed = _items.ToList();
            _items.Clear();

            foreach (var item in removed)
                _onRemove?.Invoke(item);

            Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset),
                  new ListChangedEventArgs(ListChangedType.Reset, -1));
        }

        /// <summary>
        /// Replaces the contents with the given items, adding and removing
        /// only what differs - each through Add / Remove, so onAdd / onRemove
        /// run for every item actually added or dropped. Mirrors LINQ to SQL's
        /// EntitySet.Assign, used by a collection property's setter.
        /// </summary>
        /// <param name="entities">The new contents.</param>
        public void Assign(IEnumerable<T> entities)
        {
            EnsureLoaded();
            var newItems = entities?.ToList() ?? new List<T>();

            foreach (var removed in _items.Except(newItems).ToList())
                Remove(removed);

            foreach (var added in newItems.Except(_items).ToList())
                Add(added);
        }

        /// <summary>True if the item is in the set.</summary>
        /// <param name="item">The item.</param>
        public bool Contains(T item)
        {
            EnsureLoaded();
            return _items.Contains(item);
        }

        /// <summary>The position of an item, or -1.</summary>
        /// <param name="item">The item.</param>
        public int IndexOf(T item)
        {
            EnsureLoaded();
            return _items.IndexOf(item);
        }

        /// <summary>Copies the items to an array.</summary>
        /// <param name="array">The array.</param>
        /// <param name="arrayIndex">Where to start in the array.</param>
        public void CopyTo(T[] array, int arrayIndex)
        {
            EnsureLoaded();
            _items.CopyTo(array, arrayIndex);
        }

        /// <summary>
        /// A new IBindingList (for WinForms data binding) holding the set's
        /// items and kept in step with it both ways: adding to or removing from
        /// either changes the other.
        /// </summary>
        public IBindingList GetNewBindingList()
        {
            EnsureLoaded();
            return new EntitySetBindingList<T>(this);
        }

        /// <inheritdoc/>
        public IEnumerator<T> GetEnumerator()
        {
            EnsureLoaded();
            return _items.GetEnumerator();
        }

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // ---- IEntitySet ---------------------------------------------------------------------

        /// <inheritdoc/>
        IEnumerable<BaseEntity> IEntitySet.LoadedItems =>
            _isLoaded ? _items : Enumerable.Empty<BaseEntity>();

        /// <inheritdoc/>
        void IEntitySet.SetLoadedItems(IEnumerable<BaseEntity> items)
        {
            _items = items.Cast<T>().ToList();
            _isLoaded = true;
        }

        /// <inheritdoc/>
        bool IEntitySet.TrySetDeferredSource(Func<IEnumerable<BaseEntity>> loader)
        {
            if (_isLoaded || _loader is not null)
                return false;

            _loader = () => loader().Cast<T>();
            return true;
        }

        // ---- IList (non-generic, for data binding) ------------------------------------------

        /// <inheritdoc/>
        bool IList.IsFixedSize => false;

        /// <inheritdoc/>
        bool ICollection.IsSynchronized => false;

        /// <inheritdoc/>
        object ICollection.SyncRoot => this;

        /// <inheritdoc/>
        object? IList.this[int index]
        {
            get => this[index];
            set => this[index] = (T)value!;
        }

        /// <inheritdoc/>
        int IList.Add(object? value)
        {
            var item = (T)value!;
            Add(item);
            return IndexOf(item);
        }

        /// <inheritdoc/>
        bool IList.Contains(object? value) => value is T item && Contains(item);

        /// <inheritdoc/>
        int IList.IndexOf(object? value) => value is T item ? IndexOf(item) : -1;

        /// <inheritdoc/>
        void IList.Insert(int index, object? value) => Insert(index, (T)value!);

        /// <inheritdoc/>
        void IList.Remove(object? value)
        {
            if (value is T item)
                Remove(item);
        }

        /// <inheritdoc/>
        void ICollection.CopyTo(Array array, int index)
        {
            EnsureLoaded();
            ((ICollection)_items).CopyTo(array, index);
        }

        // ---- helpers ----------------------------------------------------------------------

        /// <summary>
        /// Loads the contents through the loader, NOT through Add: these rows
        /// already exist with the right foreign key, so onAdd and the change
        /// events are not run for them.
        /// </summary>
        private void EnsureLoaded()
        {
            if (_isLoaded) return;

            var loader = _loader;
            _isLoaded = true;
            _items = loader is null ? new List<T>() : new List<T>(loader());
        }

        /// <summary>Raises both change events.</summary>
        /// <param name="collectionChanged">The CollectionChanged arguments.</param>
        /// <param name="listChanged">The ListChanged arguments.</param>
        private void Raise(NotifyCollectionChangedEventArgs collectionChanged, ListChangedEventArgs listChanged)
        {
            CollectionChanged?.Invoke(this, collectionChanged);
            ListChanged?.Invoke(this, listChanged);
        }
    }

    /// <summary>
    /// The IBindingList <see cref="EntitySet{T}.GetNewBindingList"/> returns:
    /// a BindingList that passes its changes on to the set, and follows the
    /// set's own changes.
    /// </summary>
    /// <typeparam name="T">The entity type of the items.</typeparam>
    internal sealed class EntitySetBindingList<T> : BindingList<T> where T : BaseEntity
    {
        private readonly EntitySet<T> _set;
        private bool _syncing;

        /// <summary>Creates a binding list over a set.</summary>
        /// <param name="set">The set.</param>
        internal EntitySetBindingList(EntitySet<T> set)
            : base(set.ToList())
        {
            _set = set;
            _set.CollectionChanged += OnSetChanged;
        }

        /// <inheritdoc/>
        protected override void InsertItem(int index, T item)
        {
            base.InsertItem(index, item);
            if (!_syncing)
                Sync(() => _set.Insert(Math.Min(index, _set.Count), item));
        }

        /// <inheritdoc/>
        protected override void RemoveItem(int index)
        {
            var item = this[index];
            base.RemoveItem(index);
            if (!_syncing)
                Sync(() => _set.Remove(item));
        }

        /// <inheritdoc/>
        protected override void SetItem(int index, T item)
        {
            var old = this[index];
            base.SetItem(index, item);
            if (!_syncing)
                Sync(() =>
                {
                    int at = _set.IndexOf(old);
                    if (at >= 0)
                        _set[at] = item;
                    else
                        _set.Add(item);
                });
        }

        /// <inheritdoc/>
        protected override void ClearItems()
        {
            var items = this.ToList();
            base.ClearItems();
            if (!_syncing)
                Sync(() =>
                {
                    foreach (var item in items)
                        _set.Remove(item);
                });
        }

        /// <summary>Follows a change made to the set itself.</summary>
        /// <param name="sender">The set.</param>
        /// <param name="e">The change.</param>
        private void OnSetChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_syncing) return;

            Sync(() =>
            {
                Clear();
                foreach (var item in _set)
                    Add(item);
            });
        }

        /// <summary>Runs an action without passing the changes it makes back the other way.</summary>
        /// <param name="action">The action.</param>
        private void Sync(Action action)
        {
            _syncing = true;
            try
            {
                action();
            }
            finally
            {
                _syncing = false;
            }
        }
    }
}
