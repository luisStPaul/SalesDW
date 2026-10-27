namespace DataValidation.Core.Data
{
    public sealed class FetchResult<TKey, T> where TKey : notnull
    {
        public Dictionary<TKey, T> Rows { get; } = new();
        public List<T> Duplicates { get; } = new();   // rows whose key was already seen
    }
}
