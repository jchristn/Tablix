namespace Tablix.Core.DatabaseDrivers
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using System;
    using Tablix.Core.Models;
    using Tablix.Core.Settings;

    /// <summary>
    /// Interface for database schema crawlers and query executors.
    /// </summary>
    public interface IDatabaseCrawler
    {
        /// <summary>
        /// Crawl the database schema and return table geometry.
        /// </summary>
        /// <param name="entry">Database connection configuration.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Database detail with discovered tables, columns, foreign keys, and indexes.</returns>
        Task<DatabaseDetail> CrawlAsync(DatabaseEntry entry, CancellationToken token = default);

        /// <summary>
        /// Crawl the database schema and emit progress updates.
        /// </summary>
        /// <param name="entry">Database connection configuration.</param>
        /// <param name="progressCallback">Optional progress callback.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Database detail with discovered tables, columns, foreign keys, and indexes.</returns>
        Task<DatabaseDetail> CrawlAsync(DatabaseEntry entry, Func<CrawlProgressUpdate, Task> progressCallback, CancellationToken token = default);

        /// <summary>
        /// Execute a SQL query against the database.
        /// </summary>
        /// <param name="entry">Database connection configuration.</param>
        /// <param name="query">SQL query to execute.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Query result with data table.</returns>
        Task<QueryResult> ExecuteQueryAsync(DatabaseEntry entry, string query, CancellationToken token = default);

        /// <summary>
        /// Execute several statements in order on one connection, in one transaction that is rolled back on the first
        /// failure. A database error in a statement is reported in the result, not thrown.
        /// </summary>
        /// <param name="entry">Database connection configuration.</param>
        /// <param name="statements">Validated statements, without separators or transaction control.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Query result with one entry per statement that ran.</returns>
        Task<QueryResult> ExecuteBatchAsync(DatabaseEntry entry, IReadOnlyList<string> statements, CancellationToken token = default);

        /// <summary>
        /// Test connectivity to the database.
        /// </summary>
        /// <param name="entry">Database connection configuration.</param>
        /// <param name="token">Cancellation token.</param>
        Task TestConnectionAsync(DatabaseEntry entry, CancellationToken token = default);
    }
}
