namespace CadToCode.Models.Constants;

public static class OperationKeys
{
    public const string PartsList = "parts-list";
    public const string Measure = "measure";
    public const string WeightCog = "weight-cog";
    public const string ScaleUnit = "scale-unit";
    public const string TitleBlock = "title-block";
    public const string DimensionsNotes = "dimensions-notes";
    public const string GeneralArrangement = "general-arrangement";
    public const string ManufacturingDrawings = "manufacturing-drawings";

    public static readonly string[] All =
    {
        PartsList,
        Measure,
        WeightCog,
        ScaleUnit,
        TitleBlock,
        DimensionsNotes,
        GeneralArrangement,
        ManufacturingDrawings
    };

    public static bool IsKnown(string? key) =>
        key is not null && Array.IndexOf(All, key) >= 0;
}

public static class OperationParameterKeys
{
    public const string ThicknessMm = "thickness-mm";
    public const string Material = "material";
    public const string Sheet = "sheet";
    public const string TargetUnit = "target-unit";
    public const string TargetScale = "target-scale";
    public const string KnownDimension1Mm = "known-dimension-1-mm";
    public const string KnownDimension2Mm = "known-dimension-2-mm";
    public const string PartNumber = "part-number";
    public const string Revision = "revision";
    public const string Title = "title";
    public const string Notes = "notes";
}

public static class SheetSizes
{
    public const string A3 = "A3";
    public const string A2 = "A2";
    public const string A1 = "A1";

    public static readonly string[] All = { A3, A2, A1 };
}
