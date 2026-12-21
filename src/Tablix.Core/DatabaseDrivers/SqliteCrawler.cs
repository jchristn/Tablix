namespace Tablix.Core.DatabaseDrivers
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.Sqlite;
    using SerializableDataTables;
    using Tablix.Core.Enums;
    using Tablix.Core.Models;
    using Tablix.Core.Settings;

    /// <summary>
    /// SQLite database crawler and query executor.
    /// </summary>
    public class SqliteCrawler : IDatabaseCrawler
    {
        #region Public-Methods

        /// <inheritdoc />
        public async Task<DatabaseDetail> CrawlAsync(DatabaseEntry entry, CancellationToken token = default)
        {
            return await CrawlAsync(entry, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<DatabaseDetail> CrawlAsync(DatabaseEntry entry, Func<CrawlProgressUpdate, Task> progressCallback, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            DatabaseDetail detail = new DatabaseDetail
            {
                DatabaseId = entry.Id,
                Type = DatabaseTypeEnum.Sqlite,
                DatabaseName = entry.DatabaseName ?? entry.Filename,
                Schema = entry.Schema,
                Context = entry.Context
            };

            string connectionString = BuildConnectionString(entry);

            using (SqliteConnection connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);

                List<string> tableNames = await GetTableNamesAsync(connection, token).ConfigureAwait(false);
                await ReportProgressAsync(progressCallback, new CrawlProgressUpdate
                {
                    Stage = "tables_discovered",
                    Message = "Discovered " + tableNames.Count + " table(s).",
                    TableCount = tableNames.Count
                }).ConfigureAwait(false);

                int tableIndex = 0;
                foreach (string tableName in tableNames)
                {
                    tableIndex++;
                    TableDetail table = new TableDetail
                    {
                        TableName = tableName,
                        SchemaName = "main"
                    };

                    table.Columns = await GetColumnsAsync(connection, tableName, token).ConfigureAwait(false);
                    table.ForeignKeys = await GetForeignKeysAsync(connection, tableName, token).ConfigureAwait(false);
                    table.Indexes = await GetIndexesAsync(connection, tableName, token).ConfigureAwait(false);

                    detail.Tables.Add(table);
                    await ReportProgressAsync(progressCallback, new CrawlProgressUpdate
                    {
                        Stage = "table_examined",
                        Message = "Examined table " + table.SchemaName + "." + table.TableName + ".",
                        TableName = table.TableName,
                        TableIndex = tableIndex,
                        TableCount = tableNames.Count,
                        RelationshipCount = CountRelationships(detail)
                    }).ConfigureAwait(false);
                }

                await ReportProgressAsync(progressCallback, new CrawlProgressUpdate
                {
                    Stage = "relationships_analyzed",
                    Message = "Analyzed declared relationships.",
                    TableCount = tableNames.Count,
                    RelationshipCount = CountRelationships(detail)
                }).ConfigureAwait(false);

                detail.IsCrawled = true;
                detail.CrawledUtc = DateTime.UtcNow;
            }

            return detail;
        }

        /// <inheritdoc />
        public async Task<QueryResult> ExecuteQueryAsync(DatabaseEntry entry, string query, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (String.IsNullOrWhiteSpace(query)) throw new ArgumentNullException(nameof(query));

            Stopwatch stopwatch = Stopwatch.StartNew();
            string connectionString = BuildConnectionString(entry);

            using (SqliteConnection connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);

                using (SqliteCommand command = new SqliteCommand(query, connection))
                {
                    using (SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        DataTable dataTable = await LoadResultTableAsync(reader, token).ConfigureAwait(false);
                        await reader.CloseAsync().ConfigureAwait(false);

                        stopwatch.Stop();

                        SerializableDataTable serializableTable = SerializableDataTable.FromDataTable(dataTable);

                        return new QueryResult
                        {
                            Success = true,
                            DatabaseId = entry.Id,
                            RowsReturned = dataTable.Rows.Count,
                            RowsAffected = BatchExecutor.ToRowsAffected(reader.RecordsAffected),
                            TotalMs = stopwatch.Elapsed.TotalMilliseconds,
                            Data = serializableTable
                        };
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task<QueryResult> ExecuteBatchAsync(DatabaseEntry entry, IReadOnlyList<string> statements, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (statements == null || statements.Count == 0) throw new ArgumentNullException(nameof(statements));

            using (SqliteConnection connection = new SqliteConnection(BuildConnectionString(entry)))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                return await BatchExecutor.ExecuteAsync(connection, DatabaseTypeEnum.Sqlite, entry.Id, statements, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task TestConnectionAsync(DatabaseEntry entry, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            string connectionString = BuildConnectionString(entry);

            using (SqliteConnection connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private string BuildConnectionString(DatabaseEntry entry)
        {
            if (String.IsNullOrEmpty(entry.Filename))
                throw new ArgumentException("Filename is required for SQLite databases.");

            return "Data Source=" + entry.Filename;
        }

        private static async Task<DataTable> LoadResultTableAsync(SqliteDataReader reader, CancellationToken token)
        {
            DataTable dataTable = new DataTable("Results");
            int fieldCount = reader.FieldCount;
            HashSet<string> columnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < fieldCount; i++)
            {
                string columnName = GetUniqueColumnName(reader.GetName(i), i, columnNames);
                dataTable.Columns.Add(columnName, typeof(object));
            }

            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                object[] values = new object[fieldCount];
                reader.GetValues(values);
                dataTable.Rows.Add(values);
            }

            return dataTable;
        }

        private static string GetUniqueColumnName(string name, int index, HashSet<string> existing)
        {
            string baseName = String.IsNullOrWhiteSpace(name) ? "Column" + (index + 1) : name;
            string candidate = baseName;
            int suffix = 1;

            while (!existing.Add(candidate))
            {
                suffix++;
                candidate = baseName + "_" + suffix;
            }

            return candidate;
        }

        private async Task<List<string>> GetTableNamesAsync(SqliteConnection connection, CancellationToken token)
        {
            List<string> tables = new List<string>();

            using (SqliteCommand command = new SqliteCommand(
                "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name",
                connection))
            {
                using (SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        tables.Add(reader.GetString(0));
                    }
                }
            }

            return tables;
        }

        private async Task<List<ColumnDetail>> GetColumnsAsync(SqliteConnection connection, string tableName, CancellationToken token)
        {
            List<ColumnDetail> columns = new List<ColumnDetail>();

            using (SqliteCommand command = new SqliteCommand("SELECT cid, name, type, \"notnull\", dflt_value, pk FROM pragma_table_info(@table) ORDER BY cid", connection))
            {
                command.Parameters.AddWithValue("@table", tableName);
                using (SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        ColumnDetail column = new ColumnDetail
                        {
                            ColumnName = reader.GetString(1),
                            DataType = reader.IsDBNull(2) ? "TEXT" : reader.GetString(2),
                            IsNullable = reader.GetInt32(3) == 0,
                            IsPrimaryKey = reader.GetInt32(5) > 0,
                            DefaultValue = reader.IsDBNull(4) ? null : reader.GetString(4)
                        };

                        columns.Add(column);
                    }
                }
            }

            return columns;
        }

        private async Task<List<ForeignKeyDetail>> GetForeignKeysAsync(SqliteConnection connection, string tableName, CancellationToken token)
        {
            List<ForeignKeyDetail> foreignKeys = new List<ForeignKeyDetail>();

            using (SqliteCommand command = new SqliteCommand(
                "SELECT fk.id, fk.seq, fk.\"table\", fk.\"from\", "
                // A foreign key that names no column refers to the parent's primary key.
                + "COALESCE(fk.\"to\", (SELECT p.name FROM pragma_table_info(fk.\"table\") p WHERE p.pk = fk.seq + 1), 'rowid') "
                + "FROM pragma_foreign_key_list(@table) fk ORDER BY fk.id, fk.seq",
                connection))
            {
                command.Parameters.AddWithValue("@table", tableName);
                using (SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        ForeignKeyDetail fk = new ForeignKeyDetail
                        {
                            ConstraintName = "fk_" + tableName + "_" + reader.GetString(3),
                            ColumnName = reader.GetString(3),
                            ReferencedTable = reader.GetString(2),
                            ReferencedColumn = reader.GetString(4)
                        };

                        foreignKeys.Add(fk);
                    }
                }
            }

            return foreignKeys;
        }

        private async Task<List<IndexDetail>> GetIndexesAsync(SqliteConnection connection, string tableName, CancellationToken token)
        {
            List<IndexDetail> indexes = new List<IndexDetail>();

            using (SqliteCommand command = new SqliteCommand("SELECT seq, name, \"unique\" FROM pragma_index_list(@table) ORDER BY seq", connection))
            {
                command.Parameters.AddWithValue("@table", tableName);
                using (SqliteDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string indexName = reader.GetString(1);
                        bool isUnique = reader.GetInt32(2) == 1;

                        IndexDetail index = new IndexDetail
                        {
                            IndexName = indexName,
                            IsUnique = isUnique
                        };

                        // Get columns for this index
                        using (SqliteCommand colCommand = new SqliteCommand("SELECT seqno, cid, name FROM pragma_index_info(@index) ORDER BY seqno", connection))
                        {
                            colCommand.Parameters.AddWithValue("@index", indexName);
                            using (SqliteDataReader colReader = await colCommand.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                while (await colReader.ReadAsync(token).ConfigureAwait(false))
                                {
                                    string columnName = colReader.IsDBNull(2) ? "(expression)" : colReader.GetString(2);
                                    if (!index.Columns.Contains(columnName)) index.Columns.Add(columnName);
                                }
                            }
                        }

                        indexes.Add(index);
                    }
                }
            }

            return indexes;
        }

        private static async Task ReportProgressAsync(Func<CrawlProgressUpdate, Task> progressCallback, CrawlProgressUpdate update)
        {
            if (progressCallback != null)
                await progressCallback(update).ConfigureAwait(false);
        }

        private static int CountRelationships(DatabaseDetail detail)
        {
            if (detail == null || detail.Tables == null) return 0;

            int count = 0;
            foreach (TableDetail table in detail.Tables)
            {
                if (table != null && table.ForeignKeys != null)
                    count += table.ForeignKeys.Count;
            }

            return count;
        }

        #endregion
    }
}
