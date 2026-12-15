using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;

namespace CadToCode.Business.Operations;

public enum OperationInputType
{
    Text = 0,
    Number = 1,
    Choice = 2
}

public sealed class OperationInputSpec
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public OperationInputType Type { get; init; } = OperationInputType.Text;
    public bool Required { get; init; }
    public string? Hint { get; init; }
    public IReadOnlyList<string> Choices { get; init; } = Array.Empty<string>();
}

public sealed class OperationOutcome
{
    public OperationResultDto Result { get; init; } = new();

    /// <summary>Optional file produced by the operation, for example a drawing. Stored by the job runner.</summary>
    public string? OutputFileName { get; init; }

    public byte[]? OutputBytes { get; init; }

    public static OperationOutcome Failed(string message) => new() { Result = OperationResultDto.Failed(message) };
}

public interface IOperation
{
    /// <summary>Stable key, see OperationKeys.</summary>
    string Key { get; }

    string DisplayName { get; }

    /// <summary>File kinds this operation accepts. A file of any other kind never sees this operation.</summary>
    IReadOnlyCollection<FileKind> SupportedKinds { get; }

    /// <summary>Inputs the user must or may supply for the given file kind.</summary>
    IReadOnlyList<OperationInputSpec> GetInputs(FileKind kind);

    /// <summary>Checks the request against the file. Returns an error message, or null when the run may start.</summary>
    string? Validate(OperationContext context);

    Task<OperationOutcome> ExecuteAsync(OperationContext context, CancellationToken cancellationToken = default);
}
