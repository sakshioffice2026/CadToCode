using CadToCode.Models.Dtos;
using netDxf.Entities;

namespace CadToCode.Business.Services;

public sealed class ManufacturingEntityLedger
{
    public const string Exported = "Exported";
    public const string Flagged = "Flagged";
    public const string Removed = "Removed";

    private sealed class Entry
    {
        public string Handle = string.Empty;
        public string EntityType = string.Empty;
        public string Layer = string.Empty;
        public string Component = string.Empty;
        public string Status = Exported;
        public string Reason = string.Empty;
    }

    private readonly Dictionary<EntityObject, Entry> _entries =
        new(ReferenceEqualityComparer.Instance);

    public int Registered => _entries.Count;

    public void Register(EntityObject item, EntityObject? source, string component)
    {
        var origin = source ?? item;
        var handle = origin.Handle ?? string.Empty;

        if (handle.Length == 0)
        {
            var b = ManufacturingGeometry.BoxOf(origin);

            handle = b.Valid
                ? $"~{origin.Type}@{(b.MinX + b.MaxX) / 2:0.##},{(b.MinY + b.MaxY) / 2:0.##}"
                : $"~{origin.Type}";
        }

        _entries[item] = new Entry
        {
            Handle = handle,
            EntityType = origin.Type.ToString(),
            Layer = origin.Layer?.Name ?? string.Empty,
            Component = component,
            Status = Exported
        };
    }

    public void Mark(EntityObject item, string status, string reason)
    {
        if (!_entries.TryGetValue(item, out var entry)) return;

        entry.Status = status;
        entry.Reason = reason;
    }

    public int Count(string component, string status)
    {
        var n = 0;

        foreach (var e in _entries.Values)
        {
            if (e.Status == status && e.Component.Equals(component, StringComparison.OrdinalIgnoreCase)) n++;
        }

        return n;
    }

    public int Count(string status)
    {
        var n = 0;

        foreach (var e in _entries.Values)
        {
            if (e.Status == status) n++;
        }

        return n;
    }

    public int CountComponent(string component)
    {
        var n = 0;

        foreach (var e in _entries.Values)
        {
            if (e.Component.Equals(component, StringComparison.OrdinalIgnoreCase)) n++;
        }

        return n;
    }

    public List<CadAssistEntityTraceDto> Traces(string component)
    {
        var list = new List<CadAssistEntityTraceDto>();

        foreach (var e in _entries.Values)
        {
            if (e.Status == Exported) continue;
            if (!e.Component.Equals(component, StringComparison.OrdinalIgnoreCase)) continue;

            list.Add(new CadAssistEntityTraceDto
            {
                Handle = e.Handle,
                EntityType = e.EntityType,
                Layer = e.Layer,
                Status = e.Status,
                Reason = e.Reason
            });
        }

        return list;
    }
}
