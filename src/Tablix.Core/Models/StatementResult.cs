namespace Tablix.Core.Models
{
    using SerializableDataTables;

    /// <summary>
    /// Outcome of one statement in a multi-statement query.
    /// </summary>
    public class StatementResult
    {
        #region Public-Members

        /// <summary>
        /// One-based position of the statement in the batch.
        /// </summary>
        public int Index { get; set; } = 0;

        /// <summary>
        /// Upper-case statement type, such as UPDATE.
        /// </summary>
        public string StatementType { get; set; } = null;

        /// <summary>
        /// Whether the statement executed without an error. A successful statement is still undone when a later one fails
        /// and the batch is rolled back.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Number of rows returned.
        /// </summary>
        public int RowsReturned { get; set; } = 0;

        /// <summary>
        /// Number of rows affected as reported by the database driver, or null for statements that do not report one.
        /// </summary>
        public int? RowsAffected { get; set; } = null;

        /// <summary>
        /// Execution time in milliseconds.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Result data, or null when the statement returned no result set.
        /// </summary>
        public SerializableDataTable Data { get; set; } = null;

        /// <summary>
        /// Error message if the statement failed.
        /// </summary>
        public string Error { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StatementResult()
        {
        }

        #endregion
    }
}
