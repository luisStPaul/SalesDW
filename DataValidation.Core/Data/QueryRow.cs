using System.Globalization;

namespace DataValidation.Core.Data
{
    /// <summary>One result row: column name -> value (DBNull already turned into null).</summary>
    public sealed class QueryRow
    {
        private readonly Dictionary<string, object?> _values;
        internal QueryRow(Dictionary<string, object?> values) => _values = values;

        public IReadOnlyCollection<string> Columns => _values.Keys;

        public object? this[string column] =>
            _values.TryGetValue(column, out var v)
                ? v
                : throw new KeyNotFoundException(
                      $"Column '{column}' not in result. Columns: {string.Join(", ", _values.Keys)}");

        /// <summary>Typed read with conversion: Get&lt;int&gt;("TargetRows"), Get&lt;decimal?&gt;("Amount").</summary>
        public T? Get<T>(string column)
        {
            var value = this[column];
            if (value is null) return default;
            if (value is T typed) return typed;
            var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            return (T)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        public override string ToString() =>
            string.Join(" | ", _values.Select(kv => $"{kv.Key}={kv.Value ?? "NULL"}"));
    }
}
