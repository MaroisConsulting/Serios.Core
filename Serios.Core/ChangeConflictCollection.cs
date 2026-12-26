using System.Collections;

namespace Serios.Core
{
    /// <summary>
    /// The optimistic-concurrency conflicts found by the last call to
    /// DataContext.SubmitChanges - one <see cref="ObjectChangeConflict"/> per
    /// entity whose UPDATE or DELETE did not go through. Empty unless that
    /// call threw <see cref="ChangeConflictException"/>. Mirrors
    /// LINQ-to-SQL's ChangeConflictCollection.
    /// </summary>
    public sealed class ChangeConflictCollection : IReadOnlyList<ObjectChangeConflict>
    {
        private readonly List<ObjectChangeConflict> _conflicts = new();

        /// <summary>Only DataContext creates the collection.</summary>
        internal ChangeConflictCollection()
        {
        }

        /// <summary>Gets the number of conflicts.</summary>
        public int Count => _conflicts.Count;

        /// <summary>Gets the conflict at the given position.</summary>
        /// <param name="index">The zero-based position.</param>
        public ObjectChangeConflict this[int index] => _conflicts[index];

        /// <summary>Returns an enumerator over the conflicts.</summary>
        public IEnumerator<ObjectChangeConflict> GetEnumerator() => _conflicts.GetEnumerator();

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator() => _conflicts.GetEnumerator();

        /// <summary>Returns true if the collection contains the given conflict.</summary>
        /// <param name="item">The conflict to look for.</param>
        public bool Contains(ObjectChangeConflict item) => _conflicts.Contains(item);

        /// <summary>Removes one conflict from the collection.</summary>
        /// <param name="item">The conflict to remove.</param>
        /// <returns>True if it was in the collection.</returns>
        public bool Remove(ObjectChangeConflict item) => _conflicts.Remove(item);

        /// <summary>Removes every conflict from the collection.</summary>
        public void Clear() => _conflicts.Clear();

        /// <summary>
        /// Resolves every unresolved conflict with the given mode. A conflict
        /// whose row no longer exists is resolved by no longer tracking the
        /// entity.
        /// </summary>
        /// <param name="mode">How each entity is reconciled with the database.</param>
        public void ResolveAll(RefreshMode mode) => ResolveAll(mode, true);

        /// <summary>Resolves every unresolved conflict with the given mode.</summary>
        /// <param name="mode">How each entity is reconciled with the database.</param>
        /// <param name="autoResolveDeletes">
        /// True to resolve a conflict whose row no longer exists by no longer
        /// tracking the entity; false to throw for such a conflict.
        /// </param>
        /// <exception cref="InvalidOperationException">
        /// <paramref name="autoResolveDeletes"/> is false and a conflicting row no longer exists.
        /// </exception>
        public void ResolveAll(RefreshMode mode, bool autoResolveDeletes)
        {
            foreach (var conflict in _conflicts)
            {
                if (!conflict.IsResolved)
                    conflict.Resolve(mode, autoResolveDeletes);
            }
        }

        /// <summary>Replaces the contents with the conflicts of the SubmitChanges call that just failed.</summary>
        /// <param name="conflicts">The conflicts found.</param>
        internal void Fill(IEnumerable<ObjectChangeConflict> conflicts)
        {
            _conflicts.Clear();
            _conflicts.AddRange(conflicts);
        }
    }
}
