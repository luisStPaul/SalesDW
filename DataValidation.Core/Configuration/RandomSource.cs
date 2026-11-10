namespace DataValidation.Core.Configuration
{

    /// <summary>
    /// One switch (Run.RandomMode) for every random value, in C# and in SQL.
    ///
    ///   Deterministic: value = hash(seed | salt | row key)
    ///                  -> same seed + same data = identical results on every run.
    ///   Random:        value = NEWID()-based
    ///                  -> different on every run.
    ///
    /// keyExpression: SQL expression identifying the row, written by YOUR code,
    ///                e.g. "b.OrderID" or "CONCAT(b.OrderID, '-', b.ProductID)".
    /// salt:          a different label per use ("CreatedAt", "ModifiedAt",
    ///                "Orders.MissingRows"...) so two uses on the same row get
    ///                independent numbers.
    /// </summary>
    public sealed class RandomSource
    {
        private const string PositiveMask = "CAST(0x7FFFFFFFFFFFFFFF AS BIGINT)";   // clears the sign bit

        private readonly RunSettings _run;

        public RandomSource(RunSettings run) => _run = run;

        public bool IsDeterministic => _run.RandomMode == RandomMode.Deterministic;

        // ------------------------------------------------------------------
        // C# side
        // ------------------------------------------------------------------
        public Random CreateRandom(string salt = "") =>
            IsDeterministic
                ? new Random(HashCode(_run.Seed, salt))
                : new Random();

        // ------------------------------------------------------------------
        // SQL side
        // ------------------------------------------------------------------

        /// <summary>Non-negative BIGINT, one value per row.</summary>
        public string Bigint(string keyExpression, string salt)
        {
            if (!IsDeterministic)
                return $"(CAST(SUBSTRING(CAST(NEWID() AS VARBINARY(16)), 1, 8) AS BIGINT) & {PositiveMask})";

            var prefix = $"{_run.Seed}|{Escape(salt)}|";
            return $"(CAST(SUBSTRING(HASHBYTES('SHA2_256', CONCAT(N'{prefix}', {keyExpression})), 1, 8) AS BIGINT) & {PositiveMask})";
        }

        /// <summary>Integer between min and max (inclusive).</summary>
        public string IntBetween(string keyExpression, string salt, long min, long max)
        {
            if (min > max) throw new ArgumentException($"min ({min}) > max ({max})");
            var span = max - min + 1;
            return $"({min} + {Bigint(keyExpression, salt)} % {span})";
        }

        /// <summary>FLOAT in [0, 1). Compare with a percentage, e.g. "&lt; 0.85".</summary>
        public string Fraction(string keyExpression, string salt) =>
            $"(CAST({Bigint(keyExpression, salt)} % 1000000 AS FLOAT) / 1000000.0)";

        /// <summary>
        /// Expression for ORDER BY when picking rows: SELECT TOP (@n) ... ORDER BY {this}, key.
        /// Deterministic mode always picks the same rows; Random mode picks different ones.
        /// </summary>
        public string OrderBy(string keyExpression, string salt) => Bigint(keyExpression, salt);

        // ------------------------------------------------------------------
        private static string Escape(string s) => s.Replace("'", "''");

        // Stable across runs and machines (string.GetHashCode() is NOT - it's randomized per process)
        private static int HashCode(int seed, string salt)
        {
            unchecked
            {
                int h = seed;
                foreach (var ch in salt) h = h * 31 + ch;
                return h;
            }
        }
    }

}
