using DataValidation.Core.Configuration;

namespace SalesDW.Generator.DefectInjection
{
    public class DefectManifest
    {
        public int Seed { get; set; }

        public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;

        public List<DefectSpec> DefectSpecs { get; set; } = new();

        public void Add(DefectSpec entry) => DefectSpecs.Add(entry);
    }

    public sealed class DefectSpec
    {
        public DefectManifestEntry defectManifestEntry { get; set; } = default!;

        public int Count { get; set; }
    }

    public class DefectManifestEntry
    {
        public DefectType Type { get; set; }
        public CompositeKey Key { get; set; } = default!;
        public string? AffectedColumn { get; set; }
        public string? OriginalValue { get; set; }
        public string? CorruptedValue { get; set; }

        public DefectManifestEntry(DefectType type, CompositeKey key)
        {
            Type = type;
            Key = key;
        }

        public DefectManifestEntry()
        { }
    }
}
