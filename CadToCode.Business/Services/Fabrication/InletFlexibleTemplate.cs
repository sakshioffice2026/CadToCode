using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;

namespace CadToCode.Business.Services.Fabrication;

public sealed class InletFlexibleTemplate : IPartDrawingTemplate
{
    private static readonly string[] SizeKeys = { FabricationSizeKeys.InsideDiameter };

    public string DrawingCode => FabricationDrawingCodes.InletFlexible;

    public string Title => "INLET FLEXIBLE DRG";

    public IReadOnlyList<string> RequiredSizeKeys => SizeKeys;

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var data = Calculate(input, rules);

        var width = Math.Max(data.FlangeOuter * 5.2, data.ClampLength * 1.9);
        var sheet = new FabricationSheet(width);
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var leftWidth = area.Width * 0.34;
        var rightX = area.X + leftWidth;
        var rightWidth = area.Width - leftWidth;
        var topRowHeight = area.Height * 0.46;
        var stripRowHeight = (area.Height - topRowHeight) / 2.0;
        var flangeWidth = rightWidth * 0.60;

        var assembly = sheet.Cell(area.X, area.Y, leftWidth, area.Height);
        var flange = sheet.Cell(rightX, area.Top - topRowHeight, flangeWidth, topRowHeight);
        var spacer = sheet.Cell(rightX + flangeWidth, area.Top - topRowHeight, rightWidth - flangeWidth, topRowHeight);
        var side = sheet.Cell(rightX, area.Y + stripRowHeight, rightWidth, stripRowHeight);
        var clamp = sheet.Cell(rightX, area.Y, rightWidth, stripRowHeight);

        DrawAssembly(sheet, assembly, data);
        DrawFlange(sheet, flange, data);
        DrawSpacer(sheet, spacer, data);

        DrawStrip(
            sheet, side, "SIDE PLATE", data.Material, data.SideThickness, data.SideQuantity,
            data.SideLength, data.SideWidth, data.SideHoleDiameter, data.SideHoleCount, data.SideEndMargin,
            data.Density);

        DrawStrip(
            sheet, clamp, "CLAMPING PLATE", data.Material, data.ClampThickness, data.ClampQuantity,
            data.ClampLength, data.ClampWidth, data.ClampHoleDiameter, data.ClampHoleCount, data.ClampEndMargin,
            data.Density);

        return sheet.Document;
    }

    // ------------------------------------------------------------------ views

    private static void DrawAssembly(FabricationSheet sheet, SheetRect cell, FlexibleData d)
    {
        var th = sheet.TextHeight;
        sheet.UnderlinedText("ASSY.", cell.X + th * 2, cell.Top - th * 3, 2.0);

        DrawElevation(sheet, cell.CenterX, cell.Y + cell.Height * 0.72, d);
        DrawFrontView(sheet, cell.CenterX, cell.Y + cell.Height * 0.27, d);
    }

    private static void DrawElevation(FabricationSheet sheet, double cx, double cy, FlexibleData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var inner = d.InsideDiameter / 2.0;
        var halfLength = d.Length / 2.0;
        var bottom = cy - halfLength;
        var top = cy + halfLength;

        sheet.Rectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.Rectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        var chordHalf = halfLength - d.FlangeThickness;
        var sag = Math.Min(chordHalf * 0.6, inner * 0.35);
        var radius = (chordHalf * chordHalf + sag * sag) / (2.0 * sag);
        var angle = Math.Asin(Math.Min(1.0, chordHalf / radius)) * 180.0 / Math.PI;

        sheet.Arc(cx - inner + sag - radius, cy, radius, 360.0 - angle, angle);
        sheet.Arc(cx + inner - sag + radius, cy, radius, 180.0 - angle, 180.0 + angle);

        sheet.Line(cx - inner, bottom + d.FlangeThickness, cx - inner, top - d.FlangeThickness);
        sheet.Line(cx + inner, bottom + d.FlangeThickness, cx + inner, top - d.FlangeThickness);
        sheet.CenterLine(cx, bottom - th * 2, cx, top + th * 2);

        sheet.HorizontalDimension(cx - inner, top, cx + inner, top, top + th * 3, "I/S <>");
        sheet.HorizontalDimension(cx - outer, top, cx + outer, top, top + th * 6);
        sheet.VerticalDimension(cx - outer, bottom, cx - outer, top, cx - outer - th * 3);
        sheet.VerticalDimension(cx + outer, top - d.FlangeThickness, cx + outer, top, cx + outer + th * 3);
        sheet.VerticalDimension(cx + outer, bottom, cx + outer, bottom + d.FlangeThickness, cx + outer + th * 3);
        sheet.VerticalDimension(cx - inner, bottom + d.FlangeThickness, cx - inner, top - d.FlangeThickness, cx - outer - th * 6);
        sheet.Note(
            cx + inner - sag, cy - chordHalf * 0.3,
            cx - inner * 0.2, bottom - th * 4,
            "INSIDE FINE WIRE MESH &",
            "OUTSIDE SILICON COATED",
            "GLASS FABRIC CLOTH (100%%DC)",
            "100% LEAK PROOF");

        sheet.ViewLabel("TOP VIEW", cx, bottom - th * 13);
    }

    private static void DrawFrontView(FabricationSheet sheet, double cx, double cy, FlexibleData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var reach = outer + th * 3;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.FlangeInner / 2.0);
        sheet.Circle(cx, cy, d.InsideDiameter / 2.0);
        sheet.BoltCircle(cx, cy, d.Pcd, d.HoleDiameter, d.HoleCount);
        sheet.CenterMarks(cx, cy, outer);

        if (d.HoleCount > 0)
        {
            var frontAngle = 180.0 / d.HoleCount;
            var frontRad = frontAngle * Math.PI / 180.0;
            sheet.DiameterDimension(
                cx + d.Pcd / 2.0 * Math.Cos(frontRad),
                cy + d.Pcd / 2.0 * Math.Sin(frontRad),
                d.HoleDiameter / 2.0,
                frontAngle + 90.0);
        }
        DrawFlangeCallouts(sheet, cx, cy, reach, d);
        sheet.DiameterCallout(cx, cy, d.InsideDiameter, 135, reach);
        sheet.ViewLabel("FRONT VIEW", cx, cy - outer - th * 5);
    }

    private static void DrawFlange(FabricationSheet sheet, SheetRect cell, FlexibleData d)
    {
        var th = sheet.TextHeight;
        var area = Math.PI / 4.0 * (d.FlangeOuter * d.FlangeOuter - d.FlangeInner * d.FlangeInner)
                   - d.HoleCount * Math.PI / 4.0 * d.HoleDiameter * d.HoleDiameter;
        var weight = Weight(area, d.FlangeThickness, d.FlangeQuantity, d.Density);

        sheet.Heading(cell,
            "FLANGE",
            $"{d.Material} - {FabricationSheet.Format(d.FlangeThickness)} MM THK",
            $"QTY. - {d.FlangeQuantity} NOS.",
            $"WT. - {FabricationSheet.Format(weight)} KG.");

        var cx = cell.CenterX;
        var cy = cell.CenterY - th;
        var outer = d.FlangeOuter / 2.0;
        var inner = d.FlangeInner / 2.0;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, inner);
        sheet.BoltCircle(cx, cy, d.Pcd, d.HoleDiameter, d.HoleCount);
        sheet.CenterMarks(cx, cy, outer);

        DrawFlangeCallouts(sheet, cx, cy, outer + th * 3, d);
        DrawSegment(sheet, cx, cy - d.FlangeOuter * 0.22, d);
    }

    private static void DrawFlangeCallouts(FabricationSheet sheet, double cx, double cy, double reach, FlexibleData d)
    {
        sheet.DiameterCallout(cx, cy, d.FlangeOuter, 45, reach);
        sheet.DiameterCallout(cx, cy, d.Pcd, -20, reach);
        sheet.DiameterCallout(cx, cy, d.FlangeInner, -45, reach);

        var step = 360.0 / d.HoleCount;
        var holeAngle = (step / 2.0) * Math.PI / 180.0;
        var holeX = cx + d.Pcd / 2.0 * Math.Cos(holeAngle);
        var holeY = cy + d.Pcd / 2.0 * Math.Sin(holeAngle);

        sheet.Note(
            holeX, holeY,
            cx + reach, cy + reach * 0.4,
            $"{d.HoleCount} HOLES, %%c{FabricationSheet.Format(d.HoleDiameter)}");
    }

    private static void DrawSegment(FabricationSheet sheet, double cx, double cy, FlexibleData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var inner = d.FlangeInner / 2.0;
        var cos = Math.Cos(Math.PI / 4.0);

        sheet.Arc(cx, cy, outer, 45, 135);
        sheet.Arc(cx, cy, inner, 45, 135);
        sheet.Line(cx + inner * cos, cy + inner * cos, cx + outer * cos, cy + outer * cos);
        sheet.Line(cx - inner * cos, cy + inner * cos, cx - outer * cos, cy + outer * cos);

        var step = 360.0 / d.HoleCount;

        for (var i = 0; i < d.HoleCount; i++)
        {
            var degrees = step / 2.0 + i * step;
            if (degrees <= 46 || degrees >= 134) continue;

            var radians = degrees * Math.PI / 180.0;
            sheet.Circle(
                cx + d.Pcd / 2.0 * Math.Cos(radians),
                cy + d.Pcd / 2.0 * Math.Sin(radians),
                d.HoleDiameter / 2.0);
        }

        var bestDegrees = double.NaN;
        for (var i = 0; i < d.HoleCount; i++)
        {
            var deg = step / 2.0 + i * step;
            if (deg <= 46 || deg >= 134) continue;
            if (double.IsNaN(bestDegrees) || Math.Abs(deg - 90.0) < Math.Abs(bestDegrees - 90.0)) bestDegrees = deg;
        }

        if (!double.IsNaN(bestDegrees))
        {
            var rad = bestDegrees * Math.PI / 180.0;
            sheet.DiameterDimension(
                cx + d.Pcd / 2.0 * Math.Cos(rad),
                cy + d.Pcd / 2.0 * Math.Sin(rad),
                d.HoleDiameter / 2.0,
                bestDegrees + 90.0);
        }
        sheet.HorizontalDimension(
            cx - inner * cos, cy + inner * cos,
            cx + inner * cos, cy + inner * cos,
            cy + inner * cos - th * 3);
        sheet.HorizontalDimension(
    cx - outer * cos, cy + outer * cos,
    cx + outer * cos, cy + outer * cos,
    cy + outer * cos + th * 3);
        sheet.VerticalDimension(
            cx + inner * cos, cy + inner * cos,
            cx + outer * cos, cy + outer * cos,
            cx + outer * cos + th * 3);
    }

    private static void DrawSpacer(FabricationSheet sheet, SheetRect cell, FlexibleData d)
    {
        var th = sheet.TextHeight;
        var area = d.SpacerFlatLength * d.SpacerWidth
                   - 2 * Math.PI / 4.0 * d.SpacerHoleDiameter * d.SpacerHoleDiameter;
        var weight = Weight(area, d.SpacerThickness, d.SpacerQuantity, d.Density);

        sheet.Heading(cell,
            "C-SPACER",
            $"{d.Material} {FabricationSheet.Format(d.SpacerThickness)} MM THK",
            $"QTY. - {d.SpacerQuantity} NOS.",
            $"WT. - {FabricationSheet.Format(weight)} KG.");

        var x = cell.X + cell.Width * 0.18;
        var y = cell.CenterY - d.SpacerHeight / 2.0 - th * 2;
        var t = d.SpacerThickness;
        var leg = d.SpacerLeg;
        var h = d.SpacerHeight;

        sheet.Line(x, y, x + leg, y);
        sheet.Line(x + leg, y, x + leg, y + t);
        sheet.Line(x + leg, y + t, x + t, y + t);
        sheet.Line(x + t, y + t, x + t, y + h - t);
        sheet.Line(x + t, y + h - t, x + leg, y + h - t);
        sheet.Line(x + leg, y + h - t, x + leg, y + h);
        sheet.Line(x + leg, y + h, x, y + h);
        sheet.Line(x, y + h, x, y);

        sheet.HorizontalDimension(x, y + h, x + leg, y + h, y + h + th * 3);
        sheet.VerticalDimension(x, y, x, y + h, x - th * 3);

        var flatX = cell.X + cell.Width * 0.45;
        var flatY = cell.CenterY - d.SpacerWidth / 2.0 - th * 2;
        var middle = flatY + d.SpacerWidth / 2.0;
        var margin = d.SpacerWidth / 2.0;
        var length = d.SpacerFlatLength;

        sheet.Rectangle(flatX, flatY, length, d.SpacerWidth);
        sheet.Circle(flatX + margin, middle, d.SpacerHoleDiameter / 2.0);
        sheet.Circle(flatX + length - margin, middle, d.SpacerHoleDiameter / 2.0);
        sheet.CenterLine(flatX - th, middle, flatX + length + th, middle);

        sheet.HorizontalDimension(flatX, flatY + d.SpacerWidth, flatX + length, flatY + d.SpacerWidth, flatY + d.SpacerWidth + th * 3);
        sheet.VerticalDimension(flatX + length, flatY, flatX + length, flatY + d.SpacerWidth, flatX + length + th * 3);
        sheet.Note(
            flatX + length - margin, middle,
            flatX + length * 0.6, flatY - th * 4,
            $"%%c{FabricationSheet.Format(d.SpacerHoleDiameter)}");
    }

    private static void DrawStrip(
        FabricationSheet sheet,
        SheetRect cell,
        string name,
        string material,
        double thickness,
        int quantity,
        double length,
        double width,
        double holeDiameter,
        int holeCount,
        double endMargin,
        double density)
    {
        var th = sheet.TextHeight;
        var area = length * width - holeCount * Math.PI / 4.0 * holeDiameter * holeDiameter;
        var weight = Weight(area, thickness, quantity, density);

        sheet.Heading(cell,
            name,
            $"{material} {FabricationSheet.Format(thickness)} MM THK",
            $"QTY. - {quantity} NOS.",
            $"WT. - {FabricationSheet.Format(weight)} KG.");

        var x = cell.CenterX - length / 2.0;
        var y = cell.Y + cell.Height * 0.32;
        var middle = y + width / 2.0;
        var top = y + width;
        var pitch = (length - 2 * endMargin) / (holeCount - 1);

        sheet.Rectangle(x, y, length, width);
        sheet.CenterLine(x - th, middle, x + length + th, middle);

        for (var i = 0; i < holeCount; i++)
        {
            sheet.Circle(x + endMargin + i * pitch, middle, holeDiameter / 2.0);
        }

        var firstHole = x + endMargin;
        var lastHole = x + length - endMargin;
        var upper = top + th * 3;

        sheet.HorizontalDimension(x, top, firstHole, middle, upper);
        sheet.HorizontalDimension(firstHole, middle, firstHole + pitch, middle, upper);
        sheet.HorizontalDimension(lastHole - pitch, middle, lastHole, middle, upper);
        sheet.HorizontalDimension(lastHole, middle, x + length, top, upper);
        sheet.HorizontalDimension(x, y, x + length, y, y - th * 3);
        sheet.VerticalDimension(x + length, y, x + length, top, x + length + th * 3);

        sheet.Note(
            x + endMargin + (holeCount / 2) * pitch, middle,
            x + length / 2.0 + pitch, top + th * 5,
            $"{holeCount} HOLES, %%c{FabricationSheet.Format(holeDiameter)}");
    }

    // ------------------------------------------------------------ calculation

    private static double Weight(double areaMm2, double thicknessMm, int quantity, double density) =>
        areaMm2 * thicknessMm * 1e-9 * density * quantity;

    private static double Pick(FabricationPartInput input, string key, double fallback) =>
    input.Sizes.TryGetValue(key, out var v) && double.IsFinite(v) && v > 0 ? v : fallback;

    private static FlexibleData Calculate(FabricationPartInput input, FabricationRuleSet r)
    {
        var insideDiameter = input.Size(FabricationSizeKeys.InsideDiameter);
        var flangeInner = Pick(input, FabricationSizeKeys.FlangeInner, insideDiameter + r.Number("flange_id_offset"));

        var data = new FlexibleData
        {
            InsideDiameter = insideDiameter,
            Material = r.Text("material"),
            Density = r.Number("density"),
            Length = r.Number("assembly_length"),

            FlangeInner = flangeInner,
            Pcd = Pick(input, FabricationSizeKeys.FlangePcd, flangeInner + r.Number("flange_pcd_offset")),
            FlangeOuter = Pick(input, FabricationSizeKeys.FlangeOuter, flangeInner + r.Number("flange_od_offset")),
            HoleDiameter = Pick(input, FabricationSizeKeys.FlangeHoleDia, r.Number("flange_hole_dia")),
            HoleCount = (int)Math.Round(Pick(input, FabricationSizeKeys.FlangeHoleCount, r.Count("flange_hole_count"))),
            FlangeThickness = r.Number("flange_thickness"),
            FlangeQuantity = r.Count("flange_qty"),

            SideThickness = r.Number("side_plate_thickness"),
            SideWidth = r.Number("side_plate_width"),
            SideQuantity = r.Count("side_plate_qty"),
            SideHoleDiameter = r.Number("side_plate_hole_dia"),
            SideHoleCount = r.Count("side_plate_hole_count"),
            SideEndMargin = r.Number("side_plate_end_margin"),

            ClampThickness = r.Number("clamp_plate_thickness"),
            ClampWidth = r.Number("clamp_plate_width"),
            ClampQuantity = r.Count("clamp_plate_qty"),
            ClampHoleDiameter = r.Number("clamp_plate_hole_dia"),
            ClampHoleCount = r.Count("clamp_plate_hole_count"),
            ClampEndMargin = r.Number("clamp_plate_end_margin"),
            SideLength = Math.PI * (insideDiameter + r.Number("side_plate_thickness")),
            ClampLength = Math.PI * (insideDiameter + r.Number("clamp_plate_dia_offset")),

            SpacerThickness = r.Number("spacer_thickness"),
            SpacerHeight = r.Number("spacer_height"),
            SpacerLeg = r.Number("spacer_leg"),
            SpacerFlatLength = r.Number("spacer_flat_length"),
            SpacerWidth = r.Number("spacer_width"),
            SpacerHoleDiameter = r.Number("spacer_hole_dia"),
            SpacerQuantity = r.Count("spacer_qty")
        };

        if (data.HoleCount < 2 || data.SideHoleCount < 2 || data.ClampHoleCount < 2)
        {
            throw new InvalidOperationException("Hole counts in the fabrication rules must be at least 2.");
        }

        if (data.Length <= 2 * data.FlangeThickness)
        {
            throw new InvalidOperationException("Assembly length must be greater than twice the flange thickness.");
        }

        return data;
    }

    private sealed class FlexibleData
    {
        public double InsideDiameter { get; init; }
        public string Material { get; init; } = string.Empty;
        public double Density { get; init; }
        public double Length { get; init; }

        public double FlangeInner { get; init; }
        public double Pcd { get; init; }
        public double FlangeOuter { get; init; }
        public double HoleDiameter { get; init; }
        public int HoleCount { get; init; }
        public double FlangeThickness { get; init; }
        public int FlangeQuantity { get; init; }

        public double SideLength { get; init; }
        public double SideThickness { get; init; }
        public double SideWidth { get; init; }
        public int SideQuantity { get; init; }
        public double SideHoleDiameter { get; init; }
        public int SideHoleCount { get; init; }
        public double SideEndMargin { get; init; }

        public double ClampLength { get; init; }
        public double ClampThickness { get; init; }
        public double ClampWidth { get; init; }
        public int ClampQuantity { get; init; }
        public double ClampHoleDiameter { get; init; }
        public int ClampHoleCount { get; init; }
        public double ClampEndMargin { get; init; }

        public double SpacerThickness { get; init; }
        public double SpacerHeight { get; init; }
        public double SpacerLeg { get; init; }
        public double SpacerFlatLength { get; init; }
        public double SpacerWidth { get; init; }
        public double SpacerHoleDiameter { get; init; }
        public int SpacerQuantity { get; init; }
    }
}