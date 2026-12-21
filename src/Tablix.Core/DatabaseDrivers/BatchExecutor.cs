namespace Tablix.Core.DatabaseDrivers
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using SerializableDataTables;
    using Tablix.Core.Enums;
    using Tablix.Core.Helpers;
    using Tablix.Core.Models;

    /// <summary>
    /// Executes validated statements in order on one open connection, inside one transaction. The first failure stops the
    /// batch and rolls it back. Stateless and thread-safe; connections are not.
    /// </summary>
    public static class BatchExecutor
    {
        #region Private-Members

        // Statements after which MySQL has already committed the open transaction, so a rollback cannot undo the batch.
        private static readonly HashSet<string> _MysqlImplicitCommits = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CREATE", "ALTER", "DROP", "TRUNCATE", "RENAME", "GRANT", "REVOKE", "LOCK", "UNLOCK", "ANALYZE", "OPTIMIZE",
            "REPAIR", "CHECK", "CACHE", "FLUSH", "RESET", "INSTALL", "UNINSTALL", "LOAD", "CHANGE", "START", "STOP"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Execute statements in one transaction.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="databaseType">Database engine.</param>
        /// <param name="databaseId">Database entry identifier, copied to the result.</param>
        /// <param name="statements">Validated statements, without separators or transaction control.</param>
        /// <param name="token">Cancellation token. Cancelling rolls the batch back.</param>
        /// <returns>Result with one entry per statement that ran. A database error is reported in the result, not thrown.</returns>
        /// <exception cref="ArgumentNullException">Thrown when the connection is null or there are no statements.</exception>
        /// <exception cref="OperationCanceledException">Thrown when the token is cancelled.</exception>
        public static async Task<QueryResult> ExecuteAsync(DbConnection connection, DatabaseTypeEnum databaseType, string databaseId, IReadOnlyList<string> statements, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (statements == null || statements.Count == 0) throw new ArgumentNullException(nameof(statements));

            Stopwatch stopwatch = Stopwatch.StartNew();
            QueryResult result = new QueryResult { DatabaseId = databaseId, Statements = new List<StatementResult>() };
            string implicitCommit = null;

            // Disposing the transaction without a commit rolls it back, which covers cancellation.
            using (DbTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                for (int i = 0; i < statements.Count; i++)
                {
                    StatementResult statement = new StatementResult { Index = i + 1, StatementType = GetLabel(statements[i]) };
                    result.Statements.Add(statement);

                    // MySQL commits before it runs such a statement, so this holds even if the statement then fails.
                    if (databaseType == DatabaseTypeEnum.Mysql && _MysqlImplicitCommits.Contains(statement.StatementType))
                        implicitCommit = implicitCommit ?? statement.StatementType;

                    Stopwatch statementStopwatch = Stopwatch.StartNew();
                    try
                    {
                        await ExecuteStatementAsync(connection, transaction, databaseType, statements[i], statement, token).ConfigureAwait(false);
                        statement.TotalMs = statementStopwatch.Elapsed.TotalMilliseconds;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && ex is not OperationCanceledException)
                    {
                        statement.TotalMs = statementStopwatch.Elapsed.TotalMilliseconds;
                        statement.Success = false;
                        statement.Error = ex.Message;
                        await TryRollbackAsync(transaction).ConfigureAwait(false);

                        result.RolledBack = implicitCommit == null;
                        result.Error = "Statement " + statement.Index + " of " + statements.Count + " (" + statement.StatementType + ") failed"
                            + (implicitCommit == null
                                ? " and all changes were rolled back: "
                                : ". Earlier changes may have been committed, because MySQL commits implicitly when it runs " + implicitCommit + ". Error: ")
                            + ex.Message;
                        return Complete(result, false, stopwatch);
                    }
                }

                try
                {
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is not OperationCanceledException)
                {
                    result.RolledBack = false;
                    result.Error = "All statements ran, but the commit failed: " + ex.Message + " Check the data before retrying, because the outcome of the commit is unknown.";
                    return Complete(result, false, stopwatch);
                }
            }

            return Complete(result, true, stopwatch);
        }

        /// <summary>
        /// Convert a driver's rows-affected value, where a negative number means not applicable.
        /// </summary>
        /// <param name="recordsAffected">Value of <see cref="DbDataReader.RecordsAffected"/> after the reader is closed.</param>
        /// <returns>Row count, or null.</returns>
        public static int? ToRowsAffected(int recordsAffected)
        {
            return recordsAffected < 0 ? null : recordsAffected;
        }

        #endregion

        #region Private-Methods

        private static async Task ExecuteStatementAsync(DbConnection connection, DbTransaction transaction, DatabaseTypeEnum databaseType, string sql, StatementResult result, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = sql;
                command.Transaction = transaction;

                using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    // Read to the end even after the first result set: a later error is only raised once it is reached.
                    do
                    {
                        if (reader.FieldCount == 0 || result.Data != null) continue;
                        DataTable table = await LoadAsync(reader, databaseType, token).ConfigureAwait(false);
                        result.RowsReturned = table.Rows.Count;
                        result.Data = SerializableDataTable.FromDataTable(table);
                    }
                    while (await reader.NextResultAsync(token).ConfigureAwait(false));

                    await reader.CloseAsync().ConfigureAwait(false);
                    result.RowsAffected = ToRowsAffected(reader.RecordsAffected);
                }
            }
        }

        private static async Task<DataTable> LoadAsync(DbDataReader reader, DatabaseTypeEnum databaseType, CancellationToken token)
        {
            DataTable table = new DataTable("Results");
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < reader.FieldCount; i++)
            {
                string name = reader.GetName(i);
                if (String.IsNullOrWhiteSpace(name)) name = "Column" + (i + 1);
                string unique = name;
                for (int suffix = 1; !names.Add(unique); suffix++) unique = name + "_" + suffix;

                // A SQLite column can hold a different type in every row.
                table.Columns.Add(unique, databaseType == DatabaseTypeEnum.Sqlite ? typeof(object) : reader.GetFieldType(i) ?? typeof(object));
            }

            object[] values = new object[reader.FieldCount];
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                reader.GetValues(values);
                table.Rows.Add(values);
            }

            return table;
        }

        private static async Task TryRollbackAsync(DbTransaction transaction)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The server has already ended the transaction or lost the connection; an uncommitted transaction is
                // discarded in both cases.
            }
        }

        private static QueryResult Complete(QueryResult result, bool success, Stopwatch stopwatch)
        {
            result.Success = success;
            foreach (StatementResult statement in result.Statements)
            {
                result.RowsReturned += statement.RowsReturned;
                if (statement.RowsAffected.HasValue) result.RowsAffected = (result.RowsAffected ?? 0) + statement.RowsAffected.Value;
                if (statement.Data != null) result.Data = statement.Data;
            }

            // Nothing was affected in the end if the batch was undone.
            if (result.RolledBack == true) result.RowsAffected = null;

            result.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
            return result;
        }

        private static string GetLabel(string sql)
        {
            return QueryValidator.GetStatementKeyword(sql) ?? "UNKNOWN";
        }

        #endregion
    }
}
