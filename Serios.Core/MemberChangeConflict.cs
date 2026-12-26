using System.Reflection;

namespace Serios.Core
{
    /// <summary>
    /// One column of an <see cref="ObjectChangeConflict"/>: a column whose
    /// value in the database differs from the value the entity loaded.
    /// Mirrors LINQ-to-SQL's MemberChangeConflict.
    /// </summary>
    public sealed class MemberChangeConflict
    {
        private readonly ObjectChangeConflict _conflict;

        /// <summary>Creates the member conflict.</summary>
        /// <param name="conflict">The conflict this column belongs to.</param>
        /// <param name="member">The column property.</param>
        /// <param name="originalValue">The value the entity loaded.</param>
        /// <param name="currentValue">The value the entity holds now.</param>
        /// <param name="databaseValue">The value now in the database.</param>
        internal MemberChangeConflict(
            ObjectChangeConflict conflict,
            PropertyInfo member,
            object? originalValue,
            object? currentValue,
            object? databaseValue)
        {
            _conflict = conflict;
            Member = member;
            OriginalValue = originalValue;
            CurrentValue = currentValue;
            DatabaseValue = databaseValue;
        }

        /// <summary>Gets the column property in conflict.</summary>
        public PropertyInfo Member { get; }

        /// <summary>Gets the value the entity loaded from the database.</summary>
        public object? OriginalValue { get; }

        /// <summary>Gets the value the entity holds now.</summary>
        public object? CurrentValue { get; private set; }

        /// <summary>Gets the value now in the database.</summary>
        public object? DatabaseValue { get; }

        /// <summary>Gets whether this entity has changed the column since loading it.</summary>
        public bool IsModified => !BaseEntity.ValuesEqual(OriginalValue, CurrentValue);

        /// <summary>Gets whether this member conflict has been resolved.</summary>
        public bool IsResolved { get; private set; }

        /// <summary>
        /// Resolves this column with the given mode: the database's value is
        /// taken with <see cref="RefreshMode.OverwriteCurrentValues"/>, and
        /// with <see cref="RefreshMode.KeepChanges"/> when this entity has not
        /// changed the column; otherwise the current value is kept.
        /// </summary>
        /// <param name="refreshMode">How the column is reconciled with the database.</param>
        public void Resolve(RefreshMode refreshMode)
        {
            if (refreshMode == RefreshMode.OverwriteCurrentValues ||
                (refreshMode == RefreshMode.KeepChanges && !IsModified))
            {
                SetCurrentValue(DatabaseValue);
            }

            IsResolved = true;
            _conflict.OnMemberResolved();
        }

        /// <summary>Resolves this column by giving it a value of your choosing.</summary>
        /// <param name="value">The value the entity should hold for the column.</param>
        public void Resolve(object? value)
        {
            SetCurrentValue(value);

            IsResolved = true;
            _conflict.OnMemberResolved();
        }

        /// <summary>Writes a value to the column property on the entity.</summary>
        /// <param name="value">The value to write.</param>
        private void SetCurrentValue(object? value)
        {
            if (EntityMapping.CanWriteColumn(Member))
            {
                ValueConverter.AssignColumn(_conflict.Object, Member, value);
                CurrentValue = Member.GetValue(_conflict.Object);
            }
        }
    }
}
