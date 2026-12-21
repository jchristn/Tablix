namespace Tablix.Core.Enums
{
    /// <summary>
    /// Effect of a SQL statement on the target database.
    /// Ordered by severity: a higher value is more severe.
    /// </summary>
    public enum StatementEffectEnum
    {
        /// <summary>
        /// Observes state without changing it.
        /// </summary>
        Read = 0,

        /// <summary>
        /// Changes state in a recoverable way (insert, update, create).
        /// </summary>
        Write = 1,

        /// <summary>
        /// Removes data, stops the service, or otherwise changes state in a way that may not be recoverable.
        /// </summary>
        Destructive = 2
    }
}
