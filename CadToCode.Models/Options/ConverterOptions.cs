namespace CadToCode.Models.Options;

public class ConverterOptions
{
    public const string SectionName = "ConverterOptions";

    public string DwgConverterPath { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 120;

    public bool IsDwgConfigured =>
        !string.IsNullOrWhiteSpace(DwgConverterPath) && File.Exists(DwgConverterPath);
}
