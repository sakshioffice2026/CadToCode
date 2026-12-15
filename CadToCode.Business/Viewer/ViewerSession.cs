using CadToCode.Business.Geometry;

namespace CadToCode.Business.Viewer;

public sealed record ViewportResult(
    IReadOnlyList<ViewerPrimitive> Primitives,
    bool Truncated);

/// <summary>
/// A loaded drawing with its scene, spatial index and snap helpers.
/// Primitive i of the scene is always built from entity i of the document.
/// </summary>
public sealed class ViewerSession
{
    public const int TileThreshold = 50_000;
    public const int MaximumViewportPrimitives = 60_000;

    private const int MaximumSnapCandidates = 200;

    private readonly SpatialIndex _index;
    private readonly SnapService _snap = new();
    private readonly Dictionary<ViewerPrimitive, int> _indexOf;
    private readonly List<(Point2 Center, int Index)> _centers = new();

    public ViewerSession(CadDocument document, ViewerScene scene)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Scene = scene ?? throw new ArgumentNullException(nameof(scene));

        _index = new SpatialIndex(scene);
        _indexOf = new Dictionary<ViewerPrimitive, int>(scene.Primitives.Count);

        for (var i = 0; i < scene.Primitives.Count; i++)
        {
            _indexOf[scene.Primitives[i]] = i;
        }

        for (var i = 0; i < document.Entities.Count; i++)
        {
            switch (document.Entities[i])
            {
                case CircleEntity circle:
                    _centers.Add((circle.Center, i));
                    break;

                case ArcEntity arc:
                    _centers.Add((arc.Center, i));
                    break;
            }
        }
    }

    public CadDocument Document { get; }

    public ViewerScene Scene { get; }

    public bool IsLarge => Scene.EntityCount > TileThreshold;

    /// <summary>The scene without geometry, used to start the viewer on large drawings.</summary>
    public ViewerScene Summary => new()
    {
        EntityCount = Scene.EntityCount,
        Layers = Scene.Layers,
        Bounds = Scene.Bounds,
        Warnings = Scene.Warnings,
        Primitives = Array.Empty<ViewerPrimitive>()
    };

    public ViewportResult Query(ViewerBounds bounds)
    {
        var found = _index.Query(bounds);

        if (found.Count <= MaximumViewportPrimitives)
        {
            return new ViewportResult(found, false);
        }

        return new ViewportResult(
            found.Take(MaximumViewportPrimitives).ToArray(),
            true);
    }

    public SnapResult? FindSnap(Point2 cursor, double tolerance, SnapModes modes)
    {
        var indexes = new SortedSet<int>();

        var nearby = _index.QueryNearest(
            new ViewerPoint(cursor.X, cursor.Y),
            tolerance,
            MaximumSnapCandidates);

        foreach (var primitive in nearby)
        {
            if (_indexOf.TryGetValue(primitive, out var index))
            {
                indexes.Add(index);
            }
        }

        // A centre can be far from the curve it belongs to, so centres are checked on their own.
        if (modes.HasFlag(SnapModes.Center))
        {
            foreach (var (center, index) in _centers)
            {
                if (center.DistanceTo(cursor) <= tolerance)
                {
                    indexes.Add(index);
                }
            }
        }

        if (indexes.Count == 0)
        {
            return null;
        }

        var subset = new CadDocument();

        foreach (var index in indexes)
        {
            subset.Add(Document.Entities[index]);
        }

        return _snap.FindSnap(subset, cursor, tolerance, modes);
    }
}

/// <summary>Keeps the last few loaded drawings so panning and snapping do not re-read the file.</summary>
public sealed class ViewerSessionCache
{
    private const int MaximumSessions = 4;

    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    public async Task<ViewerSession> GetOrLoadAsync(
        string key,
        Func<CancellationToken, Task<CadDocument>> load,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(load);

        CacheEntry entry;

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var existing))
            {
                existing = new CacheEntry { Task = BuildAsync(load) };
                _entries[key] = existing;
                Evict(key);
            }

            existing.LastUsedUtc = DateTime.UtcNow;
            entry = existing;
        }

        try
        {
            return await entry.Task.WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                {
                    _entries.Remove(key);
                }
            }

            throw;
        }
    }

    private static async Task<ViewerSession> BuildAsync(
        Func<CancellationToken, Task<CadDocument>> load)
    {
        var document = await load(CancellationToken.None).ConfigureAwait(false);
        var scene = new ViewerSceneBuilder().Build(document);

        return new ViewerSession(document, scene);
    }

    private void Evict(string keepKey)
    {
        while (_entries.Count > MaximumSessions)
        {
            var oldest = _entries
                .Where(pair => !string.Equals(pair.Key, keepKey, StringComparison.Ordinal))
                .OrderBy(pair => pair.Value.LastUsedUtc)
                .Select(pair => pair.Key)
                .FirstOrDefault();

            if (oldest is null)
            {
                return;
            }

            _entries.Remove(oldest);
        }
    }

    private sealed class CacheEntry
    {
        public Task<ViewerSession> Task { get; set; } = default!;

        public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;
    }
}
