using System.Collections;
using System.ComponentModel;

namespace Serios.Core
{
    /// <summary>
    /// Implemented by a table, so a query over its rows can hand data binding
    /// a list that registers inserts and deletes on the table.
    /// </summary>
    internal interface IBindingListSource
    {
        /// <summary>A binding list over the given rows that inserts and deletes through the table.</summary>
        /// <param name="rows">The rows.</param>
        IBindingList CreateBindingList(IEnumerable rows);
    }

    /// <summary>
    /// A BindingList that data binding can sort by any property, as the lists
    /// LINQ to SQL hands to data binding can be.
    /// </summary>
    /// <typeparam name="T">The type of the items.</typeparam>
    internal class SortableBindingList<T> : BindingList<T>
    {
        private bool _isSorted;
        private ListSortDirection _direction;
        private PropertyDescriptor? _property;

        /// <summary>Creates a list holding the given items.</summary>
        /// <param name="items">The items.</param>
        internal SortableBindingList(IEnumerable<T> items)
            : base(items.ToList())
        {
        }

        /// <inheritdoc/>
        protected override bool SupportsSortingCore => true;

        /// <inheritdoc/>
        protected override bool IsSortedCore => _isSorted;

        /// <inheritdoc/>
        protected override ListSortDirection SortDirectionCore => _direction;

        /// <inheritdoc/>
        protected override PropertyDescriptor? SortPropertyCore => _property;

        /// <inheritdoc/>
        protected override void ApplySortCore(PropertyDescriptor prop, ListSortDirection direction)
        {
            var items = (List<T>)Items;
            var sorted = direction == ListSortDirection.Ascending
                ? items.OrderBy(item => prop.GetValue(item), ValueComparer.Instance).ToList()
                : items.OrderByDescending(item => prop.GetValue(item), ValueComparer.Instance).ToList();

            items.Clear();
            items.AddRange(sorted);

            _isSorted = true;
            _direction = direction;
            _property = prop;
            OnListChanged(new ListChangedEventArgs(ListChangedType.Reset, -1));
        }

        /// <inheritdoc/>
        protected override void RemoveSortCore()
        {
            _isSorted = false;
            _property = null;
        }

        /// <summary>Orders property values: nulls first, then by IComparable, then by their text.</summary>
        private sealed class ValueComparer : IComparer<object?>
        {
            /// <summary>The one instance.</summary>
            internal static readonly ValueComparer Instance = new();

            /// <inheritdoc/>
            public int Compare(object? x, object? y)
            {
                if (x is null || y is null)
                    return x is null ? (y is null ? 0 : -1) : 1;

                if (x is IComparable comparable && x.GetType() == y.GetType())
                    return comparable.CompareTo(y);

                return string.Compare(x.ToString(), y.ToString(), StringComparison.CurrentCulture);
            }
        }
    }

    /// <summary>
    /// The IBindingList a table (or a query over a table's rows) hands to data
    /// binding, as LINQ to SQL's does: a row added to the list is registered
    /// for insertion, a row removed from it for deletion, and nothing is sent
    /// to the database until SubmitChanges. A row added through AddNew is
    /// registered once it is committed (EndNew), not if it is cancelled.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    internal sealed class TableBindingList<T> : SortableBindingList<T> where T : BaseEntity, new()
    {
        private readonly EntityTable<T> _table;

        /// <summary>The row AddNew created that has not been committed or cancelled yet.</summary>
        private T? _adding;

        /// <summary>True while CancelNew is removing the row AddNew created, so it is not committed on the way.</summary>
        private bool _cancelling;

        /// <summary>Creates a list over a table's rows.</summary>
        /// <param name="table">The table.</param>
        /// <param name="rows">The rows.</param>
        internal TableBindingList(EntityTable<T> table, IEnumerable<T> rows)
            : base(rows)
        {
            _table = table;

            bool canChange = !table.IsReadOnly;
            AllowNew = canChange;
            AllowRemove = canChange;
            AllowEdit = true;
        }

        /// <inheritdoc/>
        protected override object? AddNewCore()
        {
            var item = new T();
            _adding = item;
            Add(item);
            return item;
        }

        /// <inheritdoc/>
        public override void CancelNew(int itemIndex)
        {
            _cancelling = true;
            try
            {
                base.CancelNew(itemIndex);
            }
            finally
            {
                _cancelling = false;
            }
        }

        /// <inheritdoc/>
        public override void EndNew(int itemIndex)
        {
            if (!_cancelling && _adding is not null && itemIndex >= 0 && itemIndex < Count && ReferenceEquals(this[itemIndex], _adding))
            {
                var item = _adding;
                _adding = null;
                Register(item);
            }

            base.EndNew(itemIndex);
        }

        /// <inheritdoc/>
        protected override void InsertItem(int index, T item)
        {
            base.InsertItem(index, item);

            if (!ReferenceEquals(item, _adding))
                Register(item);
        }

        /// <inheritdoc/>
        protected override void RemoveItem(int index)
        {
            var item = this[index];
            base.RemoveItem(index);

            if (ReferenceEquals(item, _adding))
            {
                _adding = null;
                return;
            }

            Unregister(item);
        }

        /// <inheritdoc/>
        protected override void SetItem(int index, T item)
        {
            var old = this[index];
            base.SetItem(index, item);

            if (ReferenceEquals(old, item))
                return;

            Unregister(old);
            Register(item);
        }

        /// <inheritdoc/>
        protected override void ClearItems()
        {
            var items = this.ToList();
            base.ClearItems();
            _adding = null;

            foreach (var item in items)
                Unregister(item);
        }

        /// <summary>Registers a row added to the list for insertion, or takes back its pending deletion.</summary>
        /// <param name="item">The row.</param>
        private void Register(T item)
        {
            var context = _table.Context;
            if (context.IsPendingInsert(item) || (context.IsTracked(item) && !context.IsPendingDelete(item)))
                return;

            _table.InsertOnSubmit(item);
        }

        /// <summary>Registers a row removed from the list for deletion, or cancels its pending insertion.</summary>
        /// <param name="item">The row.</param>
        private void Unregister(T item)
        {
            var context = _table.Context;
            if (context.IsPendingInsert(item) || (context.IsTracked(item) && !context.IsPendingDelete(item)))
                _table.DeleteOnSubmit(item);
        }
    }
}
