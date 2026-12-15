using System;
using System.Collections.Generic;
using System.Globalization;

namespace CadToCode.Models.Dtos;

public class OperationRequestDto
{
    public int FileId { get; set; }

    /// <summary>Operation key, for example "parts-list". See OperationKeys.</summary>
    public string Operation { get; set; } = string.Empty;

    /// <summary>Operation inputs such as thickness, material or sheet size. Keys are case-insensitive.</summary>
    public Dictionary<string, string> Parameters { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? GetString(string key)
    {
        return Parameters.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
    }

    public double? GetDouble(string key)
    {
        var text = GetString(key);
        return text is not null
               && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
               && double.IsFinite(number)
            ? number
            : null;
    }
}
