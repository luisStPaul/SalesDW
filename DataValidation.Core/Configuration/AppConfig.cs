using Microsoft.Extensions.Configuration;
using System.Collections.Concurrent;

namespace DataValidation.Core.Configuration
{
    /// <summary>Section names - use these instead of typing strings.</summary>
    public static class Sections
    {
        public const string Run = "Run";
        public const string Connections = "Connections";
        public const string Baseline = "Baseline";
        public const string Timestamps = "Timestamps";
        public const string Tables = "Tables";
        public const string Comparison = "Comparison";
        public const string IncrementalLoad = "IncrementalLoad";
        public const string Reporting = "Reporting";
    }

    public static class AppConfig
    {
        private static IConfigurationRoot? _config;
        private static ValidationSettings? _all;
        private static readonly ConcurrentDictionary<string, object> _cache = new();

        /// <summary>
        /// Call ONCE at startup. Loads the file, binds everything and runs the full
        /// validation, so a bad config fails here - not halfway through a run.
        /// </summary>
        public static void Initialize(string? environment = null)
        {
            _config = SettingsLoader.BuildConfiguration(environment);
            _all = SettingsLoader.Bind(_config);   // throws with a list of every error
            _cache.Clear();
        }

        /// <summary>All settings as one object.</summary>
        public static ValidationSettings All => _all ?? throw NotInitialized();

        /// <summary>
        /// One section as its settings class, e.g.
        ///   AppConfig.Get&lt;ConnectionSettings&gt;(Sections.Connections)
        /// </summary>
        public static T Get<T>(string sectionName) where T : class, new()
        {
            var config = _config ?? throw NotInitialized();

            return (T)_cache.GetOrAdd($"{sectionName}|{typeof(T).FullName}", _ =>
            {
                var section = config.GetSection($"{SettingsLoader.RootSection}:{sectionName}");

                if (!section.Exists())
                {
                    var available = config.GetSection(SettingsLoader.RootSection)
                                          .GetChildren().Select(c => c.Key);
                    throw new KeyNotFoundException(
                        $"Section '{sectionName}' not found. Available sections: {string.Join(", ", available)}");
                }

                return section.Get<T>(o => o.ErrorOnUnknownConfiguration = true) ?? new T();
            });
        }

        private static InvalidOperationException NotInitialized() =>
            new("AppConfig.Initialize() must be called before reading settings.");
    }
}
