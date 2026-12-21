namespace Tablix.Core.Sql
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Tablix.Core.Enums;

    /// <summary>
    /// Classifies SQL text as Read, Write, or Destructive, and reports every operation a statement performs so a caller
    /// can check each one against an allow list. Ported from Hugo. Uses a dialect-aware tokenizer and covers
    /// multi-statement text, CTE bodies, <c>EXPLAIN ANALYZE</c>, implicit T-SQL statement boundaries, dynamic SQL in
    /// literals, and known side-effecting functions. Fails closed: anything it cannot parse or recognize is Destructive.
    /// It cannot see inside user-defined functions, procedures, or triggers. Pure and thread-safe.
    /// </summary>
    public static class StatementClassifier
    {
        #region Private-Members

        private const int _MaxDepth = 16;

        private static readonly HashSet<string> _ReadStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "SELECT", "VALUES", "TABLE", "SHOW", "HELP"
        };

        private static readonly HashSet<string> _WriteStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "INSERT", "UPDATE", "MERGE", "CREATE", "GRANT", "CALL", "EXEC", "EXECUTE", "REPLACE", "UPSERT", "SET",
            "VACUUM", "ANALYZE", "ANALYSE", "COPY", "LOAD", "LOCK", "UNLOCK", "REINDEX", "CLUSTER", "REFRESH", "COMMENT",
            "ATTACH", "DETACH", "DECLARE", "FETCH", "CLOSE", "OPEN", "MOVE", "LISTEN", "UNLISTEN", "NOTIFY", "CHECKPOINT",
            "OPTIMIZE", "CHECK", "REPAIR", "FLUSH", "RESET", "DISCARD", "PREPARE", "DEALLOCATE", "USE", "BEGIN", "START",
            "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE", "END", "ABORT", "BACKUP", "DBCC", "PRINT", "ENABLE", "DISABLE",
            "INSTALL", "HANDLER", "SECURITY", "IMPORT", "RECONFIGURE", "BULK", "THROW", "RAISERROR", "IF", "WHILE", "DO",
            "SAVE", "WRITETEXT", "UPDATETEXT", "GOTO", "RETURN", "BREAK", "CONTINUE", "REVERT", "WAITFOR", "XA", "CACHE", "BINLOG", "CHANGE", "STOP"
        };

        private static readonly HashSet<string> _DestructiveStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "DELETE", "DROP", "TRUNCATE", "ALTER", "REVOKE", "DENY", "RENAME", "KILL", "SHUTDOWN", "RESTORE", "PURGE",
            "UNINSTALL"
        };

        // Words that start a statement inside a T-SQL batch or a procedural body, where no separator is needed. All of
        // them except ENABLE and DISABLE are reserved in T-SQL, so an unquoted column cannot be named after one.
        private static readonly HashSet<string> _HiddenWriteWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "INSERT", "UPDATE", "MERGE", "CREATE", "GRANT", "EXEC", "EXECUTE", "SET", "DECLARE", "BACKUP", "DBCC", "USE",
            "BEGIN", "COMMIT", "ROLLBACK", "IF", "WHILE", "WAITFOR", "BULK", "RECONFIGURE", "CHECKPOINT", "PRINT",
            "RAISERROR", "ENABLE", "DISABLE", "SAVE", "WRITETEXT", "UPDATETEXT", "TRUNCATE", "DELETE", "DROP", "ALTER",
            "REVOKE", "DENY", "KILL", "SHUTDOWN", "RESTORE"
        };

        // The subset looked for after a statement that is itself a write, where SET and similar words are its clauses.
        private static readonly HashSet<string> _HiddenAfterWriteWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "INSERT", "UPDATE", "MERGE", "CREATE", "GRANT", "EXEC", "EXECUTE", "BACKUP", "BULK", "WRITETEXT", "UPDATETEXT",
            "TRUNCATE", "DELETE", "DROP", "ALTER", "REVOKE", "DENY", "KILL", "SHUTDOWN", "RESTORE"
        };

        // Statements whose body can hold further statements without a separator on any engine.
        private static readonly HashSet<string> _ProceduralStatements = new HashSet<string>(StringComparer.Ordinal)
        {
            "BEGIN", "DECLARE", "IF", "WHILE"
        };

        // Object types that make DROP, ALTER, or CREATE a statement rather than a clause of ALTER.
        private static readonly HashSet<string> _DdlObjects = new HashSet<string>(StringComparer.Ordinal)
        {
            "TABLE", "VIEW", "PROCEDURE", "PROC", "FUNCTION", "TRIGGER", "DATABASE", "SCHEMA", "USER", "LOGIN", "ROLE",
            "INDEX", "SEQUENCE", "TYPE", "SYNONYM"
        };

        // Operations worth requiring when they are found inside another statement or inside dynamic SQL. Control flow is
        // left out: it is covered by the statement that contains it.
        private static readonly HashSet<string> _EmbeddedOperations = new HashSet<string>(StringComparer.Ordinal)
        {
            "INSERT", "UPDATE", "DELETE", "MERGE", "REPLACE", "UPSERT", "CREATE", "ALTER", "DROP", "TRUNCATE", "RENAME",
            "GRANT", "REVOKE", "DENY", "CALL", "EXEC", "KILL", "SHUTDOWN", "BACKUP", "RESTORE", "BULK", "COPY", "LOAD",
            "WRITETEXT", "UPDATETEXT", "DBCC", "RECONFIGURE", "ENABLE", "DISABLE"
        };

        // Words after which a statement keyword is part of the current clause. All are reserved in T-SQL: a word that could
        // be a column or table alias must not be listed, or "FROM t alias DELETE FROM u" would hide the DELETE.
        private static readonly HashSet<string> _BenignPredecessors = new HashSet<string>(StringComparer.Ordinal)
        {
            "ON", "OR", "OF", "FOR", "THEN", "GRANT", "REVOKE", "DENY", "KEY", ",", "."
        };

        private static readonly HashSet<string> _NestedDmlWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "DROP", "ALTER", "CREATE"
        };

        private static readonly HashSet<string> _InnerStatementStarts = new HashSet<string>(StringComparer.Ordinal)
        {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "WITH", "VALUES", "TABLE", "REPLACE", "CREATE", "DECLARE",
            "EXECUTE", "UPSERT", "SHOW"
        };

        private static readonly HashSet<string> _WithMainStarts = new HashSet<string>(StringComparer.Ordinal)
        {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "VALUES", "TABLE"
        };

        private static readonly HashSet<string> _ExplainOptionWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "VERBOSE", "EXTENDED", "PARTITIONS", "QUERY", "PLAN", "COSTS", "BUFFERS", "SETTINGS", "WAL", "TIMING",
            "SUMMARY", "GENERIC_PLAN", "MEMORY", "SERIALIZE"
        };

        private static readonly HashSet<string> _ReadPragmasWithArguments = new HashSet<string>(StringComparer.Ordinal)
        {
            "TABLE_INFO", "TABLE_XINFO", "TABLE_LIST", "INDEX_LIST", "INDEX_INFO", "INDEX_XINFO", "FOREIGN_KEY_LIST",
            "FOREIGN_KEY_CHECK", "INTEGRITY_CHECK", "QUICK_CHECK", "COLLATION_LIST", "DATABASE_LIST", "FUNCTION_LIST",
            "MODULE_LIST", "PRAGMA_LIST", "COMPILE_OPTIONS"
        };

        private static readonly HashSet<string> _WritePragmas = new HashSet<string>(StringComparer.Ordinal)
        {
            "OPTIMIZE", "WAL_CHECKPOINT", "INCREMENTAL_VACUUM", "SHRINK_MEMORY"
        };

        private static readonly HashSet<string> _DestructiveFunctions = new HashSet<string>(StringComparer.Ordinal)
        {
            "PG_TERMINATE_BACKEND", "PG_CANCEL_BACKEND", "LO_UNLINK", "PG_DROP_REPLICATION_SLOT", "DBLINK_EXEC",
            "LOAD_EXTENSION", "XP_CMDSHELL", "SYS_EXEC", "SYS_EVAL", "PG_FILE_UNLINK", "PG_FILE_WRITE", "PG_PROMOTE"
        };

        private static readonly HashSet<string> _WriteFunctions = new HashSet<string>(StringComparer.Ordinal)
        {
            "NEXTVAL", "SETVAL", "SET_CONFIG", "PG_ADVISORY_LOCK", "PG_ADVISORY_XACT_LOCK", "PG_TRY_ADVISORY_LOCK",
            "PG_TRY_ADVISORY_XACT_LOCK", "PG_ADVISORY_LOCK_SHARED", "PG_RELOAD_CONF", "PG_ROTATE_LOGFILE", "PG_SWITCH_WAL",
            "PG_CREATE_RESTORE_POINT", "LO_IMPORT", "LO_EXPORT", "LO_CREATE", "LO_FROM_BYTEA", "LO_PUT", "PG_NOTIFY",
            "PG_CREATE_LOGICAL_REPLICATION_SLOT", "PG_CREATE_PHYSICAL_REPLICATION_SLOT", "DBLINK", "GET_LOCK",
            "RELEASE_LOCK", "RELEASE_ALL_LOCKS", "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "WRITEFILE",
            "QUERY_TO_XML", "QUERY_TO_XMLSCHEMA", "QUERY_TO_XML_AND_XMLSCHEMA", "PG_READ_FILE", "PG_READ_BINARY_FILE",
            "PG_LS_DIR", "LOAD_FILE"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Classify SQL text.
        /// </summary>
        /// <param name="sql">SQL text. Null or blank text is rejected.</param>
        /// <param name="engine">Dialect used to tokenize the text.</param>
        /// <param name="allowMultipleStatements">When false (default), text with more than one statement is rejected.
        /// When true, the result is the most severe statement.</param>
        /// <returns>Classification. Never null.</returns>
        public static StatementClassification Classify(string sql, DatabaseTypeEnum engine, bool allowMultipleStatements = false)
        {
            StatementClassification result = new StatementClassification();
            if (String.IsNullOrWhiteSpace(sql))
            {
                result.Effect = StatementEffectEnum.Destructive;
                result.Rejected = true;
                result.Reason = "empty statement";
                return result;
            }

            List<StatementVerdict> verdicts;
            try
            {
                verdicts = ClassifyText(sql, engine, 0);
            }
            catch (SqlParseException e)
            {
                result.Effect = StatementEffectEnum.Destructive;
                result.Reason = "unparseable SQL (" + e.Message + "); treated as destructive";
                result.StatementTypes.Add("UNKNOWN");
                return result;
            }

            if (verdicts.Count == 0)
            {
                result.Effect = StatementEffectEnum.Destructive;
                result.Rejected = true;
                result.Reason = "no statement found (only comments or separators)";
                return result;
            }

            result.Statements = verdicts;
            result.StatementCount = verdicts.Count;
            result.StatementTypes = verdicts.Select(v => v.Type).ToList();
            result.Parsed = verdicts.All(v => v.Recognized);

            StatementVerdict worst = verdicts[0];
            foreach (StatementVerdict v in verdicts)
            {
                if (v.Effect > worst.Effect) worst = v;
            }
            result.Effect = worst.Effect;

            if (verdicts.Count > 1 && !allowMultipleStatements)
            {
                result.Effect = StatementEffectEnum.Destructive;
                result.Rejected = true;
                result.Reason = "multiple statements (" + verdicts.Count + ") are not allowed on this resource; send one statement per call";
            }
            else if (verdicts.Count > 1)
            {
                result.Reason = "batch of " + verdicts.Count + " statements; most severe: " + worst.Reason;
            }
            else
            {
                result.Reason = worst.Reason;
            }
            return result;
        }

        /// <summary>
        /// Classify one statement that has already been tokenized.
        /// </summary>
        /// <param name="tokens">Tokens of a single statement, without a separator.</param>
        /// <param name="engine">Dialect.</param>
        /// <returns>Verdict. Never null.</returns>
        public static StatementVerdict ClassifyStatement(List<SqlToken> tokens, DatabaseTypeEnum engine)
        {
            ArgumentNullException.ThrowIfNull(tokens);
            return ClassifyStatement(tokens, engine, 0);
        }

        /// <summary>
        /// Reduce spelling variants of an operation keyword to one form, so EXECUTE and EXEC compare equal.
        /// </summary>
        /// <param name="keyword">Keyword in any case. Null is treated as empty.</param>
        /// <returns>Upper-case canonical keyword.</returns>
        public static string NormalizeOperation(string keyword)
        {
            string normalized = (keyword ?? String.Empty).Trim().ToUpperInvariant();
            if (normalized == "EXECUTE") return "EXEC";
            if (normalized == "DESC") return "DESCRIBE";
            if (normalized == "ANALYSE") return "ANALYZE";
            return normalized;
        }

        /// <summary>
        /// Split a token list into statements on top-level <c>;</c> separators, dropping empty statements.
        /// </summary>
        /// <param name="tokens">Tokens.</param>
        /// <returns>Statements.</returns>
        public static List<List<SqlToken>> SplitStatements(List<SqlToken> tokens)
        {
            ArgumentNullException.ThrowIfNull(tokens);
            List<List<SqlToken>> statements = new List<List<SqlToken>>();
            List<SqlToken> current = new List<SqlToken>();
            foreach (SqlToken token in tokens)
            {
                if (token.IsSymbol(';'))
                {
                    if (current.Count > 0) statements.Add(current);
                    current = new List<SqlToken>();
                    continue;
                }
                current.Add(token);
            }
            if (current.Count > 0) statements.Add(current);
            return statements;
        }

        #endregion

        #region Private-Methods

        private static List<StatementVerdict> ClassifyText(string sql, DatabaseTypeEnum engine, int depth)
        {
            List<SqlToken> tokens = SqlTokenizer.Tokenize(sql, engine);
            List<StatementVerdict> verdicts = new List<StatementVerdict>();
            foreach (List<SqlToken> statement in SplitStatements(tokens))
            {
                verdicts.Add(ClassifyStatement(statement, engine, depth));
            }
            return verdicts;
        }

        private static StatementVerdict ClassifyStatement(List<SqlToken> tokens, DatabaseTypeEnum engine, int depth)
        {
            if (depth > _MaxDepth) return StatementVerdict.Unrecognized("statement nesting too deep");

            int start = 0;
            while (start < tokens.Count && tokens[start].IsSymbol('(')) start++;
            if (start >= tokens.Count) return StatementVerdict.Unrecognized("statement has no keyword");

            SqlToken first = tokens[start];
            if (first.Kind != SqlTokenKindEnum.Word) return StatementVerdict.Unrecognized("statement does not start with a keyword");

            string keyword = first.Text;
            StatementVerdict verdict;
            bool scan = true;

            if (keyword == "EXPLAIN" || keyword == "DESCRIBE" || keyword == "DESC")
            {
                verdict = ClassifyExplain(tokens, start, engine, depth, out scan);
            }
            else if (keyword == "WITH")
            {
                verdict = ClassifyWith(tokens, start, engine, depth);
            }
            else if (keyword == "PRAGMA")
            {
                verdict = ClassifyPragma(tokens, start);
            }
            else if (keyword == "SELECT")
            {
                verdict = ClassifySelect(tokens, start);
            }
            else if (keyword == "SHOW" || keyword == "HELP")
            {
                verdict = new StatementVerdict(StatementEffectEnum.Read, keyword, "statement type " + keyword);
                scan = false;
            }
            else if (_ReadStatements.Contains(keyword))
            {
                verdict = ClassifySelect(tokens, start);
            }
            else if (keyword == "WAITFOR" && start + 1 < tokens.Count && (tokens[start + 1].IsWord("DELAY") || tokens[start + 1].IsWord("TIME")))
            {
                verdict = new StatementVerdict(StatementEffectEnum.Read, "WAITFOR", "statement type WAITFOR DELAY");
            }
            else if (_DestructiveStatements.Contains(keyword))
            {
                verdict = new StatementVerdict(StatementEffectEnum.Destructive, keyword, "statement type " + keyword);
            }
            else if (_WriteStatements.Contains(keyword))
            {
                verdict = ClassifyWrite(tokens, start, keyword, engine, depth);
            }
            else
            {
                return StatementVerdict.Unrecognized("unrecognized statement type " + keyword + "; treated as destructive");
            }

            if (!verdict.Recognized) return verdict;

            // The statement's own keyword comes first; WITH is governed by the statement it introduces.
            if (keyword != "WITH")
            {
                List<string> embedded = new List<string>(verdict.Operations);
                verdict.Operations.Clear();
                verdict.Require(NormalizeOperation(keyword)).Require(embedded);
            }

            if (!scan) return verdict;

            // PostgreSQL, MySQL, and SQLite need a separator between statements, so only T-SQL and procedural bodies can
            // hide a second one. WITH scans its own main statement.
            if (keyword != "WITH" && (engine == DatabaseTypeEnum.SqlServer || _ProceduralStatements.Contains(keyword)))
                verdict = Merge(verdict, ScanHiddenStatements(tokens, start, engine, depth, verdict.Effect == StatementEffectEnum.Read));
            if (!verdict.Recognized) return verdict;
            verdict = Merge(verdict, ScanNestedDml(tokens, start));
            verdict = Merge(verdict, ScanFunctions(tokens, start));
            return verdict;
        }

        private static StatementVerdict ClassifySelect(List<SqlToken> tokens, int start)
        {
            for (int i = start + 1; i < tokens.Count; i++)
            {
                SqlToken t = tokens[i];
                if (t.IsWord("INTO") && !tokens[i - 1].IsWord("INSERT") && !tokens[i - 1].IsWord("MERGE"))
                    return new StatementVerdict(StatementEffectEnum.Write, "SELECT INTO", "SELECT ... INTO writes a table, variable, or file").Require("CREATE");
                if (t.IsWord("FOR") && i + 1 < tokens.Count)
                {
                    SqlToken n = tokens[i + 1];
                    if (n.IsWord("UPDATE") || n.IsWord("SHARE") || n.IsWord("NO") || n.IsWord("KEY"))
                        return new StatementVerdict(StatementEffectEnum.Write, "SELECT FOR UPDATE", "SELECT ... FOR " + n.Text + " takes row locks").Require("UPDATE");
                }
                if (t.IsWord("LOCK") && i + 1 < tokens.Count && tokens[i + 1].IsWord("IN"))
                    return new StatementVerdict(StatementEffectEnum.Write, "SELECT FOR UPDATE", "SELECT ... LOCK IN SHARE MODE takes row locks").Require("UPDATE");
            }
            return new StatementVerdict(StatementEffectEnum.Read, tokens[start].Text, "statement type " + tokens[start].Text);
        }

        private static StatementVerdict ClassifyWrite(List<SqlToken> tokens, int start, string keyword, DatabaseTypeEnum engine, int depth)
        {
            StatementVerdict verdict = new StatementVerdict(StatementEffectEnum.Write, keyword, "statement type " + keyword);

            if (keyword == "MERGE" && tokens.Skip(start + 1).Any(t => t.IsWord("DELETE")))
                return new StatementVerdict(StatementEffectEnum.Destructive, "MERGE", "MERGE with a DELETE action").Require("DELETE");

            if (keyword == "EXEC" || keyword == "EXECUTE" || keyword == "DO" || keyword == "PREPARE" || tokens.Any(t => t.IsWord("SP_EXECUTESQL")))
            {
                foreach (SqlToken literal in tokens.Where(t => t.Kind == SqlTokenKindEnum.String))
                {
                    StatementVerdict inner = ClassifyLiteral(literal.Value, engine, depth);
                    if (inner == null) continue;
                    if (inner.Effect > verdict.Effect)
                        verdict = new StatementVerdict(inner.Effect, keyword, "dynamic SQL in " + keyword + ": " + inner.Reason).Require(verdict.Operations);
                    verdict.Require(Embedded(inner));
                }
            }
            return verdict;
        }

        private static StatementVerdict ClassifyLiteral(string content, DatabaseTypeEnum engine, int depth)
        {
            if (String.IsNullOrWhiteSpace(content)) return null;
            try
            {
                List<StatementVerdict> verdicts = ClassifyText(content, engine, depth + 1);
                List<StatementVerdict> recognized = verdicts.Where(v => v.Recognized).ToList();
                if (recognized.Count == 0) return null;
                StatementVerdict worst = recognized.OrderByDescending(v => v.Effect).First();
                foreach (StatementVerdict verdict in recognized) worst.Require(verdict.Operations);
                return worst;
            }
            catch (SqlParseException)
            {
                return null;
            }
        }

        private static StatementVerdict ClassifyExplain(List<SqlToken> tokens, int start, DatabaseTypeEnum engine, int depth, out bool scan)
        {
            scan = false;
            bool analyze = false;
            int i = start + 1;
            while (i < tokens.Count)
            {
                SqlToken t = tokens[i];
                if (t.IsSymbol('('))
                {
                    SqlToken inside = i + 1 < tokens.Count ? tokens[i + 1] : t;
                    if (inside.IsSymbol('(') || (inside.Kind == SqlTokenKindEnum.Word && _InnerStatementStarts.Contains(inside.Text))) break;
                    int close = MatchParen(tokens, i);
                    if (close < 0) return StatementVerdict.Unrecognized("unbalanced parentheses in EXPLAIN options");
                    for (int j = i + 1; j < close; j++)
                    {
                        if (tokens[j].IsWord("ANALYZE") || tokens[j].IsWord("ANALYSE")) analyze = true;
                    }
                    i = close + 1;
                    if (i < tokens.Count && !tokens[i].IsSymbol('(')) continue;
                    break;
                }
                if (t.IsWord("ANALYZE") || t.IsWord("ANALYSE"))
                {
                    analyze = true;
                    i++;
                    continue;
                }
                if (t.Kind == SqlTokenKindEnum.Word && _ExplainOptionWords.Contains(t.Text))
                {
                    i++;
                    continue;
                }
                if (t.IsWord("FORMAT"))
                {
                    i++;
                    if (i < tokens.Count && tokens[i].IsSymbol('=')) i++;
                    i++;
                    continue;
                }
                if (t.IsWord("FOR")) return new StatementVerdict(StatementEffectEnum.Read, "EXPLAIN", "EXPLAIN FOR CONNECTION reads a plan");
                break;
            }

            if (i >= tokens.Count) return new StatementVerdict(StatementEffectEnum.Read, "DESCRIBE", "statement type DESCRIBE");

            SqlToken next = tokens[i];
            bool isStatement = next.IsSymbol('(') || (next.Kind == SqlTokenKindEnum.Word && _InnerStatementStarts.Contains(next.Text));
            if (!isStatement) return new StatementVerdict(StatementEffectEnum.Read, "DESCRIBE", "statement type DESCRIBE");

            StatementVerdict inner = ClassifyStatement(tokens.GetRange(i, tokens.Count - i), engine, depth + 1);
            if (!inner.Recognized) return inner;
            if (analyze)
            {
                StatementVerdict v = new StatementVerdict(inner.Effect, "EXPLAIN ANALYZE " + inner.Type, "EXPLAIN ANALYZE executes the statement (" + inner.Reason + ")");
                return v.Require(Embedded(inner));
            }
            return new StatementVerdict(StatementEffectEnum.Read, "EXPLAIN", "EXPLAIN without ANALYZE does not execute the statement");
        }

        private static StatementVerdict ClassifyWith(List<SqlToken> tokens, int start, DatabaseTypeEnum engine, int depth)
        {
            int i = start + 1;
            if (i < tokens.Count && tokens[i].IsWord("RECURSIVE")) i++;

            StatementVerdict worst = new StatementVerdict(StatementEffectEnum.Read, "SELECT", "statement type SELECT");
            bool sawCte = false;
            while (true)
            {
                if (i >= tokens.Count) return StatementVerdict.Unrecognized("incomplete WITH clause");
                SqlToken name = tokens[i];
                if (name.Kind != SqlTokenKindEnum.Word && name.Kind != SqlTokenKindEnum.QuotedIdentifier) return StatementVerdict.Unrecognized("unparseable WITH clause");
                i++;
                if (i < tokens.Count && tokens[i].IsSymbol('('))
                {
                    int close = MatchParen(tokens, i);
                    if (close < 0) return StatementVerdict.Unrecognized("unbalanced parentheses in WITH clause");
                    i = close + 1;
                }
                if (i >= tokens.Count || !tokens[i].IsWord("AS")) return StatementVerdict.Unrecognized("unparseable WITH clause (expected AS)");
                i++;
                if (i < tokens.Count && tokens[i].IsWord("NOT")) i++;
                if (i < tokens.Count && tokens[i].IsWord("MATERIALIZED")) i++;
                if (i >= tokens.Count || !tokens[i].IsSymbol('(')) return StatementVerdict.Unrecognized("unparseable WITH clause (expected a parenthesized query)");
                int bodyClose = MatchParen(tokens, i);
                if (bodyClose < 0) return StatementVerdict.Unrecognized("unbalanced parentheses in WITH clause");

                List<SqlToken> body = tokens.GetRange(i + 1, bodyClose - i - 1);
                StatementVerdict bodyVerdict = ClassifyStatement(body, engine, depth + 1);
                if (!bodyVerdict.Recognized) return bodyVerdict;
                if (bodyVerdict.Effect > worst.Effect)
                    worst = new StatementVerdict(bodyVerdict.Effect, bodyVerdict.Type, "CTE contains " + bodyVerdict.Reason).Require(worst.Operations);
                worst.Require(Embedded(bodyVerdict));
                sawCte = true;
                i = bodyClose + 1;

                if (i < tokens.Count && (tokens[i].IsWord("SEARCH") || tokens[i].IsWord("CYCLE")))
                {
                    int level = 0;
                    while (i < tokens.Count)
                    {
                        if (tokens[i].IsSymbol('(')) level++;
                        else if (tokens[i].IsSymbol(')')) level--;
                        else if (level == 0 && (tokens[i].IsSymbol(',') || (tokens[i].Kind == SqlTokenKindEnum.Word && _WithMainStarts.Contains(tokens[i].Text)))) break;
                        i++;
                    }
                }

                if (i < tokens.Count && tokens[i].IsSymbol(','))
                {
                    i++;
                    continue;
                }
                break;
            }

            if (!sawCte || i >= tokens.Count) return StatementVerdict.Unrecognized("WITH clause without a main statement");
            StatementVerdict main = ClassifyStatement(tokens.GetRange(i, tokens.Count - i), engine, depth + 1);
            if (!main.Recognized) return main;
            StatementVerdict result = worst.Effect > main.Effect
                ? new StatementVerdict(worst.Effect, worst.Type, worst.Reason)
                : new StatementVerdict(main.Effect, main.Type, "WITH ... " + main.Reason);
            return result.Require(main.Operations).Require(worst.Operations);
        }

        private static StatementVerdict ClassifyPragma(List<SqlToken> tokens, int start)
        {
            int i = start + 1;
            if (i >= tokens.Count || tokens[i].Kind != SqlTokenKindEnum.Word) return StatementVerdict.Unrecognized("PRAGMA without a name");
            string name = tokens[i].Text;
            i++;
            if (i + 1 < tokens.Count && tokens[i].IsSymbol('.') && tokens[i + 1].Kind == SqlTokenKindEnum.Word)
            {
                name = tokens[i + 1].Text;
                i += 2;
            }

            if (tokens.Skip(i).Any(t => t.IsSymbol('='))) return new StatementVerdict(StatementEffectEnum.Write, "PRAGMA", "PRAGMA " + name.ToLowerInvariant() + " assignment");
            if (_WritePragmas.Contains(name)) return new StatementVerdict(StatementEffectEnum.Write, "PRAGMA", "PRAGMA " + name.ToLowerInvariant() + " modifies the database");
            bool hasArgument = i < tokens.Count && tokens[i].IsSymbol('(');
            if (hasArgument && !_ReadPragmasWithArguments.Contains(name)) return new StatementVerdict(StatementEffectEnum.Write, "PRAGMA", "PRAGMA " + name.ToLowerInvariant() + "(value) sets a value");
            return new StatementVerdict(StatementEffectEnum.Read, "PRAGMA", "PRAGMA " + name.ToLowerInvariant() + " reads a value");
        }

        private static StatementVerdict ScanHiddenStatements(List<SqlToken> tokens, int start, DatabaseTypeEnum engine, int depth, bool afterRead)
        {
            HashSet<string> words = afterRead ? _HiddenWriteWords : _HiddenAfterWriteWords;
            string primary = tokens[start].Text;
            int level = 0;
            for (int i = start + 1; i < tokens.Count; i++)
            {
                SqlToken t = tokens[i];
                if (t.IsSymbol('('))
                {
                    level++;
                    continue;
                }
                if (t.IsSymbol(')'))
                {
                    level--;
                    continue;
                }
                if (level > 0 || t.Kind != SqlTokenKindEnum.Word) continue;

                if (!afterRead && t.Text == "SELECT")
                {
                    // INSERT ... SELECT is one statement, but a SELECT that also writes INTO a table is not.
                    StatementVerdict select = ClassifySelect(tokens.GetRange(i, tokens.Count - i), 0);
                    if (select.Effect == StatementEffectEnum.Read) continue;
                    return select.Require(Embedded(ScanHiddenStatements(tokens, i, engine, depth, true)));
                }

                if (!words.Contains(t.Text)) continue;
                if (IsClause(tokens, i, primary)) continue;

                StatementVerdict hidden = ClassifyStatement(tokens.GetRange(i, tokens.Count - i), engine, depth + 1);
                if (!hidden.Recognized) return hidden;
                if (hidden.Effect == StatementEffectEnum.Read) continue;
                return new StatementVerdict(hidden.Effect, hidden.Type, "contains a second statement without a separator (" + hidden.Reason + ")").Require(hidden.Operations);
            }
            return null;
        }

        private static bool IsClause(List<SqlToken> tokens, int index, string primary)
        {
            SqlToken t = tokens[index];
            SqlToken previous = tokens[index - 1];
            SqlToken next = index + 1 < tokens.Count ? tokens[index + 1] : null;
            string previousText = previous.Kind == SqlTokenKindEnum.Word || previous.Kind == SqlTokenKindEnum.Symbol ? previous.Text : String.Empty;
            if (_BenignPredecessors.Contains(previousText)) return true;

            bool isDdl = primary == "CREATE" || primary == "ALTER";
            if (isDdl && previousText == "AFTER") return true;
            if (isDdl && previousText == "WITH" && (t.Text == "EXEC" || t.Text == "EXECUTE")) return true;
            if (primary == "ALTER" && (t.Text == "DROP" || t.Text == "ALTER" || t.Text == "CREATE"))
                return next == null || next.Kind != SqlTokenKindEnum.Word || !_DdlObjects.Contains(next.Text);

            if ((t.Text == "ENABLE" || t.Text == "DISABLE") && (next == null || !next.IsWord("TRIGGER"))) return true;
            bool callsFunction = next != null && next.IsSymbol('(');
            return callsFunction && t.Text != "EXEC" && t.Text != "EXECUTE" && t.Text != "IF" && t.Text != "WHILE" && t.Text != "PRINT" && t.Text != "RAISERROR";
        }

        private static StatementVerdict ScanNestedDml(List<SqlToken> tokens, int start)
        {
            StatementVerdict found = null;
            for (int i = start; i + 1 < tokens.Count; i++)
            {
                if (!tokens[i].IsSymbol('(')) continue;
                SqlToken next = tokens[i + 1];
                if (next.Kind != SqlTokenKindEnum.Word || !_NestedDmlWords.Contains(next.Text)) continue;
                if (i + 2 < tokens.Count && tokens[i + 2].IsSymbol('(')) continue;
                StatementEffectEnum effect = _DestructiveStatements.Contains(next.Text) ? StatementEffectEnum.Destructive : StatementEffectEnum.Write;
                StatementVerdict nested = new StatementVerdict(effect, next.Text, "nested data-modifying statement " + next.Text).Require(next.Text);
                found = found == null ? nested : Merge(found, nested);
            }
            return found;
        }

        private static StatementVerdict ScanFunctions(List<SqlToken> tokens, int start)
        {
            StatementVerdict found = null;
            for (int i = start; i < tokens.Count; i++)
            {
                SqlToken t = tokens[i];
                if (t.Kind != SqlTokenKindEnum.Word && t.Kind != SqlTokenKindEnum.QuotedIdentifier) continue;
                string name = t.Kind == SqlTokenKindEnum.Word ? t.Text : t.Value.ToUpperInvariant();

                StatementVerdict call = null;
                if (name == "NEXT" && i + 2 < tokens.Count && tokens[i + 1].IsWord("VALUE") && tokens[i + 2].IsWord("FOR"))
                {
                    call = new StatementVerdict(StatementEffectEnum.Write, "CALL NEXT VALUE FOR", "NEXT VALUE FOR advances a sequence").Require("CALL");
                }
                else if (name == "XP_CMDSHELL" || (i + 1 < tokens.Count && tokens[i + 1].IsSymbol('(')))
                {
                    if (_DestructiveFunctions.Contains(name))
                        call = new StatementVerdict(StatementEffectEnum.Destructive, "CALL " + name, "calls " + name.ToLowerInvariant() + "()").Require("EXEC");
                    else if (_WriteFunctions.Contains(name))
                        call = new StatementVerdict(StatementEffectEnum.Write, "CALL " + name, "calls side-effecting function " + name.ToLowerInvariant() + "()").Require("CALL");
                }

                if (call != null) found = found == null ? call : Merge(found, call);
            }
            return found;
        }

        private static IEnumerable<string> Embedded(StatementVerdict verdict)
        {
            if (verdict == null) return Enumerable.Empty<string>();
            return verdict.Operations.Where(operation => _EmbeddedOperations.Contains(operation));
        }

        private static StatementVerdict Merge(StatementVerdict current, StatementVerdict candidate)
        {
            if (candidate == null) return current;
            StatementVerdict worse = candidate.Effect > current.Effect || !candidate.Recognized ? candidate : current;
            StatementVerdict result = new StatementVerdict(worse.Effect, worse.Type, worse.Reason);
            result.Recognized = current.Recognized && candidate.Recognized;
            return result.Require(current.Operations).Require(candidate.Operations);
        }

        private static int MatchParen(List<SqlToken> tokens, int open)
        {
            int level = 0;
            for (int i = open; i < tokens.Count; i++)
            {
                if (tokens[i].IsSymbol('(')) level++;
                else if (tokens[i].IsSymbol(')'))
                {
                    level--;
                    if (level == 0) return i;
                }
            }
            return -1;
        }

        #endregion
    }
}
