namespace DataValidation.Core.Utilities
{
    public static class UtilityHelpers
    {
        // Random.Shared is thread-safe and built into .NET 6+
        public static void Shuffle<T>(this IList<T> list, int seed)
        {
            int n = list.Count;
            var rng = new Random(seed);

            for (int i = n - 1; i > 0; i--)
            {
                // Pick a random index from 0 to i (inclusive)
                // Note: Random.Next(maxValue) is exclusive of maxValue, so we pass i + 1
                int j = rng.Next(i + 1);

                // Swap the elements using C# tuple deconstruction
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        public static void Shuffle<T>(this IList<T> list, Random rng)
        {
            int n = list.Count;

            for (int i = n - 1; i > 0; i--)
            {
                // Pick a random index from 0 to i (inclusive)
                // Note: Random.Next(maxValue) is exclusive of maxValue, so we pass i + 1
                int j = rng.Next(i + 1);

                // Swap the elements using C# tuple deconstruction
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        public static bool ListsEqual<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, Func<T, T, bool> equals)
        {
            if (expected.Count != actual.Count) return false;

            var unmatched = actual.ToList();
            foreach (var item in expected)
            {
                int index = unmatched.FindIndex(a => equals(item, a));
                if (index < 0) return false;
                unmatched.RemoveAt(index);   // each actual item can match only once
            }
            return true;
        }
    }
}
