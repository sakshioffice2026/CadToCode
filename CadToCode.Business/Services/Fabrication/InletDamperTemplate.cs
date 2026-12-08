using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Entities;

namespace CadToCode.Business.Services.Fabrication;

public sealed class InletDamperTemplate : IPartDrawingTemplate
{
    private static readonly string[] SizeKeys = { FabricationSizeKeys.InsideDiameter };

    public string DrawingCode => FabricationDrawingCodes.InletDamper;

    public string Title => "INLET DAMPER DRG";

    public IReadOnlyList<string> RequiredSizeKeys => SizeKeys;

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var d = Calculate(input, rules);

        var width = Math.Max(d.FlangeOuter * 6.0, d.ScrollLength * 2.4);
        var sheet = new FabricationSheet(width);
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var leftWidth = area.Width * 0.30;
        var rightX = area.X + leftWidth;
        var rightWidth = area.Width - leftWidth;
        var topHeight = area.Height * 0.42;
        var lowerHeight = area.Height - topHeight;
        var topY = area.Top - topHeight;
        var flangeWidth = rightWidth * 0.25;

        var assembly = sheet.Cell(area.X, area.Y, leftWidth, area.Height);
        var flange = sheet.Cell(rightX, topY, flangeWidth, topHeight);
        var scroll = sheet.Cell(rightX + flangeWidth, topY, rightWidth - flangeWidth, topHeight);

        var handleWidth = rightWidth * 0.14;
        var handle = sheet.Cell(rightX, area.Y + lowerHeight / 2.0, handleWidth, lowerHeight / 2.0);
        var washer = sheet.Cell(rightX, area.Y, handleWidth, lowerHeight / 2.0);

        var x = rightX + handleWidth;

        SheetRect Column(double fraction)
        {
            var cell = sheet.Cell(x, area.Y, rightWidth * fraction, lowerHeight);
            x += rightWidth * fraction;
            return cell;
        }

        var flap = Column(0.24);
        var bar = Column(0.09);
        var rest = Column(0.15);
        var pipe = Column(0.12);
        var clamping = Column(0.26);

        DrawAssembly(sheet, assembly, d);
        DrawFlange(sheet, flange, d);
        DrawScroll(sheet, scroll, d);
        DrawHandle(sheet, handle, d);
        DrawWasher(sheet, washer, d);
        DrawFlap(sheet, flap, d);
        DrawRoundBar(sheet, bar, d, "ROUND BAR", d.BarLength, d.BarDiameter);
        DrawFlapRest(sheet, rest, d);
        DrawRoundBar(sheet, pipe, d, "PIPE FOR HANDLE", d.PipeLength, d.PipeDiameter);
        DrawClamping(sheet, clamping, d);

        return sheet.Document;
    }

    // --------------------------------------------------------------- assembly

    private static void DrawAssembly(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        sheet.UnderlinedText("ASSY. DRG.", cell.X + th * 2, cell.Top - th * 3, 1.5);

        DrawTopView(sheet, cell.CenterX, cell.Y + cell.Height * 0.72, d);
        DrawFrontView(sheet, cell.CenterX, cell.Y + cell.Height * 0.27, d);
    }

    private static void DrawTopView(FabricationSheet sheet, double cx, double cy, DamperData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var inner = d.InsideDiameter / 2.0;
        var shell = inner + d.ScrollThickness;
        var half = d.Length / 2.0;
        var bottom = cy - half;
        var top = cy + half;

        sheet.Rectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.Rectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        sheet.Line(cx - shell, bottom, cx - shell, top);
        sheet.Line(cx + shell, bottom, cx + shell, top);
        sheet.HiddenLine(cx - inner, bottom, cx - inner, top);
        sheet.HiddenLine(cx + inner, bottom, cx + inner, top);
        sheet.HiddenLine(cx - inner, cy, cx + inner, cy);

        var boxHalf = d.ClampWidth / 2.0;
        sheet.Rectangle(cx - boxHalf, cy - d.ClampDepth / 2.0, d.ClampWidth, d.ClampDepth);
        sheet.Circle(cx, cy, d.HandleHoleDiameter / 2.0);
        sheet.CenterLine(cx, bottom - th * 2, cx, top + th * 2);
        sheet.CenterLine(cx - outer - th, cy, cx + outer + th, cy);

        var reach = d.HandleLength * 0.7;
        var offset = reach * Math.Cos(Math.PI / 4.0);
        sheet.Line(cx, cy, cx + offset, cy - offset);
        sheet.Circle(cx + offset, cy - offset, d.HandleHoleDiameter / 2.0);
        sheet.Text("45%%D  45%%D", cx, cy - d.ClampDepth / 2.0 - th * 2, 0.9, TextAlignment.MiddleCenter);

        sheet.HorizontalDimension(cx - inner, top, cx + inner, top, top + th * 3, "I/S %%C<>");
        sheet.HorizontalDimension(cx - outer, top, cx + outer, top, top + th * 6, "%%C<>");
        sheet.VerticalDimension(cx - outer, bottom, cx - outer, cy, cx - outer - th * 3);
        sheet.VerticalDimension(cx - outer, cy, cx - outer, top, cx - outer - th * 3);
        sheet.VerticalDimension(cx - outer, bottom, cx - outer, top, cx - outer - th * 6);
        sheet.VerticalDimension(cx + outer, top - d.FlangeThickness, cx + outer, top, cx + outer + th * 3);
        sheet.VerticalDimension(cx + outer, bottom, cx + outer, bottom + d.FlangeThickness, cx + outer + th * 3);
        sheet.HorizontalDimension(cx - shell, bottom, cx + shell, bottom, bottom - th * 2.5, "%%C<>");
        sheet.HorizontalDimension(cx - boxHalf, cy - d.ClampDepth / 2.0, cx + boxHalf, cy - d.ClampDepth / 2.0, cy - d.ClampDepth / 2.0 - th * 5);
        sheet.VerticalDimension(cx + boxHalf, cy - d.ClampDepth / 2.0, cx + boxHalf, cy + d.ClampDepth / 2.0, cx + boxHalf + th * 3);
        sheet.Note(cx, cy, cx + boxHalf + th * 6, cy + d.ClampDepth / 2.0 + th * 3, $"%%C{F(d.HandleHoleDiameter)}");
        sheet.ViewLabel("TOP VIEW", cx, bottom - th * 5);
    }

    private static void DrawFrontView(FabricationSheet sheet, double cx, double cy, DamperData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var reach = outer + th * 3;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.InsideDiameter / 2.0);
        sheet.Circle(cx, cy, d.FlapDiameter / 2.0);
        sheet.BoltCircle(cx, cy, d.Pcd, d.HoleDiameter, d.HoleCount);
        sheet.CenterMarks(cx, cy, outer);

        var barHalf = d.BarDiameter / 2.0;
        sheet.HiddenLine(cx - barHalf, cy - d.BarLength / 2.0, cx - barHalf, cy + d.BarLength / 2.0);
        sheet.HiddenLine(cx + barHalf, cy - d.BarLength / 2.0, cx + barHalf, cy + d.BarLength / 2.0);

        var bracketTop = cy + outer + d.ClampHeight;
        sheet.Rectangle(cx - d.ClampWidth / 2.0, cy + outer, d.ClampWidth, d.ClampHeight);
        sheet.Rectangle(cx, bracketTop, d.HandleLength * 0.7, d.HandleThickness);
        var pipeX = cx + d.HandleLength * 0.7 - d.PipeDiameter;
        sheet.Rectangle(pipeX, bracketTop + d.HandleThickness, d.PipeDiameter, d.PipeLength);

        sheet.DiameterCallout(cx, cy, d.InsideDiameter, 20, reach);
        sheet.DiameterCallout(cx, cy, d.Pcd, -10, reach);
        sheet.DiameterCallout(cx, cy, d.FlangeOuter, -40, reach);
        sheet.VerticalDimension(cx - d.ClampWidth / 2.0, cy + outer, cx - d.ClampWidth / 2.0, bracketTop, cx - d.ClampWidth / 2.0 - th * 3);
        sheet.DiameterCallout(cx, cy, d.FlapDiameter, 160, reach);
        sheet.VerticalDimension(cx - barHalf, cy - d.BarLength / 2.0, cx - barHalf, cy + d.BarLength / 2.0, cx - outer - th * 6);
        sheet.VerticalDimension(pipeX + d.PipeDiameter, bracketTop + d.HandleThickness, pipeX + d.PipeDiameter, bracketTop + d.HandleThickness + d.PipeLength, pipeX + d.PipeDiameter + th * 3);
        if (d.HoleCount > 0)
        {
            var holeAngle = 180.0 / d.HoleCount;
            var holeRad = holeAngle * Math.PI / 180.0;
            sheet.DiameterDimension(
                cx + d.Pcd / 2.0 * Math.Cos(holeRad),
                cy + d.Pcd / 2.0 * Math.Sin(holeRad),
                d.HoleDiameter / 2.0,
                holeAngle + 90.0,
                $"{d.HoleCount} HOLES %%C{F(d.HoleDiameter)}");
        }
        sheet.DiameterDimension(cx, cy, d.FlapDiameter / 2.0, 200.0);
        sheet.ViewLabel("FRONT VIEW", cx, cy - outer - th * 5);
    }

    // ------------------------------------------------------------------ parts

    private static void DrawFlange(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var area = Math.PI / 4.0 * (d.FlangeOuter * d.FlangeOuter - d.FlangeInner * d.FlangeInner)
                   - d.HoleCount * Circle(d.HoleDiameter);

        Heading(sheet, cell, "FLANGE", d, d.FlangeThickness, d.FlangeQuantity,
            Weight(area, d.FlangeThickness, d.FlangeQuantity, d.Density));

        var outer = d.FlangeOuter / 2.0;
        var inner = d.FlangeInner / 2.0;
        var cos = Math.Cos(Math.PI / 4.0);
        var cx = cell.CenterX;
        var cy = cell.CenterY - (outer + inner * cos) / 2.0 - th * 2;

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
            sheet.Circle(cx + d.Pcd / 2.0 * Math.Cos(radians), cy + d.Pcd / 2.0 * Math.Sin(radians), d.HoleDiameter / 2.0);
        }

        sheet.HorizontalDimension(cx - inner * cos, cy + inner * cos, cx + inner * cos, cy + inner * cos, cy + inner * cos - th * 3);
        sheet.HorizontalDimension(cx - outer * cos, cy + outer * cos, cx + outer * cos, cy + outer * cos, cy + inner * cos - th * 6);
        sheet.Note(cx, cy + d.Pcd / 2.0, cx + th * 3, cy + outer + th * 3, $"%%C{F(d.HoleDiameter)}");
    }

    private static void DrawScroll(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var area = d.ScrollLength * d.Length - 2 * Circle(d.ScrollHoleDiameter);

        Heading(sheet, cell, "SCROLL", d, d.ScrollThickness, 1,
            Weight(area, d.ScrollThickness, 1, d.Density));

        var x = cell.CenterX - d.ScrollLength / 2.0;
        var y = cell.CenterY - d.Length / 2.0 - th * 2;
        var right = x + d.ScrollLength;
        var top = y + d.Length;
        var middle = y + d.Length / 2.0;
        var first = x + d.ScrollLength / 4.0;
        var second = right - d.ScrollLength / 4.0;

        sheet.Rectangle(x, y, d.ScrollLength, d.Length);
        sheet.Circle(first, middle, d.ScrollHoleDiameter / 2.0);
        sheet.Circle(second, middle, d.ScrollHoleDiameter / 2.0);

        sheet.HorizontalDimension(x, top, first, middle, top + th * 3);
        sheet.HorizontalDimension(first, middle, second, middle, top + th * 3);
        sheet.HorizontalDimension(second, middle, right, top, top + th * 3);
        sheet.HorizontalDimension(x, top, right, top, top + th * 6);
        sheet.VerticalDimension(right, y, second, middle, right + th * 3);
        sheet.VerticalDimension(second, middle, right, top, right + th * 3);
        sheet.VerticalDimension(right, y, right, top, right + th * 6);
        sheet.Note(first, middle, first - th * 8, middle - th * 4, $"%%C{F(d.ScrollHoleDiameter)}");
    }

    private static void DrawHandle(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var area = d.HandleLength * d.HandleWidth - 2 * Circle(d.HandleHoleDiameter);

        Heading(sheet, cell, "HANDLE", d, d.HandleThickness, 1,
            Weight(area, d.HandleThickness, 1, d.Density));

        var x = cell.CenterX - d.HandleLength / 2.0;
        var y = cell.Y + cell.Height * 0.25;
        var middle = y + d.HandleWidth / 2.0;
        var inset = d.HandleWidth / 2.0;

        sheet.Rectangle(x, y, d.HandleLength, d.HandleWidth);
        sheet.Circle(x + inset, middle, d.HandleHoleDiameter / 2.0);
        sheet.Circle(x + d.HandleLength - inset, middle, d.HandleHoleDiameter / 2.0);

        sheet.HorizontalDimension(x, y, x + d.HandleLength, y, y - th * 3);
        sheet.VerticalDimension(x + d.HandleLength, y, x + d.HandleLength, y + d.HandleWidth, x + d.HandleLength + th * 2);
        sheet.Note(x + inset, middle, x + inset + th * 2, y + d.HandleWidth + th * 3, $"%%C{F(d.HandleHoleDiameter)}");
    }

    private static void DrawWasher(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var area = Circle(d.WasherOuter) - Circle(d.WasherInner);

        Heading(sheet, cell, "WASHER", d, d.WasherThickness, d.WasherQuantity,
            Weight(area, d.WasherThickness, d.WasherQuantity, d.Density));

        var cx = cell.CenterX - th * 3;
        var cy = cell.Y + cell.Height * 0.3;
        var reach = d.WasherOuter / 2.0 + th * 2;

        sheet.Circle(cx, cy, d.WasherOuter / 2.0);
        sheet.Circle(cx, cy, d.WasherInner / 2.0);
        sheet.CenterMarks(cx, cy, d.WasherOuter / 2.0);
        sheet.DiameterCallout(cx, cy, d.WasherOuter, 45, reach);
        sheet.DiameterCallout(cx, cy, d.WasherInner, -45, reach);
    }

    private static void DrawFlap(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;

        Heading(sheet, cell, "FLAP", d, d.FlapThickness, 1,
            Weight(Circle(d.FlapDiameter), d.FlapThickness, 1, d.Density));

        var cx = cell.CenterX;
        var cy = cell.CenterY - th * 4;
        var radius = d.FlapDiameter / 2.0;

        sheet.Circle(cx, cy, radius);
        sheet.CenterMarks(cx, cy, radius);
        sheet.DiameterCallout(cx, cy, d.FlapDiameter, 60, radius + th * 3);
    }

    private static void DrawRoundBar(
        FabricationSheet sheet,
        SheetRect cell,
        DamperData d,
        string name,
        double length,
        double diameter)
    {
        var th = sheet.TextHeight;
        var weight = Circle(diameter) * length * 1e-9 * d.Density;

        sheet.Heading(cell,
            name,
            $"{d.Material} BAR DIA {F(diameter)}",
            "QTY. - 1 NO.",
            $"WT. - {weight:0.00} KG.");

        var x = cell.CenterX - diameter / 2.0;
        var y = cell.CenterY - length / 2.0 - th * 3;

        sheet.Rectangle(x, y, diameter, length);
        sheet.VerticalDimension(x + diameter, y, x + diameter, y + length, x + diameter + th * 3);
        sheet.HorizontalDimension(x, y, x + diameter, y, y - th * 3, "%%C<>");
    }

    private static void DrawFlapRest(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var outer = d.RestDiameter / 2.0;
        var inner = outer - d.RestWidth;
        var area = Math.PI / 2.0 * (outer * outer - inner * inner);

        Heading(sheet, cell, "FLAP REST", d, d.RestThickness, d.RestQuantity,
            Weight(area, d.RestThickness, d.RestQuantity, d.Density));

        var cx = cell.CenterX + outer / 2.0 - th * 2;
        var cy = cell.CenterY - th * 4;

        sheet.Arc(cx, cy, outer, 90, 270);
        sheet.Arc(cx, cy, inner, 90, 270);
        sheet.Line(cx, cy + inner, cx, cy + outer);
        sheet.Line(cx, cy - outer, cx, cy - inner);
        sheet.VerticalDimension(cx, cy - outer, cx, cy + outer, cx + th * 3);
    }

    private static void DrawClamping(FabricationSheet sheet, SheetRect cell, DamperData d)
    {
        var th = sheet.TextHeight;
        var area = d.ClampFlatLength * d.ClampDepth - Circle(d.ClampHoleDiameter);

        Heading(sheet, cell, "HANDLE CLAMPING", d, d.ClampThickness, 1,
            Weight(area, d.ClampThickness, 1, d.Density));

        var t = d.ClampThickness;
        var x = cell.CenterX - d.ClampWidth / 2.0;
        var y = cell.Y + cell.Height * 0.55;
        var top = y + d.ClampHeight;
        var right = x + d.ClampWidth;

        sheet.Line(x, y, x, top);
        sheet.Line(x, top, right, top);
        sheet.Line(right, top, right, y);
        sheet.Line(right, y, right - t, y);
        sheet.Line(right - t, y, right - t, top - t);
        sheet.Line(right - t, top - t, x + t, top - t);
        sheet.Line(x + t, top - t, x + t, y);
        sheet.Line(x + t, y, x, y);

        sheet.HorizontalDimension(x, top, right, top, top + th * 3);
        sheet.VerticalDimension(x, y, x, top, x - th * 3);
        sheet.ViewLabel("AFTER BENDING", cell.CenterX, y - th * 3);

        var flatX = cell.CenterX - d.ClampFlatLength / 2.0;
        var flatY = cell.Y + cell.Height * 0.20;
        var holeY = flatY + d.ClampDepth * 0.70;

        sheet.Rectangle(flatX, flatY, d.ClampFlatLength, d.ClampDepth);
        sheet.Circle(cell.CenterX, holeY, d.ClampHoleDiameter / 2.0);
        sheet.Arc(cell.CenterX, holeY, d.ClampDepth * 0.45, 225, 315);

        sheet.HorizontalDimension(flatX, flatY, flatX + d.ClampFlatLength, flatY, flatY - th * 3);
        sheet.VerticalDimension(flatX + d.ClampFlatLength, flatY, flatX + d.ClampFlatLength, flatY + d.ClampDepth, flatX + d.ClampFlatLength + th * 3);
        sheet.Note(cell.CenterX, holeY, cell.CenterX + th * 3, flatY + d.ClampDepth + th * 3, $"%%C{F(d.ClampHoleDiameter)}");
        sheet.ViewLabel("BEFORE BENDING", cell.CenterX, flatY - th * 7);
    }

    // ---------------------------------------------------------------- helpers

    private static void Heading(
        FabricationSheet sheet,
        SheetRect cell,
        string name,
        DamperData d,
        double thickness,
        int quantity,
        double weight) =>
        sheet.Heading(cell,
            name,
            $"{d.Material} {F(thickness)} MM THK",
            $"QTY. - {quantity} NOS.",
            $"WT. - {weight:0.00} KG.");

    private static string F(double value) => FabricationSheet.Format(value);

    private static double Circle(double diameter) => Math.PI / 4.0 * diameter * diameter;

    private static double Weight(double areaMm2, double thicknessMm, int quantity, double density) =>
        areaMm2 * thicknessMm * 1e-9 * density * quantity;

    private static double Pick(FabricationPartInput input, string key, double fallback) =>
    input.Sizes.TryGetValue(key, out var v) && double.IsFinite(v) && v > 0 ? v : fallback;

    private static DamperData Calculate(FabricationPartInput input, FabricationRuleSet r)
    {
        var insideDiameter = input.Size(FabricationSizeKeys.InsideDiameter);
        var flangeInner = Pick(input, FabricationSizeKeys.FlangeInner, insideDiameter + r.Number("flange_id_offset"));

        var data = new DamperData
        {
            InsideDiameter = insideDiameter,
            Material = r.Text("material"),
            Density = r.Number("density"),
            Length = r.Number("damper_length"),

            FlangeInner = flangeInner,
            Pcd = Pick(input, FabricationSizeKeys.FlangePcd, flangeInner + r.Number("flange_pcd_offset")),
            FlangeOuter = Pick(input, FabricationSizeKeys.FlangeOuter, flangeInner + r.Number("flange_od_offset")),
            HoleDiameter = Pick(input, FabricationSizeKeys.FlangeHoleDia, r.Number("flange_hole_dia")),
            HoleCount = (int)Math.Round(Pick(input, FabricationSizeKeys.FlangeHoleCount, r.Count("flange_hole_count"))),
            FlangeThickness = r.Number("flange_thickness"),
            FlangeQuantity = r.Count("flange_qty"),

            ScrollThickness = r.Number("scroll_thickness"),
            ScrollHoleDiameter = r.Number("scroll_hole_dia"),
            ScrollLength = Math.PI * (insideDiameter + r.Number("scroll_thickness")),

            FlapDiameter = insideDiameter - r.Number("flap_clearance"),
            FlapThickness = r.Number("flap_thickness"),

            BarDiameter = r.Number("bar_dia"),
            BarLength = insideDiameter + r.Number("bar_extra_length"),

            RestDiameter = insideDiameter - r.Number("rest_dia_clearance"),
            RestWidth = r.Number("rest_width"),
            RestThickness = r.Number("rest_thickness"),
            RestQuantity = r.Count("rest_qty"),

            HandleLength = r.Number("handle_length"),
            HandleWidth = r.Number("handle_width"),
            HandleThickness = r.Number("handle_thickness"),
            HandleHoleDiameter = r.Number("handle_hole_dia"),

            WasherOuter = r.Number("washer_od"),
            WasherInner = r.Number("washer_id"),
            WasherThickness = r.Number("washer_thickness"),
            WasherQuantity = r.Count("washer_qty"),

            PipeDiameter = r.Number("pipe_dia"),
            PipeLength = r.Number("pipe_length"),

            ClampWidth = r.Number("clamp_width"),
            ClampHeight = r.Number("clamp_height"),
            ClampDepth = r.Number("clamp_depth"),
            ClampFlatLength = r.Number("clamp_flat_length"),
            ClampThickness = r.Number("clamp_thickness"),
            ClampHoleDiameter = r.Number("clamp_hole_dia")
        };

        if (data.HoleCount < 2)
        {
            throw new InvalidOperationException("Flange hole count must be at least 2.");
        }

        if (data.FlapDiameter <= 0 || data.RestDiameter / 2.0 <= data.RestWidth)
        {
            throw new InvalidOperationException("Inside diameter is too small for this damper.");
        }

        return data;
    }

    private sealed class DamperData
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

        public double ScrollLength { get; init; }
        public double ScrollThickness { get; init; }
        public double ScrollHoleDiameter { get; init; }

        public double FlapDiameter { get; init; }
        public double FlapThickness { get; init; }

        public double BarDiameter { get; init; }
        public double BarLength { get; init; }

        public double RestDiameter { get; init; }
        public double RestWidth { get; init; }
        public double RestThickness { get; init; }
        public int RestQuantity { get; init; }

        public double HandleLength { get; init; }
        public double HandleWidth { get; init; }
        public double HandleThickness { get; init; }
        public double HandleHoleDiameter { get; init; }

        public double WasherOuter { get; init; }
        public double WasherInner { get; init; }
        public double WasherThickness { get; init; }
        public int WasherQuantity { get; init; }

        public double PipeDiameter { get; init; }
        public double PipeLength { get; init; }

        public double ClampWidth { get; init; }
        public double ClampHeight { get; init; }
        public double ClampDepth { get; init; }
        public double ClampFlatLength { get; init; }
        public double ClampThickness { get; init; }
        public double ClampHoleDiameter { get; init; }
    }
}