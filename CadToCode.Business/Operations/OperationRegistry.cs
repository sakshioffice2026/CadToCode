using System.Globalization;
using CadToCode.Database.Enums;

namespace CadToCode.Business.Operations;

public interface IOperationRegistry
{
    IReadOnlyList<IOperation> GetAll();

    IOperation? Find(string? key);

    /// <summary>Operations that accept the given file kind.</summary>
    IReadOnlyList<IOperation> GetFor(FileKind kind);

    /// <summary>
    /// Checks everything that must be true before a run starts: file kind, confirmed units,
    /// required inputs and the operation's own rules. Returns an error message, or null when the run may start.
    /// </summary>
    string? CheckRequest(IOperation operation, OperationContext context);
}

public sealed class OperationRegistry : IOperationRegistry
{
    private readonly IReadOnlyList<IOperation> _operations;
    private readonly Dictionary<string, IOperation> _byKey;

    public OperationRegistry(IEnumerable<IOperation> operations)
    {
        _operations = operations.OrderBy(o => o.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        _byKey = new Dictionary<string, IOperation>(StringComparer.OrdinalIgnoreCase);

        foreach (var operation in _operations)
        {
            if (!_byKey.TryAdd(operation.Key, operation))
            {
                throw new InvalidOperationException($"Operation key '{operation.Key}' is registered more than once.");
            }
        }
    }

    public IReadOnlyList<IOperation> GetAll() => _operations;

    public IOperation? Find(string? key) =>
        !string.IsNullOrWhiteSpace(key) && _byKey.TryGetValue(key.Trim(), out var operation) ? operation : null;

    public IReadOnlyList<IOperation> GetFor(FileKind kind) =>
        _operations.Where(o => o.SupportedKinds.Contains(kind)).ToList();

    public string? CheckRequest(IOperation operation, OperationContext context)
    {
        var kind = context.File.Kind;

        if (kind == FileKind.Dwg)
        {
            return "DWG is a closed format. Convert the file to DXF first.";
        }

        if (!operation.SupportedKinds.Contains(kind))
        {
            return $"{operation.DisplayName} is not available for this file type.";
        }

        if (!context.HasConfirmedUnits)
        {
            return "Confirm units and scale before running an operation.";
        }

        foreach (var input in operation.GetInputs(kind))
        {
            var text = context.Request.GetString(input.Key);

            if (text is null)
            {
                if (input.Required)
                {
                    return $"{input.Label} is required.";
                }

                continue;
            }

            if (input.Type == OperationInputType.Number)
            {
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    || !double.IsFinite(number)
                    || number <= 0)
                {
                    return $"{input.Label} must be a number greater than zero.";
                }
            }

            if (input.Type == OperationInputType.Choice
                && !input.Choices.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                return $"{input.Label} must be one of: {string.Join(", ", input.Choices)}.";
            }
        }

        return operation.Validate(context);
    }
}
