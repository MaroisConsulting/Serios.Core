using System.Globalization;
using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// Converts values between what the database driver hands back (or what a
    /// generated key / navigation sync produces) and the CLR type of the
    /// entity property they are assigned to. Handles the cases a plain
    /// PropertyInfo.SetValue or Convert.ChangeType gets wrong: Nullable&lt;T&gt;
    /// targets, enums, Guid, and (on .NET 6+) DateOnly / TimeOnly.
    /// </summary>
    internal static class ValueConverter
    {
        /// <summary>
        /// Converts <paramref name="value"/> to <paramref name="targetType"/>
        /// (or to the underlying type for a Nullable&lt;T&gt; target). Returns
        /// null for a null or DBNull value - the caller decides what null means
        /// for the target (see <see cref="Assign"/>).
        /// </summary>
        internal static object? ConvertValue(object? value, Type targetType)
        {
            if (value is null || value is DBNull)
                return null;

            var target = Nullable.GetUnderlyingType(targetType) ?? targetType;

            if (target.IsInstanceOfType(value))
                return value;

            if (target.IsEnum)
            {
                if (value is string text)
                    return Enum.Parse(target, text, true);

                var underlying = Convert.ChangeType(value, Enum.GetUnderlyingType(target), CultureInfo.InvariantCulture);
                return Enum.ToObject(target, underlying!);
            }

            if (target == typeof(Guid))
            {
                if (value is string guidText) return Guid.Parse(guidText);
                if (value is byte[] guidBytes) return new Guid(guidBytes);
            }

#if NET6_0_OR_GREATER
            if (target == typeof(DateOnly) && value is DateTime dateTime)
                return DateOnly.FromDateTime(dateTime);

            if (target == typeof(TimeOnly) && value is TimeSpan timeSpan)
                return TimeOnly.FromTimeSpan(timeSpan);
#endif

            if (target == typeof(string))
                return Convert.ToString(value, CultureInfo.InvariantCulture);

            if (target == typeof(TimeSpan) && value is string spanText)
                return TimeSpan.Parse(spanText, CultureInfo.InvariantCulture);

            if (target == typeof(DateTimeOffset) && value is DateTime stamp)
                return new DateTimeOffset(stamp);

            if (target == typeof(DateTimeOffset) && value is string offsetText)
                return DateTimeOffset.Parse(offsetText, CultureInfo.InvariantCulture);

            return Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Sets <paramref name="property"/> on <paramref name="target"/> from a
        /// database value. A null / DBNull value becomes null for a reference
        /// or Nullable&lt;T&gt; property, and default(T) for a non-nullable
        /// value type. The value is written to the property's storage field
        /// when it has one (see EntityMapping.GetStorageField), so the
        /// setter's logic does not run, as in LINQ to SQL.
        /// </summary>
        internal static void AssignColumn(object target, PropertyInfo property, object? value) =>
            EntityMapping.WriteColumn(target, property, Converted(value, property.PropertyType));

        /// <summary>
        /// Converts a value to a property's type: null becomes null for a
        /// type that can hold it, and the default value for any other value
        /// type.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="type">The property's type.</param>
        private static object? Converted(object? value, Type type)
        {
            var converted = ConvertValue(value, type);
            if (converted is null && type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                converted = Activator.CreateInstance(type);

            return converted;
        }

        /// <summary>
        /// Converts a value to a property's type and writes it through the
        /// property's setter. For a plain (non-entity) result type.
        /// </summary>
        /// <param name="target">The object to write to.</param>
        /// <param name="property">The property.</param>
        /// <param name="value">The value.</param>
        internal static void Assign(object target, PropertyInfo property, object? value)
        {
            var converted = ConvertValue(value, property.PropertyType);

            if (converted is null)
            {
                var type = property.PropertyType;
                converted = type.IsValueType && Nullable.GetUnderlyingType(type) is null
                    ? Activator.CreateInstance(type)
                    : null;
            }

            property.SetValue(target, converted);
        }

        /// <summary>
        /// Normalises a CLR value for use as a command parameter: null becomes
        /// DBNull, an enum is sent as its underlying integer, and (on .NET 6+)
        /// DateOnly / TimeOnly are sent as DateTime / TimeSpan, which every
        /// ADO.NET provider understands.
        /// </summary>
        internal static object ToParameterValue(object? value)
        {
            if (value is null)
                return DBNull.Value;

            var type = value.GetType();
            if (type.IsEnum)
                return Convert.ChangeType(value, Enum.GetUnderlyingType(type), CultureInfo.InvariantCulture)!;

#if NET6_0_OR_GREATER
            if (value is DateOnly dateOnly)
                return dateOnly.ToDateTime(TimeOnly.MinValue);

            if (value is TimeOnly timeOnly)
                return timeOnly.ToTimeSpan();
#endif

            return value;
        }
    }
}
