namespace CadToCode.Business.Geometry;

public sealed class TolerancePolicy
{
    private const double RelativeFactor = 1e-6;
    private const double MinimumMm = 0.001;
    private const double MaximumMm = 0.1;

    private TolerancePolicy(double distance)
    {
        Distance = distance;
    }

    public double Distance { get; }

    public double Area => Distance * Distance;

    public static TolerancePolicy FromExtents(double widthMm, double heightMm)
    {
        var diagonal = Math.Sqrt(widthMm * widthMm + heightMm * heightMm);
        if (!double.IsFinite(diagonal) || diagonal <= 0)
        {
            return new TolerancePolicy(MinimumMm);
        }

        return new TolerancePolicy(Math.Clamp(diagonal * RelativeFactor, MinimumMm, MaximumMm));
    }

    public bool IsZero(double length) => Math.Abs(length) <= Distance;

    public bool AreEqual(double first, double second) => Math.Abs(first - second) <= Distance;

    public bool SamePoint(double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        return dx * dx + dy * dy <= Distance * Distance;
    }
}