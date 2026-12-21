namespace Tablix.Core.Sql
{
    using System;
    using System.Collections.Generic;
    using Tablix.Core.Enums;

    /// <summary>
    /// Classification of a single statement, produced inside <see cref="StatementClassifier"/>. Not thread-safe for
    /// mutation.
    /// </summary>
    public class StatementVerdict
    {
        #region Public-Members

        /// <summary>
        /// Effect.
        /// </summary>
        public StatementEffectEnum Effect { get; set; } = StatementEffectEnum.Destructive;

        /// <summary>
        /// Statement type label (for example <c>SELECT</c>).
        /// </summary>
        public string Type { get; set; } = "UNKNOWN";

        /// <summary>
        /// Reason.
        /// </summary>
        public string Reason { get; set; } = String.Empty;

        /// <summary>
        /// Whether the statement was recognized. Unrecognized statements are Destructive.
        /// </summary>
        public bool Recognized { get; set; } = true;

        /// <summary>
        /// Upper-case operations the statement performs, each of which must be permitted for it to run: its own keyword
        /// first, then every write found inside it (for example <c>SELECT</c>, <c>DELETE</c> for a CTE that deletes).
        /// Never null.
        /// </summary>
        public List<string> Operations { get; } = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="effect">Effect.</param>
        /// <param name="type">Statement type label.</param>
        /// <param name="reason">Reason.</param>
        public StatementVerdict(StatementEffectEnum effect, string type, string reason)
        {
            Effect = effect;
            Type = type ?? "UNKNOWN";
            Reason = reason ?? String.Empty;
        }

        /// <summary>
        /// Build an unrecognized (Destructive) verdict.
        /// </summary>
        /// <param name="reason">Reason.</param>
        /// <returns>Verdict.</returns>
        public static StatementVerdict Unrecognized(string reason)
        {
            StatementVerdict v = new StatementVerdict(StatementEffectEnum.Destructive, "UNKNOWN", reason);
            v.Recognized = false;
            return v;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a required operation, ignoring duplicates.
        /// </summary>
        /// <param name="operation">Upper-case operation keyword.</param>
        /// <returns>This verdict.</returns>
        public StatementVerdict Require(string operation)
        {
            if (!String.IsNullOrEmpty(operation) && !Operations.Contains(operation)) Operations.Add(operation);
            return this;
        }

        /// <summary>
        /// Add several required operations, ignoring duplicates.
        /// </summary>
        /// <param name="operations">Upper-case operation keywords.</param>
        /// <returns>This verdict.</returns>
        public StatementVerdict Require(IEnumerable<string> operations)
        {
            if (operations == null) return this;
            foreach (string operation in operations) Require(operation);
            return this;
        }

        #endregion
    }
}
