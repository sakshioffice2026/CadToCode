namespace CadToCode.Models.Enums;

public enum TargetFormat
{
    DxfR12 = 1,
    DxfR2000 = 2,
    DxfR2007 = 3,
    DxfR2010 = 4,
    DxfR2018 = 5,
    Dwg = 6,
    Pdf = 7,
    Svg = 8,
    Png = 9,
    EntitiesCsv = 10
}

public static class TargetFormatExtensions
{
    public static string Extension(this TargetFormat format) => format switch
    {
        TargetFormat.DxfR12 or TargetFormat.DxfR2000 or TargetFormat.DxfR2007
            or TargetFormat.DxfR2010 or TargetFormat.DxfR2018 => ".dxf",
        TargetFormat.Dwg => ".dwg",
        TargetFormat.Pdf => ".pdf",
        TargetFormat.Svg => ".svg",
        TargetFormat.Png => ".png",
        TargetFormat.EntitiesCsv => ".csv",
        _ => string.Empty
    };

    public static string Label(this TargetFormat format) => format switch
    {
        TargetFormat.DxfR12 => "DXF (R12)",
        TargetFormat.DxfR2000 => "DXF (R2000)",
        TargetFormat.DxfR2007 => "DXF (R2007)",
        TargetFormat.DxfR2010 => "DXF (R2010)",
        TargetFormat.DxfR2018 => "DXF (R2018)",
        TargetFormat.Dwg => "DWG",
        TargetFormat.Pdf => "PDF print file",
        TargetFormat.Svg => "SVG",
        TargetFormat.Png => "PNG image",
        TargetFormat.EntitiesCsv => "Entities table (CSV)",
        _ => format.ToString()
    };

    public static bool IsDxf(this TargetFormat format) => format.Extension() == ".dxf";
}
