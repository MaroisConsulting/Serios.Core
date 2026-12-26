using System.Collections.ObjectModel;

namespace Serios.Core
{
    /// <summary>
    /// The changes a DataContext would send on its next SubmitChanges: the
    /// entities to insert (including new ones found by reachability), to
    /// update and to delete. Returned by DataContext.GetChangeSet. Mirrors
    /// LINQ-to-SQL's ChangeSet.
    /// </summary>
    public sealed class ChangeSet
    {
        /// <summary>Captures the three lists.</summary>
        /// <param name="inserts">The entities pending insert.</param>
        /// <param name="deletes">The entities pending delete.</param>
        /// <param name="updates">The tracked entities with unsaved changes.</param>
        internal ChangeSet(IEnumerable<BaseEntity> inserts, IEnumerable<BaseEntity> deletes, IEnumerable<BaseEntity> updates)
        {
            Inserts = new ReadOnlyCollection<object>(inserts.Cast<object>().ToList());
            Deletes = new ReadOnlyCollection<object>(deletes.Cast<object>().ToList());
            Updates = new ReadOnlyCollection<object>(updates.Cast<object>().ToList());
        }

        /// <summary>Gets the entities that would be inserted.</summary>
        public IList<object> Inserts { get; }

        /// <summary>Gets the entities that would be deleted.</summary>
        public IList<object> Deletes { get; }

        /// <summary>Gets the entities that would be updated.</summary>
        public IList<object> Updates { get; }

        /// <summary>Returns a summary such as "{Inserts: 1, Deletes: 0, Updates: 2}".</summary>
        public override string ToString() =>
            $"{{Inserts: {Inserts.Count}, Deletes: {Deletes.Count}, Updates: {Updates.Count}}}";
    }
}
