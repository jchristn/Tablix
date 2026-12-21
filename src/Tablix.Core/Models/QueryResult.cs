namespace Tablix.Core.Models
{
    using System.Collections.Generic;
    using SerializableDataTables;

    /// <summary>
    /// Result of a SQL query execution.
    /// </summary>
    public class QueryResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the query executed successfully.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Database identifier.
        /// </summary>
        public string DatabaseId { get; set; } = null;

        /// <summary>
        /// Number of rows returned.
        /// </summary>
        public int RowsReturned { get; set; } = 0;

        /// <summary>
        /// Number of rows affected as reported by the database driver, summed over a multi-statement query. Null when no
        /// statement reported one, as with SELECT.
        /// </summary>
        public int? RowsAffected { get; set; } = null;

        /// <summary>
        /// Total execution time in milliseconds.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Result data as a serializable data table. For a multi-statement query, the last result set returned.
        /// </summary>
        public SerializableDataTable Data { get; set; } = null;

        /// <summary>
        /// Error message if the query failed.
        /// </summary>
        public string Error { get; set; } = null;

        /// <summary>
        /// Outcome of each statement that ran in a multi-statement query, in order. Null for a single statement.
        /// </summary>
        public List<StatementResult> Statements { get; set; } = null;

        /// <summary>
        /// For a failed multi-statement query, whether every change was rolled back. False when earlier changes may have
        /// been committed. Null for a single statement or a successful query.
        /// </summary>
        public bool? RolledBack { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public QueryResult()
        {
        }

        #endregion
    }
}
