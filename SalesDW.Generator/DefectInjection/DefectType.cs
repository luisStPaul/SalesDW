namespace SalesDW.Generator.DefectInjection
{
    public enum DefectType
    {
        MissingRows,
        DuplicateRows,
        ExtraRows,
        NumericDrift,
        Rounding,
        Truncation,
        StringFormat,
        DateShift,
        ColumnSwap,
        UnexpectedNull,
        DefaultSubstitution,
        OrphanedChild,
        WrongLookup,
        RuleViolation
    }
}
