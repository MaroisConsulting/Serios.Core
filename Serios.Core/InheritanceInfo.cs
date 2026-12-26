using System.Collections.Concurrent;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// What Serios needs to know about a single-table inheritance hierarchy,
    /// read from the [InheritanceMapping] attributes on its root class and the
    /// [Discriminator] property. One instance per hierarchy, shared by every
    /// type in it.
    /// </summary>
    internal sealed class InheritanceInfo
    {
        private static readonly ConcurrentDictionary<Type, InheritanceInfo> Cache = new();

        private readonly Dictionary<object, Type> _typeByCode = new();
        private readonly Dictionary<Type, object> _codeByType = new();

        /// <summary>
        /// Returns the hierarchy a type belongs to, or null if it is not part
        /// of one. The root is the most-base class at or above
        /// <paramref name="entityType"/> that carries [InheritanceMapping].
        /// </summary>
        /// <param name="entityType">An entity type.</param>
        internal static InheritanceInfo? For(Type entityType)
        {
            Type? root = null;
            for (Type? type = entityType; type is not null && type != typeof(BaseEntity) && type != typeof(object); type = type.BaseType)
            {
                if (type.IsDefined(typeof(InheritanceMappingAttribute), inherit: false))
                    root = type;
            }

            return root is null ? null : Cache.GetOrAdd(root, r => new InheritanceInfo(r));
        }

        /// <summary>Reads the hierarchy from its root class.</summary>
        /// <param name="root">The class that carries the [InheritanceMapping] attributes.</param>
        /// <exception cref="InvalidOperationException">The hierarchy is not mapped correctly.</exception>
        private InheritanceInfo(Type root)
        {
            RootType = root;

            DiscriminatorProperty = root.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => p.IsDefined(typeof(DiscriminatorAttribute), inherit: true))
                ?? throw new InvalidOperationException(
                    $"{root.Name} has [InheritanceMapping] but no property marked [Discriminator].");

            Type? defaultType = null;

            foreach (var mapping in root.GetCustomAttributes<InheritanceMappingAttribute>(inherit: false))
            {
                if (!root.IsAssignableFrom(mapping.Type))
                    throw new InvalidOperationException(
                        $"The [InheritanceMapping] for code '{mapping.Code}' on {root.Name} names {mapping.Type.Name}, which does not derive from {root.Name}.");

                var code = ValueConverter.ConvertValue(mapping.Code, DiscriminatorProperty.PropertyType)
                    ?? throw new InvalidOperationException($"An [InheritanceMapping] on {root.Name} has no Code.");

                if (_typeByCode.ContainsKey(code))
                    throw new InvalidOperationException($"The code '{code}' is mapped twice on {root.Name}.");

                _typeByCode[code] = mapping.Type;
                _codeByType[mapping.Type] = code;

                if (mapping.IsDefault)
                {
                    if (defaultType is not null)
                        throw new InvalidOperationException($"{root.Name} has more than one default [InheritanceMapping].");

                    defaultType = mapping.Type;
                }
            }

            DefaultType = defaultType
                ?? throw new InvalidOperationException($"{root.Name} needs exactly one [InheritanceMapping] with IsDefault = true.");
        }

        /// <summary>The root class of the hierarchy: it carries the mappings, and its table holds every row.</summary>
        internal Type RootType { get; }

        /// <summary>Every class of the hierarchy: the root and each mapped class.</summary>
        internal IReadOnlyList<Type> AllTypes => new[] { RootType }.Concat(_codeByType.Keys).Distinct().ToList();

        /// <summary>The column property that holds the discriminator value.</summary>
        internal PropertyInfo DiscriminatorProperty { get; }

        /// <summary>The type used for a row whose discriminator value matches no mapping.</summary>
        internal Type DefaultType { get; }

        /// <summary>
        /// The class a row with the given discriminator value is loaded as:
        /// the mapped class, or the default class for an unknown or NULL value.
        /// </summary>
        /// <param name="databaseValue">The discriminator column's value.</param>
        internal Type TypeForCode(object? databaseValue)
        {
            if (databaseValue is null || databaseValue is DBNull)
                return DefaultType;

            var code = ValueConverter.ConvertValue(databaseValue, DiscriminatorProperty.PropertyType);
            return code is not null && _typeByCode.TryGetValue(code, out var type) ? type : DefaultType;
        }

        /// <summary>The discriminator value of a class, or null if the class has no mapping of its own.</summary>
        /// <param name="type">A class in the hierarchy.</param>
        internal object? CodeFor(Type type) =>
            _codeByType.TryGetValue(type, out var code) ? code : null;

        /// <summary>
        /// The discriminator values of every mapped class that is
        /// <paramref name="type"/> or derives from it - the rows a query for
        /// that type should return.
        /// </summary>
        /// <param name="type">A class in the hierarchy.</param>
        internal IReadOnlyList<object> CodesFor(Type type) =>
            _codeByType.Where(pair => type.IsAssignableFrom(pair.Key)).Select(pair => pair.Value).ToList();
    }
}
