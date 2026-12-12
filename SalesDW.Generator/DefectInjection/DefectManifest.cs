using DataValidation.Core.Configuration;
using System.Text.Json.Serialization;

namespace SalesDW.Generator.DefectInjection
{
    public class DefectManifest
    {
        private int _nextId;

        public DefectManifest(int seed = 0)
        {
            Seed = seed;
            _nextId = 0;
            GeneratedAtUtc = DateTime.UtcNow;
        }

        private readonly List<DefectManifestEntry> _defectList = new();

        public int Seed { get; set; }

        public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;

        public IReadOnlyList<DefectManifestEntry> DefectList => _defectList;

        public void Add(DefectManifestEntry entry)
        {
            entry.DefectID = Interlocked.Increment(ref _nextId) - 1;
            _defectList.Add(entry);
        }

        public void AddManifest(DefectManifest defectManifest)
        {
            foreach (var entry in defectManifest.DefectList)
            {
                Add(entry);
            }
        }

        public int DefectCount(DefectType defectType)
        {
            return DefectList.Count(e => e.Type == defectType);
        }
    }

    public class DefectManifestEntry
    {
        [JsonInclude] // Required if you want System.Text.Json to serialize a private property
        public int DefectID { get; internal set; } = -1;   // -1 = not yet assigned

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public DefectType Type { get; set; }

        public CompositeKey Key { get; set; } = default!;

        public string? AffectedColumn { get; set; }

        public string? OriginalValue { get; set; }

        public string? CorruptedValue { get; set; }

        public DefectManifestEntry() { }

        public DefectManifestEntry(DefectType type, CompositeKey key)
        {
            Type = type;
            Key = key;
        }
    }
}
