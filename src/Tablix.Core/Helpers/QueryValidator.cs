namespace Tablix.Core.Helpers
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Tablix.Core.Enums;
    using Tablix.Core.Models;
    using Tablix.Core.Sql;

    /// <summary>
    /// Validates SQL queries against allowed statement types.
    /// </summary>
    public static class QueryValidator
    {
        #region Private-Members

        private static readonly HashSet<string> _StatementTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "select", "insert", "update", "delete", "merge", "create", "alter", "drop", "truncate",
            "replace", "pragma", "explain", "show", "describe", "exec", "call"
        };

        // Statements that would end, nest, or reconfigure the transaction Tablix opens around a batch.
        private static readonly HashSet<string> _TransactionControl = new HashSet<string>(StringComparer.Ordinal)
        {
            "BEGIN", "START", "COMMIT", "ROLLBACK", "END", "ABORT", "SAVEPOINT", "SAVE", "RELEASE", "XA"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Validate SQL text and split it into the statements to execute. Every statement, and every write found inside
        /// one (a CTE that deletes, a second T-SQL statement without a separator, SELECT ... INTO, a side-effecting
        /// function), must be permitted before anything may run. In a batch, a surrounding START TRANSACTION or BEGIN and
        /// COMMIT pair is removed, because the batch always runs in a transaction that Tablix owns.
        /// </summary>
        /// <param name="query">SQL text.</param>
        /// <param name="databaseType">Database engine, which decides quoting, comment, and separator rules.</param>
        /// <param name="allowedQueries">Allowed SQL statement types (e.g. SELECT, INSERT).</param>
        /// <param name="allowMultiStatement">Whether more than one statement is permitted.</param>
        /// <returns>Validation result. Never null.</returns>
        public static QueryValidationResult Prepare(string query, DatabaseTypeEnum databaseType, List<string> allowedQueries, bool allowMultiStatement = false)
        {
            if (String.IsNullOrWhiteSpace(query))
                return QueryValidationResult.Rejected("Query cannot be empty.");

            if (allowedQueries == null || allowedQueries.Count == 0)
                return QueryValidationResult.Rejected("No query types are permitted for this database.");

            List<List<SqlToken>> statements;
            List<string> texts;
            try
            {
                List<SqlToken> tokens = SqlTokenizer.Tokenize(query, databaseType, false);
                statements = StatementClassifier.SplitStatements(tokens);
                texts = SliceStatements(query, tokens);
            }
            catch (SqlParseException ex)
            {
                return QueryValidationResult.Rejected("Query could not be parsed: " + ex.Message);
            }

            if (statements.Count == 0)
                return QueryValidationResult.Rejected("Query is empty after removing comments.");

            bool isBatch = statements.Count > 1;
            if (isBatch && !allowMultiStatement)
            {
                QueryValidationResult rejected = QueryValidationResult.Rejected("Multi-statement queries are not supported. Send one statement at a time, without semicolons between statements.");
                rejected.IsMultiStatement = true;
                return rejected;
            }

            if (isBatch)
            {
                string transactionError = UnwrapTransaction(statements, texts);
                if (transactionError != null)
                {
                    QueryValidationResult rejected = QueryValidationResult.Rejected(transactionError);
                    rejected.IsMultiStatement = true;
                    return rejected;
                }
            }

            HashSet<string> allowed = new HashSet<string>(allowedQueries.Select(StatementClassifier.NormalizeOperation), StringComparer.Ordinal);
            for (int i = 0; i < statements.Count; i++)
            {
                string error = CheckPermitted(statements[i], databaseType, allowed, allowedQueries);
                if (error == null) continue;

                QueryValidationResult rejected = QueryValidationResult.Rejected(isBatch ? "Statement " + (i + 1) + ": " + error : error);
                rejected.IsMultiStatement = isBatch;
                return rejected;
            }

            return new QueryValidationResult { Statements = texts, IsMultiStatement = isBatch };
        }

        /// <summary>
        /// Validate a single SQL statement against the allowed query types for a database.
        /// Returns null if valid, or an error message if invalid.
        /// </summary>
        /// <param name="query">SQL query string.</param>
        /// <param name="databaseType">Database engine.</param>
        /// <param name="allowedQueries">List of allowed SQL statement types (e.g. SELECT, INSERT).</param>
        /// <returns>Null if valid, error message if invalid.</returns>
        public static string Validate(string query, DatabaseTypeEnum databaseType, List<string> allowedQueries)
        {
            return Prepare(query, databaseType, allowedQueries).Error;
        }

        /// <summary>
        /// Classify a SQL query into a bounded, lower-case statement type suitable for a metric label.
        /// Known statement keywords (select, insert, update, delete, merge, create, alter, drop, truncate, replace,
        /// pragma, explain, show, describe, exec, call) are returned as-is; anything else, including empty or
        /// unparseable input, returns "other". Never throws.
        /// </summary>
        /// <param name="query">SQL query string. May be null.</param>
        /// <returns>Lower-case statement type, or "other".</returns>
        public static string GetStatementType(string query)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(query)) return "other";

                string stripped = StripLeadingComments(NormalizeSingleStatement(query)).TrimStart();
                if (String.IsNullOrWhiteSpace(stripped)) return "other";

                string keyword = GetEffectiveStatementKeyword(stripped);
                if (String.IsNullOrEmpty(keyword)) return "other";

                string normalized = keyword.ToLowerInvariant();
                return _StatementTypes.Contains(normalized) ? normalized : "other";
            }
            catch (Exception)
            {
                return "other";
            }
        }

        /// <summary>
        /// Get the upper-case keyword that decides what a statement does, looking past leading comments and CTEs.
        /// </summary>
        /// <param name="query">Single SQL statement. May be null.</param>
        /// <returns>Keyword, or null when there is none.</returns>
        public static string GetStatementKeyword(string query)
        {
            if (String.IsNullOrWhiteSpace(query)) return null;
            string keyword = GetEffectiveStatementKeyword(StripLeadingComments(query).TrimStart().TrimStart('('));
            return String.IsNullOrEmpty(keyword) ? null : keyword.ToUpperInvariant();
        }

        /// <summary>
        /// Normalize a single SQL statement for validation and execution.
        /// </summary>
        /// <param name="query">SQL query string.</param>
        /// <returns>Normalized SQL query.</returns>
        public static string NormalizeSingleStatement(string query)
        {
            if (String.IsNullOrWhiteSpace(query)) return query;

            string normalized = query.Trim();
            if (!normalized.EndsWith(";", StringComparison.Ordinal))
                return normalized;

            string withoutTerminator = normalized.Substring(0, normalized.Length - 1).TrimEnd();
            return withoutTerminator.Contains(';') ? normalized : withoutTerminator;
        }

        #endregion

        #region Private-Methods

        private static string CheckPermitted(List<SqlToken> statement, DatabaseTypeEnum databaseType, HashSet<string> allowed, List<string> allowedQueries)
        {
            StatementVerdict verdict = StatementClassifier.ClassifyStatement(statement, databaseType);
            if (!verdict.Recognized || verdict.Operations.Count == 0)
                return "Unable to determine query type (" + verdict.Reason + ").";

            foreach (string operation in verdict.Operations)
            {
                if (allowed.Contains(operation)) continue;

                string cause = operation == verdict.Operations[0] ? String.Empty : " The statement does more than its leading keyword says: " + verdict.Reason + ".";
                return "Query type '" + operation + "' is not permitted. Allowed types: " + String.Join(", ", allowedQueries) + "." + cause;
            }

            return null;
        }

        private static List<string> SliceStatements(string query, List<SqlToken> tokens)
        {
            List<string> texts = new List<string>();
            int start = -1;
            foreach (SqlToken token in tokens)
            {
                if (!token.IsSymbol(';'))
                {
                    if (start < 0) start = token.Position;
                    continue;
                }

                if (start >= 0) texts.Add(query.Substring(start, token.Position - start).TrimEnd());
                start = -1;
            }

            if (start >= 0) texts.Add(query.Substring(start).TrimEnd());
            return texts;
        }

        /// <summary>
        /// Remove a matching outer BEGIN/COMMIT pair and refuse any other transaction control.
        /// </summary>
        /// <returns>Null on success, otherwise the reason for rejection.</returns>
        private static string UnwrapTransaction(List<List<SqlToken>> statements, List<string> texts)
        {
            bool opens = IsTransactionBoundary(statements[0], "BEGIN") || IsStartTransaction(statements[0]);
            List<SqlToken> last = statements[statements.Count - 1];
            bool closes = IsTransactionBoundary(last, "COMMIT") || IsTransactionBoundary(last, "END");
            if (opens && closes)
            {
                statements.RemoveAt(statements.Count - 1);
                statements.RemoveAt(0);
                texts.RemoveAt(texts.Count - 1);
                texts.RemoveAt(0);
                if (statements.Count == 0) return "The transaction contains no statements.";
            }

            for (int i = 0; i < statements.Count; i++)
            {
                if (IsTransactionControl(statements[i]))
                    return "'" + texts[i] + "' is not supported here. A multi-statement query always runs in one transaction managed by Tablix; the only transaction statements allowed are an opening START TRANSACTION or BEGIN paired with a closing COMMIT.";
            }

            return null;
        }

        private static bool IsStartTransaction(List<SqlToken> statement)
        {
            return statement.Count == 2 && statement[0].IsWord("START") && statement[1].IsWord("TRANSACTION");
        }

        private static bool IsTransactionBoundary(List<SqlToken> statement, string keyword)
        {
            if (!statement[0].IsWord(keyword)) return false;
            return statement.Count == 1
                || (statement.Count == 2 && (statement[1].IsWord("TRANSACTION") || statement[1].IsWord("TRAN") || statement[1].IsWord("WORK")));
        }

        private static bool IsTransactionControl(List<SqlToken> statement)
        {
            if (statement[0].Kind != SqlTokenKindEnum.Word) return false;
            if (_TransactionControl.Contains(statement[0].Text)) return true;
            return statement[0].IsWord("SET") && statement.Any(token =>
                token.IsWord("TRANSACTION")
                || token.IsWord("AUTOCOMMIT")
                || token.IsWord("IMPLICIT_TRANSACTIONS")
                || (token.Kind == SqlTokenKindEnum.Variable && token.Text.EndsWith("autocommit", StringComparison.OrdinalIgnoreCase)));
        }

        private static string GetEffectiveStatementKeyword(string sql)
        {
            string firstWord = ReadWord(sql, 0, out int nextIndex);
            if (!String.Equals(firstWord, "WITH", StringComparison.OrdinalIgnoreCase))
                return firstWord;

            int index = nextIndex;
            SkipWhitespace(sql, ref index);

            string maybeRecursive = ReadWord(sql, index, out int afterMaybeRecursive);
            if (String.Equals(maybeRecursive, "RECURSIVE", StringComparison.OrdinalIgnoreCase))
                index = afterMaybeRecursive;

            while (index < sql.Length)
            {
                SkipWhitespace(sql, ref index);
                string cteName = ReadWord(sql, index, out index);
                if (String.IsNullOrEmpty(cteName)) return firstWord;

                SkipWhitespace(sql, ref index);
                if (index < sql.Length && sql[index] == '(')
                {
                    index = FindMatchingParen(sql, index);
                    if (index < 0) return firstWord;
                    index++;
                }

                SkipWhitespace(sql, ref index);
                string asKeyword = ReadWord(sql, index, out index);
                if (!String.Equals(asKeyword, "AS", StringComparison.OrdinalIgnoreCase))
                    return firstWord;

                SkipWhitespace(sql, ref index);
                if (index >= sql.Length || sql[index] != '(')
                    return firstWord;

                index = FindMatchingParen(sql, index);
                if (index < 0) return firstWord;
                index++;

                SkipWhitespace(sql, ref index);
                if (index < sql.Length && sql[index] == ',')
                {
                    index++;
                    continue;
                }

                return ReadWord(sql, index, out _);
            }

            return firstWord;
        }

        private static string ReadWord(string sql, int startIndex, out int nextIndex)
        {
            nextIndex = startIndex;
            if (String.IsNullOrEmpty(sql)) return null;

            SkipWhitespace(sql, ref nextIndex);
            int wordStart = nextIndex;
            while (nextIndex < sql.Length && (Char.IsLetterOrDigit(sql[nextIndex]) || sql[nextIndex] == '_'))
            {
                nextIndex++;
            }

            return nextIndex == wordStart ? null : sql.Substring(wordStart, nextIndex - wordStart);
        }

        private static void SkipWhitespace(string sql, ref int index)
        {
            while (index < sql.Length && Char.IsWhiteSpace(sql[index]))
            {
                index++;
            }
        }

        private static int FindMatchingParen(string sql, int openParenIndex)
        {
            int depth = 0;
            for (int i = openParenIndex; i < sql.Length; i++)
            {
                char ch = sql[i];
                if (ch == '\'')
                {
                    i = SkipSingleQuotedString(sql, i);
                    continue;
                }

                if (ch == '"')
                {
                    i = SkipDoubleQuotedString(sql, i);
                    continue;
                }

                if (ch == '[')
                {
                    i = SkipBracketQuotedIdentifier(sql, i);
                    continue;
                }

                if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
                {
                    i = SkipLineComment(sql, i);
                    continue;
                }

                if (ch == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    i = SkipBlockComment(sql, i);
                    continue;
                }

                if (ch == '(')
                {
                    depth++;
                    continue;
                }

                if (ch == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }

            return -1;
        }

        private static int SkipSingleQuotedString(string sql, int quoteIndex)
        {
            for (int i = quoteIndex + 1; i < sql.Length; i++)
            {
                if (sql[i] != '\'') continue;
                if (i + 1 < sql.Length && sql[i + 1] == '\'')
                {
                    i++;
                    continue;
                }

                return i;
            }

            return sql.Length - 1;
        }

        private static int SkipDoubleQuotedString(string sql, int quoteIndex)
        {
            for (int i = quoteIndex + 1; i < sql.Length; i++)
            {
                if (sql[i] != '"') continue;
                if (i + 1 < sql.Length && sql[i + 1] == '"')
                {
                    i++;
                    continue;
                }

                return i;
            }

            return sql.Length - 1;
        }

        private static int SkipBracketQuotedIdentifier(string sql, int bracketIndex)
        {
            int closeIndex = sql.IndexOf(']', bracketIndex + 1);
            return closeIndex < 0 ? sql.Length - 1 : closeIndex;
        }

        private static int SkipLineComment(string sql, int commentIndex)
        {
            int newlineIndex = sql.IndexOf('\n', commentIndex + 2);
            return newlineIndex < 0 ? sql.Length - 1 : newlineIndex;
        }

        private static int SkipBlockComment(string sql, int commentIndex)
        {
            int endIndex = sql.IndexOf("*/", commentIndex + 2, StringComparison.Ordinal);
            return endIndex < 0 ? sql.Length - 1 : endIndex + 1;
        }

        private static string StripLeadingComments(string sql)
        {
            string result = sql;

            while (true)
            {
                result = result.TrimStart();

                // Strip single-line comments
                if (result.StartsWith("--"))
                {
                    int newlineIndex = result.IndexOf('\n');
                    if (newlineIndex < 0)
                        return "";
                    result = result.Substring(newlineIndex + 1);
                    continue;
                }

                // Strip block comments
                if (result.StartsWith("/*"))
                {
                    int endIndex = result.IndexOf("*/");
                    if (endIndex < 0)
                        return "";
                    result = result.Substring(endIndex + 2);
                    continue;
                }

                break;
            }

            return result;
        }

        #endregion
    }
}
