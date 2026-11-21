using DataValidation.Core.Configuration;

namespace SalesDW.Generator.DefectInjection
{
    public sealed class TableDefects
    {
        public List<CompositeKey> Key { get; init; } = new();

        public List<DefectSpec> Defects { get; init; } = new();
    }
}
