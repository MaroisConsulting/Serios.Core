using System.Runtime.CompilerServices;

namespace Serios.Core
{
    /// <summary>
    /// Identity-map key: an entity type plus the value(s) of its key column(s).
    /// Two keys are equal when they are for the same type and every key value
    /// is equal. Values are expected to already be converted to the key
    /// property's CLR type, so an int 5 and a long 5 never compare differently.
    /// </summary>
    internal sealed class EntityKey : IEquatable<EntityKey>
    {
        private readonly Type _type;
        private readonly object?[] _values;
        private readonly int _hash;

        internal EntityKey(Type type, object?[] values)
        {
            _type = type;
            _values = values;

            unchecked
            {
                int hash = type.GetHashCode();
                foreach (var value in values)
                    hash = (hash * 31) + (value?.GetHashCode() ?? 0);
                _hash = hash;
            }
        }

        public bool Equals(EntityKey? other)
        {
            if (other is null || _type != other._type || _values.Length != other._values.Length)
                return false;

            for (int i = 0; i < _values.Length; i++)
            {
                if (!object.Equals(_values[i], other._values[i]))
                    return false;
            }

            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as EntityKey);

        public override int GetHashCode() => _hash;
    }

    /// <summary>
    /// Compares entities by reference, ignoring any Equals/GetHashCode
    /// override on the entity class. DataContext keeps its tracking sets keyed
    /// this way so an entity that overrides equality (typically on its key,
    /// which can change when a generated key is assigned) can never get lost
    /// inside a hash set.
    /// </summary>
    internal sealed class ReferenceComparer : IEqualityComparer<BaseEntity>
    {
        internal static readonly ReferenceComparer Instance = new();

        public bool Equals(BaseEntity? x, BaseEntity? y) => ReferenceEquals(x, y);

        public int GetHashCode(BaseEntity obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
