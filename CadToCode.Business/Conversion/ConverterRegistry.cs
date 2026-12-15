using CadToCode.Database.Enums;
using CadToCode.Models.Enums;

namespace CadToCode.Business.Conversion;

public interface IConverterRegistry
{
    IReadOnlyList<IFormatConverter> GetAll();

    /// <summary>The converter for the pair, or null when no converter handles it.</summary>
    IFormatConverter? Find(FileKind source, TargetFormat target);

    /// <summary>Target formats that at least one converter can produce from the given file kind.</summary>
    IReadOnlyList<TargetFormat> GetTargets(FileKind source);

    /// <summary>
    /// Checks everything that must be true before a conversion starts: a converter exists for the pair,
    /// units are confirmed and the converter's own rules pass. Returns an error message, or null when it may start.
    /// </summary>
    string? CheckRequest(ConversionContext context);
}

public sealed class ConverterRegistry : IConverterRegistry
{
    private readonly IReadOnlyList<IFormatConverter> _converters;
    private readonly Dictionary<(FileKind Source, TargetFormat Target), IFormatConverter> _byPair = new();

    public ConverterRegistry(IEnumerable<IFormatConverter> converters)
    {
        _converters = converters.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var source in Enum.GetValues<FileKind>())
        {
            foreach (var target in Enum.GetValues<TargetFormat>())
            {
                var matches = _converters.Where(c => c.CanConvert(source, target)).ToList();

                if (matches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"{source} to {target} is handled by more than one converter: {string.Join(", ", matches.Select(c => c.Key))}.");
                }

                if (matches.Count == 1)
                {
                    _byPair[(source, target)] = matches[0];
                }
            }
        }
    }

    public IReadOnlyList<IFormatConverter> GetAll() => _converters;

    public IFormatConverter? Find(FileKind source, TargetFormat target) =>
        _byPair.TryGetValue((source, target), out var converter) ? converter : null;

    public IReadOnlyList<TargetFormat> GetTargets(FileKind source) =>
        _byPair.Keys
            .Where(pair => pair.Source == source)
            .Select(pair => pair.Target)
            .OrderBy(target => (int)target)
            .ToList();

    public string? CheckRequest(ConversionContext context)
    {
        var source = context.File.Kind;
        var converter = Find(source, context.Target);

        if (converter is null)
        {
            return $"Converting {source} to {context.Target.Label()} is not available.";
        }

        if (!context.HasConfirmedUnits)
        {
            return "Confirm units and scale before converting.";
        }

        return converter.Validate(context);
    }
}
