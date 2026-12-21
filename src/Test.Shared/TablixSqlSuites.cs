namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Tablix.Core.DatabaseDrivers;
    using Tablix.Core.Enums;
    using Tablix.Core.Helpers;
    using Tablix.Core.Models;
    using Tablix.Core.Settings;
    using Tablix.Core.Sql;
    using Tablix.Server;
    using Touchstone.Core;
    using static Test.Shared.TablixSuites;

    /// <summary>
    /// Tests for SQL classification, the query guard, and multi-statement execution.
    /// </summary>
    public static class TablixSqlSuites
    {
        #region Private-Members

        private const DatabaseTypeEnum _Postgres = DatabaseTypeEnum.Postgresql;
        private const DatabaseTypeEnum _Mysql = DatabaseTypeEnum.Mysql;
        private const DatabaseTypeEnum _SqlServer = DatabaseTypeEnum.SqlServer;
        private const DatabaseTypeEnum _Sqlite = DatabaseTypeEnum.Sqlite;

        private const string _FlagSchema =
            "CREATE TABLE featureflags (id INTEGER PRIMARY KEY, featurekey TEXT NOT NULL UNIQUE, isenabled INTEGER NOT NULL);"
            + "INSERT INTO featureflags (featurekey, isenabled) VALUES ('existing', 0);";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Statement classifier tests.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor ClassifierSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: "SqlClassifier",
                displayName: "SQL Classifier Tests",
                cases: new List<TestCaseDescriptor>
                {
                    Case("SqlClassifier", "EffectTable", "Every classifier table row has the expected effect", ct =>
                    {
                        List<ClassifierCase> cases = ClassifierCases.Build();
                        True(cases.Count > 250, "The classifier table should not shrink.");
                        List<string> failures = new List<string>();
                        foreach (ClassifierCase row in cases)
                        {
                            StatementClassification actual = StatementClassifier.Classify(row.Sql, row.Engine, row.AllowMultiple);
                            if (actual.Effect != row.Expected || actual.Rejected != row.Rejected)
                                failures.Add(row.Engine + ": " + row.Sql + " => " + actual.Effect + (actual.Rejected ? " rejected" : "") + " (" + actual.Reason + ")");
                        }

                        Equal(String.Empty, String.Join("\n", failures), "Classifier mismatches.");
                        return Task.CompletedTask;
                    }),
                    Case("SqlClassifier", "ReadOnlyEntryAdmitsOnlyReads", "A read-only allow list admits every table read and no write", ct =>
                    {
                        // PRAGMA is left out: permitting it permits its assignments as well.
                        List<string> readOnly = new List<string> { "SELECT", "VALUES", "TABLE", "SHOW", "EXPLAIN", "DESCRIBE", "WAITFOR" };
                        List<string> failures = new List<string>();
                        foreach (ClassifierCase row in ClassifierCases.Build().Where(row => !row.Rejected && !row.Sql.StartsWith("PRAGMA", StringComparison.Ordinal)))
                        {
                            QueryValidationResult result = QueryValidator.Prepare(row.Sql, row.Engine, readOnly, row.AllowMultiple);
                            if (result.IsValid != (row.Expected == StatementEffectEnum.Read))
                                failures.Add(row.Engine + ": " + row.Sql + " => " + (result.Error ?? "allowed"));
                        }

                        Equal(String.Empty, String.Join("\n", failures), "Read-only guard mismatches.");
                        return Task.CompletedTask;
                    })
                });
        }

        /// <summary>
        /// Allow list and statement splitting tests.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor QueryGuardSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: "QueryGuard",
                displayName: "Query Guard Tests",
                cases: new List<TestCaseDescriptor>
                {
                    Case("QueryGuard", "HiddenWritesNeedPermission", "Writes hidden inside a SELECT need their own permission", ct =>
                    {
                        AssertNeeds(_Postgres, "WITH d AS (DELETE FROM orders RETURNING *) SELECT * FROM d", "SELECT", "DELETE");
                        AssertNeeds(_Postgres, "WITH a AS (INSERT INTO x VALUES (1) RETURNING *), b AS (UPDATE y SET z = 1 RETURNING *) SELECT * FROM a, b", "SELECT", "INSERT", "UPDATE");
                        AssertNeeds(_Postgres, "EXPLAIN ANALYZE DELETE FROM t", "EXPLAIN", "DELETE");
                        AssertNeeds(_Postgres, "SELECT * INTO copy FROM t", "SELECT", "CREATE");
                        AssertNeeds(_Postgres, "SELECT 1INTO copy", "SELECT", "CREATE");
                        AssertNeeds(_Postgres, "SELECT * FROM t FOR UPDATE", "SELECT", "UPDATE");
                        AssertNeeds(_Postgres, "SELECT nextval('s')", "SELECT", "CALL");
                        AssertNeeds(_Postgres, "SELECT \"pg_terminate_backend\"(1)", "SELECT", "EXEC");
                        AssertNeeds(_Postgres, "SELECT 1 -- note\rINTO copy", "SELECT", "CREATE");
                        AssertNeeds(_Postgres, "DO $$ BEGIN UPDATE t SET a = 1; DELETE FROM t; END $$", "DO", "UPDATE", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT NEXT VALUE FOR dbo.seq", "SELECT", "CALL");
                        AssertNeeds(_SqlServer, "MERGE t USING s ON t.id = s.id WHEN MATCHED THEN DELETE", "MERGE", "DELETE");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "TsqlUnseparatedStatements", "T-SQL statements without a separator need their own permission", ct =>
                    {
                        AssertNeeds(_SqlServer, "SELECT 1 DELETE FROM t", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT 1DELETE FROM t", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT 1.DROP TABLE t", "SELECT", "DROP");
                        AssertNeeds(_SqlServer, "SELECT 1eDELETE FROM t", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT 0xDROP TABLE t DROP TABLE u", "SELECT", "DROP");
                        AssertNeeds(_SqlServer, "SELECT * FROM t no DELETE FROM u", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT * FROM t after DELETE FROM u", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT * FROM t instead DELETE FROM u", "SELECT", "DELETE");
                        AssertNeeds(_SqlServer, "SELECT 1 IF(1 = 1) DROP TABLE t", "SELECT", "IF", "DROP");
                        AssertNeeds(_SqlServer, "INSERT INTO t VALUES (1) UPDATE t SET a = 1", "INSERT", "UPDATE");
                        AssertNeeds(_SqlServer, "INSERT INTO t VALUES (1) SELECT * INTO u FROM t", "INSERT", "CREATE");
                        AssertNeeds(_SqlServer, "UPDATE t SET a = 1 DELETE FROM t EXEC sp_who", "UPDATE", "DELETE", "EXEC");
                        AssertNeeds(_SqlServer, "ALTER TABLE t ADD x INT DROP TABLE u", "ALTER", "DROP");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "ClausesAreNotStatements", "Clauses that reuse statement keywords do not need extra permission", ct =>
                    {
                        AssertAllowed(_Mysql, "INSERT INTO t (a) VALUES (1) ON DUPLICATE KEY UPDATE a = 2", "INSERT");
                        AssertAllowed(_Postgres, "INSERT INTO t VALUES (1) ON CONFLICT (id) DO UPDATE SET a = 2", "INSERT");
                        AssertAllowed(_SqlServer, "INSERT INTO t (a) SELECT a FROM s", "INSERT");
                        AssertAllowed(_SqlServer, "MERGE t USING s ON t.id = s.id WHEN MATCHED THEN UPDATE SET a = 1 WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id)", "MERGE");
                        AssertAllowed(_SqlServer, "ALTER TABLE t DROP COLUMN x", "ALTER");
                        AssertAllowed(_SqlServer, "ALTER TABLE t ALTER COLUMN x INT", "ALTER");
                        AssertAllowed(_SqlServer, "ALTER TABLE t ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES b (id) ON DELETE CASCADE ON UPDATE CASCADE", "ALTER");
                        AssertAllowed(_SqlServer, "SELECT enable, disable FROM t", "SELECT");
                        AssertAllowed(_Mysql, "SELECT enable, `set` FROM t", "SELECT");
                        AssertAllowed(_Postgres, "SELECT start, enable FROM t", "SELECT");
                        AssertAllowed(_Mysql, "SELECT REPLACE(a, 'x', 'y'), INSERT('abc', 1, 1, 'x') FROM t", "SELECT");
                        AssertAllowed(_Postgres, "EXECUTE p", "EXECUTE");
                        AssertAllowed(_Postgres, "EXECUTE p", "exec");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "AmbiguousTextFailsClosed", "Text an engine may read differently is refused", ct =>
                    {
                        List<string> everything = new List<string> { "SELECT", "DROP", "INSERT", "DELETE" };
                        // Skipped by a server older than the version, so the quote inside would hide the DROP.
                        Contains(QueryValidator.Validate("SELECT 1 /*!99999 ' */; DROP TABLE t -- '", _Mysql, everything), "executable comment", "Versioned comment must be refused.");
                        Contains(QueryValidator.Validate("SELECT 1 /*M! ' */; DROP TABLE t -- '", _Mysql, everything), "executable comment", "MariaDB comment must be refused.");
                        Contains(QueryValidator.Validate("SELECT 1 --\u00a0; DROP TABLE t", _Mysql, everything), "Multi-statement", "MySQL needs ASCII whitespace after -- to start a comment.");
                        Contains(QueryValidator.Validate("SELECT 1 --\r; DROP TABLE t", _Postgres, everything), "Multi-statement", "PostgreSQL ends a comment at a carriage return.");
                        Contains(QueryValidator.Validate("SELECT 1 -- x\rDROP TABLE t", _SqlServer, everything), "carriage return", "Bare carriage return must be refused.");
                        Contains(QueryValidator.Validate("SELECT 1\0", _Sqlite, everything), "NUL", "NUL must be refused.");
                        Contains(QueryValidator.Validate("SELECT 'open", _Sqlite, everything), "Unterminated", "Unterminated string must be refused.");
                        AssertAllowed(_SqlServer, "SELECT 1 -- x\r\nFROM t", "SELECT");
                        AssertAllowed(_Mysql, "SELECT '/*! text */'", "SELECT");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "SeparatorsAreTokenized", "Semicolons in strings, comments, and quoted names do not split", ct =>
                    {
                        AssertAllowed(_Sqlite, "SELECT ';' AS \"a;b\" -- ; DROP TABLE t", "SELECT");
                        AssertAllowed(_Postgres, "SELECT $x$ ; DELETE FROM t; $x$", "SELECT");
                        QueryValidationResult result = QueryValidator.Prepare("/* a;b */ SELECT ';';\n-- next\nSELECT 2 ;; ", _Sqlite, new List<string> { "SELECT" }, true);
                        Null(result.Error, "Batch should be valid.");
                        Equal("SELECT ';'|SELECT 2", String.Join("|", result.Statements), "Statements should be cut at separators only.");
                        True(result.IsMultiStatement, "Two statements are a batch.");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "BatchChecksEveryStatement", "Every statement in a batch is checked before any runs", ct =>
                    {
                        List<string> allowed = new List<string> { "SELECT", "UPDATE" };
                        QueryValidationResult result = QueryValidator.Prepare("SELECT 1; UPDATE t SET a = 1; DELETE FROM t", _Mysql, allowed, true);
                        Contains(result.Error, "Statement 3", "The offending statement should be identified.");
                        Contains(result.Error, "DELETE", "The missing permission should be named.");
                        Equal(0, result.Statements.Count, "A rejected batch must expose nothing to execute.");
                        Null(QueryValidator.Prepare("SELECT 1; UPDATE t SET a = 1", _Mysql, allowed, true).Error, "Permitted batch should pass.");
                        Contains(QueryValidator.Prepare("SELECT 1; SELECT 2", _Mysql, allowed, false).Error, "Multi-statement", "Batches are off by default.");
                        False(new DatabaseEntry().AllowMultiStatement, "New entries must not allow batches.");
                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "TransactionWrapperRemoved", "An outer transaction is unwrapped and other transaction control is refused", ct =>
                    {
                        foreach (string open in new[] { "START TRANSACTION", "BEGIN", "begin transaction", "BEGIN WORK", "BEGIN TRAN" })
                        {
                            QueryValidationResult result = Batch(open + "; UPDATE t SET a = 1; UPDATE t SET a = 2; COMMIT;");
                            Null(result.Error, open + " should be accepted as a wrapper.");
                            Equal(2, result.Statements.Count, "The wrapper should be removed.");
                        }

                        Equal(1, Batch("BEGIN; UPDATE t SET a = 1; COMMIT").Statements.Count, "A single wrapped statement should remain.");
                        Contains(Batch("BEGIN; COMMIT").Error, "no statements", "Empty transaction.");
                        foreach (string sql in new[]
                        {
                            "BEGIN; UPDATE t SET a = 1",
                            "UPDATE t SET a = 1; COMMIT",
                            "BEGIN; UPDATE t SET a = 1; ROLLBACK",
                            "BEGIN; UPDATE t SET a = 1; COMMIT; UPDATE t SET a = 2; COMMIT",
                            "UPDATE t SET a = 1; SAVEPOINT x; UPDATE t SET a = 2",
                            "SET autocommit = 1; UPDATE t SET a = 1",
                            "SET @@session.autocommit = 1; UPDATE t SET a = 1",
                            "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; UPDATE t SET a = 1"
                        })
                        {
                            Contains(Batch(sql).Error, "managed by Tablix", "Transaction control must be refused: " + sql);
                        }

                        return Task.CompletedTask;
                    }),
                    Case("QueryGuard", "ReportedScriptAccepted", "The feature flag script from the dashboard report is accepted", ct =>
                    {
                        string script = "START TRANSACTION;\nUPDATE featureflags SET isenabled = 1 WHERE featurekey = 'journal_export_v4';\n"
                            + "INSERT INTO featureflags (featurekey, isenabled, userguidcsv, description, created)\n"
                            + "SELECT 'journal_export_v4', 1, NULL, 'Journal exports v4.0', UTC_TIMESTAMP() FROM DUAL\n"
                            + "WHERE NOT EXISTS (SELECT 1 FROM featureflags WHERE featurekey = 'journal_export_v4');\nCOMMIT;";
                        QueryValidationResult result = QueryValidator.Prepare(script, _Mysql, new List<string> { "INSERT", "UPDATE" }, true);
                        Null(result.Error, "Script should be accepted.");
                        Equal(2, result.Statements.Count, "Script should yield two statements.");
                        return Task.CompletedTask;
                    })
                });
        }

        /// <summary>
        /// Multi-statement execution tests.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor BatchExecutionSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: "BatchExecution",
                displayName: "Batch Execution Tests",
                cases: new List<TestCaseDescriptor>
                {
                    Case("BatchExecution", "CommitsAndReportsEachStatement", "A batch commits and reports rows for each statement", async ct =>
                    {
                        await WithCustomSqliteDatabaseAsync(_FlagSchema, async entry =>
                        {
                            QueryResult result = await RunAsync(entry, ct,
                                "UPDATE featureflags SET isenabled = 1",
                                "INSERT INTO featureflags (featurekey, isenabled) VALUES ('a', 1), ('b', 1)",
                                "SELECT featurekey, featurekey FROM featureflags").ConfigureAwait(false);

                            True(result.Success, "Batch should succeed: " + result.Error);
                            Equal(3, result.Statements.Count, "One result per statement.");
                            Equal("UPDATE,INSERT,SELECT", String.Join(",", result.Statements.Select(s => s.StatementType)), "Statement types.");
                            Equal<int?>(1, result.Statements[0].RowsAffected, "UPDATE rows.");
                            Equal<int?>(2, result.Statements[1].RowsAffected, "INSERT rows.");
                            Null(result.Statements[2].RowsAffected, "SELECT affects no rows.");
                            Equal(3, result.Statements[2].RowsReturned, "SELECT rows.");
                            Equal(2, result.Statements[2].Data.Columns.Count, "Duplicate column names should be kept apart.");
                            Null(result.Statements[0].Data, "UPDATE has no result set.");
                            Equal<int?>(3, result.RowsAffected, "Total rows affected.");
                            Equal(3, result.Data.Rows.Count, "Top-level data is the last result set.");
                            Null(result.RolledBack, "A committed batch was not rolled back.");
                            Equal(3L, await CountAsync(entry, ct).ConfigureAwait(false), "Changes must be committed.");
                        }).ConfigureAwait(false);
                    }),
                    Case("BatchExecution", "FailureRollsBack", "A failing statement stops the batch and undoes earlier ones", async ct =>
                    {
                        await WithCustomSqliteDatabaseAsync(_FlagSchema, async entry =>
                        {
                            QueryResult result = await RunAsync(entry, ct,
                                "INSERT INTO featureflags (featurekey, isenabled) VALUES ('a', 1)",
                                "INSERT INTO featureflags (featurekey, isenabled) VALUES ('existing', 1)",
                                "DELETE FROM featureflags").ConfigureAwait(false);

                            False(result.Success, "Batch should fail.");
                            Equal(2, result.Statements.Count, "Nothing may run after the failure.");
                            True(result.Statements[0].Success, "First statement ran.");
                            False(result.Statements[1].Success, "Second statement failed.");
                            Contains(result.Error, "Statement 2 of 3 (INSERT)", "Error should locate the failure.");
                            Equal<bool?>(true, result.RolledBack, "Batch should be rolled back.");
                            Null(result.RowsAffected, "Rolled back rows must not be reported as affected.");
                            Equal(1L, await CountAsync(entry, ct).ConfigureAwait(false), "Earlier insert must be undone.");
                        }).ConfigureAwait(false);
                    }),
                    Case("BatchExecution", "CancellationRollsBack", "A cancelled batch changes nothing", async ct =>
                    {
                        await WithCustomSqliteDatabaseAsync(_FlagSchema, async entry =>
                        {
                            using CancellationTokenSource source = new CancellationTokenSource();
                            source.Cancel();
                            bool cancelled = false;
                            try
                            {
                                await RunAsync(entry, source.Token, "DELETE FROM featureflags").ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                cancelled = true;
                            }

                            True(cancelled, "Cancellation should be thrown.");
                            Equal(1L, await CountAsync(entry, ct).ConfigureAwait(false), "Nothing may change.");
                        }).ConfigureAwait(false);
                    }),
                    Case("BatchExecution", "SingleStatementReportsRowsAffected", "A single write reports rows affected", async ct =>
                    {
                        await WithCustomSqliteDatabaseAsync(_FlagSchema, async entry =>
                        {
                            IDatabaseCrawler crawler = CrawlerFactory.Create(entry.Type);
                            QueryResult update = await crawler.ExecuteQueryAsync(entry, "UPDATE featureflags SET isenabled = 1", ct).ConfigureAwait(false);
                            Equal<int?>(1, update.RowsAffected, "UPDATE rows.");
                            Null(update.Statements, "A single statement has no statement list.");
                            QueryResult select = await crawler.ExecuteQueryAsync(entry, "SELECT * FROM featureflags", ct).ConfigureAwait(false);
                            Null(select.RowsAffected, "SELECT affects no rows.");
                        }).ConfigureAwait(false);
                    }),
                    Case("BatchExecution", "SettingPersists", "AllowMultiStatement survives create, read, update, and enumerate", async ct =>
                    {
                        await WithTempPersistenceAsync(async persistence =>
                        {
                            await persistence.DatabaseConnections.CreateAsync(new DatabaseEntry { Id = "batch_db", AllowMultiStatement = true }, ct).ConfigureAwait(false);
                            DatabaseEntry read = await persistence.DatabaseConnections.ReadAsync("batch_db", ct).ConfigureAwait(false);
                            True(read.AllowMultiStatement, "Created value should persist.");
                            True(DatabaseSummary.From(read).AllowMultiStatement, "Summary should expose the setting.");
                            read.AllowMultiStatement = false;
                            await persistence.DatabaseConnections.UpdateAsync(read, true, ct).ConfigureAwait(false);
                            List<DatabaseEntry> all = await persistence.DatabaseConnections.EnumerateAsync(100, 0, null, ct).ConfigureAwait(false);
                            False(all.Single(entry => entry.Id == "batch_db").AllowMultiStatement, "Updated value should persist.");
                        }).ConfigureAwait(false);
                    }),
                    Case("BatchExecution", "ModelsStaySingleStatement", "MCP and chat refuse batches even when the entry allows them", async ct =>
                    {
                        await WithCustomSqliteDatabaseAsync(_FlagSchema, async entry =>
                        {
                            entry.AllowedQueries = new List<string> { "SELECT", "DELETE" };
                            entry.AllowMultiStatement = true;
                            await WithTempPersistenceAsync(async persistence =>
                            {
                                await ConfigureOnlyDatabaseAsync(persistence, entry, ct).ConfigureAwait(false);
                                Dictionary<string, Func<object, Task<object>>> tools = RegisteredTools(persistence, new CrawlCache());
                                QueryResult mcp = ConvertObject<QueryResult>(await tools["tablix_execute_query"](new McpExecuteQueryRequest { DatabaseId = entry.Id, Query = "SELECT 1; DELETE FROM featureflags" }).ConfigureAwait(false));
                                False(mcp.Success, "MCP must refuse a batch.");
                                Contains(mcp.Error, "Multi-statement", "MCP should explain the refusal.");
                            }).ConfigureAwait(false);

                            ChatQueryExecutionService chat = new ChatQueryExecutionService(new CrawlCache());
                            ChatQueryExecutionResult result = await chat.ExecuteAsync(entry, "SELECT 1; DELETE FROM featureflags", false, ct).ConfigureAwait(false);
                            False(result.Success, "Chat must refuse a batch.");
                            Contains(result.ValidationError, "Multi-statement", "Chat should explain the refusal.");
                            Equal(1L, await CountAsync(entry, ct).ConfigureAwait(false), "Nothing may be deleted.");
                        }).ConfigureAwait(false);
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static QueryValidationResult Batch(string sql)
        {
            return QueryValidator.Prepare(sql, _Mysql, new List<string> { "UPDATE", "SET", "BEGIN", "START", "COMMIT", "ROLLBACK", "SAVEPOINT" }, true);
        }

        private static void AssertAllowed(DatabaseTypeEnum engine, string sql, params string[] allowed)
        {
            Null(QueryValidator.Validate(sql, engine, allowed.ToList()), engine + " should allow: " + sql);
        }

        /// <summary>
        /// Assert that a statement runs with exactly these permissions and is refused when any one is missing.
        /// </summary>
        private static void AssertNeeds(DatabaseTypeEnum engine, string sql, params string[] operations)
        {
            AssertAllowed(engine, sql, operations);
            foreach (string missing in operations)
            {
                List<string> allowed = operations.Where(operation => operation != missing).Append("NONE").ToList();
                Contains(QueryValidator.Validate(sql, engine, allowed), "'" + missing + "' is not permitted", engine + " should need " + missing + ": " + sql);
            }
        }

        private static Task<QueryResult> RunAsync(DatabaseEntry entry, CancellationToken token, params string[] statements)
        {
            return CrawlerFactory.Create(entry.Type).ExecuteBatchAsync(entry, statements, token);
        }

        private static async Task<long> CountAsync(DatabaseEntry entry, CancellationToken token)
        {
            QueryResult result = await CrawlerFactory.Create(entry.Type).ExecuteQueryAsync(entry, "SELECT COUNT(*) AS total FROM featureflags", token).ConfigureAwait(false);
            return Convert.ToInt64(result.Data.Rows[0]["total"]);
        }

        #endregion
    }
}
