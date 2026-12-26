namespace Serios.Core
{
    /// <summary>
    /// What SubmitChanges is about to do with an entity - the argument of
    /// <see cref="BaseEntity"/>'s OnValidate. Mirrors LINQ to SQL's
    /// System.Data.Linq.ChangeAction.
    /// </summary>
    public enum ChangeAction
    {
        /// <summary>Nothing.</summary>
        None = 0,

        /// <summary>The entity is deleted.</summary>
        Delete = 1,

        /// <summary>The entity is inserted.</summary>
        Insert = 2,

        /// <summary>The entity is updated.</summary>
        Update = 3,
    }
}
