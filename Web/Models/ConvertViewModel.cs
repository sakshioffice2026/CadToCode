using CadToCode.Models.Enums;

namespace Web.Models;

public class ConvertViewModel
{
    public int FileId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string SourceKind { get; set; } = string.Empty;

    public TargetFormat? SelectedTarget { get; set; }

    public IReadOnlyList<ConversionTargetViewModel> Targets { get; set; } =
        Array.Empty<ConversionTargetViewModel>();

    public string? ErrorMessage { get; set; }

    public string? SuccessMessage { get; set; }

    public int? ActiveRunId { get; set; }

    public string? StatusUrl { get; set; }

    public string? CancelUrl { get; set; }
}

public class ConversionTargetViewModel
{
    public TargetFormat Value { get; set; }

    public string Label { get; set; } = string.Empty;
}