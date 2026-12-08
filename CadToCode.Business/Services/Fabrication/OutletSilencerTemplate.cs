using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;

namespace CadToCode.Business.Services.Fabrication;

public sealed class OutletSilencerTemplate : IPartDrawingTemplate
{
    private static readonly string[] SizeKeys = { FabricationSizeKeys.InsideDiameter };

    public string DrawingCode => FabricationDrawingCodes.OutletSilencer;

    public string Title => "OUTLET SILENCER DRG";

    public IReadOnlyList<string> RequiredSizeKeys => SizeKeys;

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var d = Calculate(input, rules);

        var width = Math.Max(d.FlangeOuter * 9.0, d.ShellLength * 2.9);
        var sheet = new FabricationSheet(width);
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var leftWidth = area.Width * 0.22;
        var rightX = area.X + leftWidth;
        var rightWidth = area.Width - leftWidth;
        var row1 = area.Height * 0.36;
        var row2 = area.Height * 0.33;
        var row3 = area.Height - row1 - row2;
        var y1 = area.Top - row1;
        var y2 = y1 - row2;

        var assembly = sheet.Cell(area.X, area.Y, leftWidth, area.Height);

        var flange = sheet.Cell(rightX, y1, rightWidth * 0.27, row1);
        var shell = sheet.Cell(rightX + rightWidth * 0.27, y1, rightWidth * 0.73, row1);

        var ring = sheet.Cell(rightX, y2 + row2 / 2.0, rightWidth * 0.35, row2 / 2.0);
        var podRing = sheet.Cell(rightX, y2, rightWidth * 0.35, row2 / 2.0);
        var outerSheet = sheet.Cell(rightX + rightWidth * 0.35, y2, rightWidth * 0.37, row2);
        var innerSheet = sheet.Cell(rightX + rightWidth * 0.72, y2, rightWidth * 0.28, row2);

        var cone1 = sheet.Cell(rightX, area.Y, rightWidth * 0.17, row3);
        var cone2 = sheet.Cell(rightX + rightWidth * 0.17, area.Y, rightWidth * 0.17, row3);
        var plate1 = sheet.Cell(rightX + rightWidth * 0.34, area.Y, rightWidth * 0.12, row3);
        var plate2 = sheet.Cell(rightX + rightWidth * 0.46, area.Y, rightWidth * 0.12, row3);
        var stiffener = sheet.Cell(rightX + rightWidth * 0.58, area.Y, rightWidth * 0.42, row3);

        DrawAssembly(sheet, assembly, d);
        DrawFlange(sheet, flange, d);
        DrawPlateStrip(sheet, shell, d, "SCROLL", d.ShellThickness, 1, d.ShellLength, d.ShellHeight);
        DrawPlateStrip(sheet, ring, d, "SCROLL", d.RingThickness, d.RingQuantity, d.RingLength, d.RingWidth);
        DrawPlateStrip(sheet, podRing, d, "SCROLL", d.PodThickness, d.PodRingQuantity, d.PodRingLength, d.RingWidth);
        DrawPerforated(sheet, outerSheet, d, d.OuterSheetLength, d.OuterSheetHeight, d.OuterSolidFraction);
        DrawPerforated(sheet, innerSheet, d, d.InnerSheetLength, d.InnerSheetHeight, d.InnerSolidFraction);
        DrawCone(sheet, cone1, d, "CONE 1", d.ConeHeight1, false);
        DrawCone(sheet, cone2, d, "CONE 2", d.ConeHeight2, true);
        DrawDisc(sheet, plate1, d, "PLATE 1");
        DrawDisc(sheet, plate2, d, "PLATE 2");
        DrawStiffener(sheet, stiffener, d);

        return sheet.Document;
    }

    // --------------------------------------------------------------- assembly

    private static void DrawAssembly(FabricationSheet sheet, SheetRect cell, SilencerData d)
    {
        var th = sheet.TextHeight;
        var rockwool = Disc(d.ShellDiameter) - Disc(d.OuterSheetDiameter);
        var rockwoolWeight = rockwool * d.ShellHeight * 1e-9 * d.RockwoolDensity;

        sheet.Heading(cell, "ASSY. DRG.", $"ROCKWOOL - {rockwoolWeight:0.0} KG.");

        var cx = cell.CenterX;
        var topY = cell.Y + cell.Height * 0.74;
        var outer = d.FlangeOuter / 2.0;
        var reach = outer + th * 3;

        sheet.Circle(cx, topY, outer);
        sheet.Circle(cx, topY, d.FlangeInner / 2.0);
        sheet.Circle(cx, topY, d.PodDiameter / 2.0);
        sheet.BoltCircle(cx, topY, d.Pcd, d.HoleDiameter, d.HoleCount);
        sheet.CenterMarks(cx, topY, outer);
        FlangeCallouts(sheet, cx, topY, reach, d);
        sheet.ViewLabel("TOP VIEW", cx, topY - outer - th * 5);

        DrawSection(sheet, cx, cell.Y + cell.Height * 0.30, d);
    }

    private static void DrawSection(FabricationSheet sheet, double cx, double cy, SilencerData d)
    {
        var th = sheet.TextHeight;
        var outer = d.FlangeOuter / 2.0;
        var shell = d.ShellDiameter / 2.0;
        var bore = d.OuterSheetDiameter / 2.0;
        var pod = d.PodDiameter / 2.0;
        var tip = d.ConeTipDiameter / 2.0;
        var half = d.Length / 2.0;
        var bottom = cy - half;
        var top = cy + half;

        sheet.Rectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.Rectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, top - d.FlangeThickness, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - outer, bottom, d.FlangeOuter, d.FlangeThickness);
        sheet.HatchRectangle(cx - shell, bottom + d.FlangeThickness, shell - bore,
            d.Length - 2.0 * d.FlangeThickness, 45.0, th * 1.5);
        sheet.HatchRectangle(cx + bore, bottom + d.FlangeThickness, shell - bore,
            d.Length - 2.0 * d.FlangeThickness, 45.0, th * 1.5);
        foreach (var side in new[] { -1.0, 1.0 })
        {
            sheet.Line(cx + side * shell, bottom, cx + side * shell, top);
            sheet.Line(cx + side * bore, bottom, cx + side * bore, top);
        }

        var podHalf = d.PodLength / 2.0;
        sheet.Line(cx - pod, cy - podHalf, cx - pod, cy + podHalf);
        sheet.Line(cx + pod, cy - podHalf, cx + pod, cy + podHalf);
        sheet.Line(cx - pod, cy + podHalf, cx - tip, cy + podHalf + d.ConeHeight1);
        sheet.Line(cx + pod, cy + podHalf, cx + tip, cy + podHalf + d.ConeHeight1);
        sheet.Line(cx - tip, cy + podHalf + d.ConeHeight1, cx + tip, cy + podHalf + d.ConeHeight1);
        sheet.Line(cx - pod, cy - podHalf, cx - tip, cy - podHalf - d.ConeHeight2);
        sheet.Line(cx + pod, cy - podHalf, cx + tip, cy - podHalf - d.ConeHeight2);
        sheet.Line(cx - tip, cy - podHalf - d.ConeHeight2, cx + tip, cy - podHalf - d.ConeHeight2);
        sheet.CenterLine(cx, bottom - th * 2, cx, top + th * 2);

        var inside = d.InsideDiameter / 2.0;
        sheet.HorizontalDimension(cx - inside, top, cx + inside, top, top + th * 3, "I/S %%C<>");
        sheet.HorizontalDimension(cx - outer, top, cx + outer, top, top + th * 6);
        sheet.VerticalDimension(cx - outer, bottom + d.FlangeThickness, cx - outer, top - d.FlangeThickness, cx - outer - th * 3);
        sheet.VerticalDimension(cx - outer, bottom, cx - outer, top, cx - outer - th * 6);

        sheet.Note((shell + bore) / 2.0 + cx, cy, cx + outer + th, cy + th * 3, "ROCK WOOL");
        sheet.Note(cx + bore, cy - half / 2.0, cx + outer + th, cy - half / 2.0, "PERFORATED", "SHEET");
        sheet.ViewLabel("FRONT VIEW", cx, bottom - th * 5);
    }

    private static void FlangeCallouts(FabricationSheet sheet, double cx, double cy, double reach, SilencerData d)
    {
        sheet.DiameterCallout(cx, cy, d.FlangeOuter, 40, reach);
        sheet.DiameterCallout(cx, cy, d.Pcd, 10, reach);
        sheet.DiameterCallout(cx, cy, d.FlangeInner, -25, reach);
        sheet.Note(cx, cy + d.Pcd / 2.0, cx - reach, cy + reach,
            $"{d.HoleCount} HOLES, %%C{F(d.HoleDiameter)}");
    }

    // ------------------------------------------------------------------ parts

    private static void DrawFlange(FabricationSheet sheet, SheetRect cell, SilencerData d)
    {
        var th = sheet.TextHeight;
        var area = Disc(d.FlangeOuter) - Disc(d.FlangeInner) - d.HoleCount * Disc(d.HoleDiameter);

        Heading(sheet, cell, "FLANGE", d.Material, d.FlangeThickness, d.FlangeQuantity,
            Weight(area, d.FlangeThickness, d.FlangeQuantity, d.Density));

        var cx = cell.CenterX;
        var cy = cell.CenterY - th * 3;
        var outer = d.FlangeOuter / 2.0;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.FlangeInner / 2.0);
        sheet.BoltCircle(cx, cy, d.Pcd, d.HoleDiameter, d.HoleCount);
        sheet.CenterMarks(cx, cy, outer);
        FlangeCallouts(sheet, cx, cy, outer + th * 3, d);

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
    }

    private static void DrawPlateStrip(
        FabricationSheet sheet,
        SheetRect cell,
        SilencerData d,
        string name,
        double thickness,
        int quantity,
        double length,
        double height)
    {
        var th = sheet.TextHeight;

        Heading(sheet, cell, name, d.Material, thickness, quantity,
            Weight(length * height, thickness, quantity, d.Density));

        var x = cell.CenterX - length / 2.0;
        var y = cell.Y + Math.Max(th * 5, (cell.Height - height) / 2.0 - th * 3);

        sheet.Rectangle(x, y, length, height);
        sheet.HorizontalDimension(x, y, x + length, y, y - th * 3);
        sheet.VerticalDimension(x + length, y, x + length, y + height, x + length + th * 3);
    }

    private static void DrawPerforated(
        FabricationSheet sheet,
        SheetRect cell,
        SilencerData d,
        double length,
        double height,
        double solidFraction)
    {
        var th = sheet.TextHeight;
        var weight = Weight(length * height * solidFraction, d.SheetThickness, 1, d.Density);

        sheet.Heading(cell,
            $"PERFORATED SHEET (HOLES %%C{F(d.PerforationDiameter)})",
            $"{d.Material} {F(d.SheetThickness)} MM THK",
            "QTY. - 1 NO.",
            $"WT. - {weight:0.0} KG.");

        var x = cell.CenterX - length / 2.0;
        var y = cell.Y + th * 6;

        sheet.Rectangle(x, y, length, height);

        var holeRadius = d.PerforationDiameter / 2.0;
        var holeX = x + d.PerforationDiameter * 3.0;

        sheet.Circle(holeX, y + height * 0.1, holeRadius);
        sheet.Circle(holeX, y + height * 0.5, holeRadius);
        sheet.Circle(holeX, y + height * 0.9, holeRadius);

        sheet.Text($"HOLES %%C{F(d.PerforationDiameter)} (PATTERN SHOWN PARTIALLY)", x, y + height + th * 1.5);

        sheet.HorizontalDimension(x, y, x + length, y, y - th * 3);
        sheet.VerticalDimension(x, y, x, y + height, x - th * 3);
        sheet.DiameterDimension(holeX, y + height * 0.5, holeRadius, 0.0, $"%%C{F(d.PerforationDiameter)}");
        sheet.VerticalDimension(holeX, y + height * 0.1, holeX, y + height * 0.5, x + length + th * 3);
        sheet.HorizontalDimension(x, y + height * 0.9, holeX, y + height * 0.9, y + height + th * 4);
    }

    private static void DrawCone(
        FabricationSheet sheet,
        SheetRect cell,
        SilencerData d,
        string name,
        double height,
        bool inverted)
    {
        var th = sheet.TextHeight;
        var big = d.PodDiameter / 2.0;
        var small = d.ConeTipDiameter / 2.0;
        var slant = Math.Sqrt((big - small) * (big - small) + height * height);
        var outerRadius = slant * big / (big - small);
        var innerRadius = outerRadius - slant;
        var angle = 360.0 * big / outerRadius;
        var area = Math.PI * (big + small) * slant;

        Heading(sheet, cell, name, d.Material, d.PodThickness, 1,
            Weight(area, d.PodThickness, 1, d.Density));

        var cx = cell.CenterX;
        var y = cell.Y + cell.Height * 0.55;
        var bottomHalf = inverted ? small : big;
        var topHalf = inverted ? big : small;

        sheet.Line(cx - bottomHalf, y, cx + bottomHalf, y);
        sheet.Line(cx + bottomHalf, y, cx + topHalf, y + height);
        sheet.Line(cx + topHalf, y + height, cx - topHalf, y + height);
        sheet.Line(cx - topHalf, y + height, cx - bottomHalf, y);
        sheet.HorizontalDimension(cx - topHalf, y + height, cx + topHalf, y + height, y + height + th * 3);
        sheet.HorizontalDimension(cx - bottomHalf, y, cx + bottomHalf, y, y - th * 3);
        sheet.VerticalDimension(cx - bottomHalf, y, cx - topHalf, y + height, cx - big - th * 3);

        var cy = cell.Y + cell.Height * 0.24;
        var start = 90.0 - angle / 2.0;
        var end = 90.0 + angle / 2.0;
        var startRad = start * Math.PI / 180.0;
        var endRad = end * Math.PI / 180.0;

        sheet.Arc(cx, cy, outerRadius, start, end);
        sheet.Arc(cx, cy, innerRadius, start, end);

        foreach (var radians in new[] { startRad, endRad })
        {
            sheet.Line(
                cx + innerRadius * Math.Cos(radians), cy + innerRadius * Math.Sin(radians),
                cx + outerRadius * Math.Cos(radians), cy + outerRadius * Math.Sin(radians));
        }

        sheet.Text($"R{F(outerRadius)}  R{F(innerRadius)}  {F(angle)}%%D", cell.X + th, cell.Y + th * 1.5);
    }

    private static void DrawDisc(FabricationSheet sheet, SheetRect cell, SilencerData d, string name)
    {
        var th = sheet.TextHeight;

        Heading(sheet, cell, name, d.Material, d.PodThickness, 1,
            Weight(Disc(d.DiscDiameter), d.PodThickness, 1, d.Density));

        var cx = cell.CenterX - th * 3;
        var cy = cell.CenterY - th * 4;
        var radius = d.DiscDiameter / 2.0;

        sheet.Circle(cx, cy, radius);
        sheet.CenterMarks(cx, cy, radius);
        sheet.DiameterCallout(cx, cy, d.DiscDiameter, -45, radius + th * 2);
    }

    private static void DrawStiffener(FabricationSheet sheet, SheetRect cell, SilencerData d)
    {
        var th = sheet.TextHeight;
        var length = d.StiffenerLength;
        var width = d.RingWidth;
        var tabs = 3 * d.TabWidth * d.TabHeight;
        var weight = Weight(length * width, d.StiffenerThickness, 1, d.Density)
                     + Weight(length * width + tabs, d.StiffenerThickness, 2, d.Density);

        sheet.Heading(cell,
            "INLET STIFFENER",
            $"{d.Material} {F(d.StiffenerThickness)} MM THK",
            "QTY. - 1+2 NOS.",
            $"WT. - {weight:0.0} KG.");

        var x = cell.CenterX - length / 2.0;
        var upper = cell.Y + cell.Height * 0.48;
        var lower = cell.Y + cell.Height * 0.18;

        sheet.Line(x, upper + width, x + length, upper + width);
        sheet.Line(x, upper, x, upper + width);
        sheet.Line(x + length, upper, x + length, upper + width);

        var previous = x;

        for (var i = 0; i < 3; i++)
        {
            var left = x + length * (0.17 + 0.33 * i) - d.TabWidth / 2.0;
            var right = left + d.TabWidth;

            sheet.Line(previous, upper, left, upper);
            sheet.Line(left, upper, left, upper - d.TabHeight);
            sheet.Line(left, upper - d.TabHeight, right, upper - d.TabHeight);
            sheet.Line(right, upper - d.TabHeight, right, upper);
            previous = right;
        }

        sheet.Line(previous, upper, x + length, upper);
        sheet.HorizontalDimension(x, upper + width, x + length, upper + width, upper + width + th * 3);
        sheet.VerticalDimension(x + length, upper, x + length, upper + width, x + length + th * 3);
        sheet.ViewLabel("QTY - 2 NOS", cell.CenterX, upper - d.TabHeight - th * 3);

        sheet.Rectangle(x, lower, length, width);
        sheet.HorizontalDimension(x, lower, x + length, lower, lower - th * 3);
        sheet.VerticalDimension(x + length, lower, x + length, lower + width, x + length + th * 3);
        sheet.ViewLabel("QTY - 1 NO", cell.CenterX, lower - th * 6);
    }

    // ---------------------------------------------------------------- helpers

    private static void Heading(
        FabricationSheet sheet,
        SheetRect cell,
        string name,
        string material,
        double thickness,
        int quantity,
        double weight) =>
        sheet.Heading(cell,
            name,
            $"{material} {F(thickness)} MM THK",
            $"QTY. - {quantity} NOS.",
            $"WT. - {weight:0.0} KG.");

    private static string F(double value) => FabricationSheet.Format(value);

    private static double Disc(double diameter) => Math.PI / 4.0 * diameter * diameter;

    private static double Weight(double areaMm2, double thicknessMm, int quantity, double density) =>
        areaMm2 * thicknessMm * 1e-9 * density * quantity;

    private static double Pick(FabricationPartInput input, string key, double fallback) =>
    input.Sizes.TryGetValue(key, out var v) && double.IsFinite(v) && v > 0 ? v : fallback;

    private static SilencerData Calculate(FabricationPartInput input, FabricationRuleSet r)
    {
        var insideDiameter = input.Size(FabricationSizeKeys.InsideDiameter); var shellDiameter = insideDiameter + r.Number("shell_dia_offset");
        var outerSheetDiameter = insideDiameter + r.Number("outer_sheet_dia_offset");
        var podDiameter = insideDiameter * r.Number("pod_dia_ratio");

        var data = new SilencerData
        {
            InsideDiameter = insideDiameter,
            Material = r.Text("material"),
            Density = r.Number("density"),
            RockwoolDensity = r.Number("rockwool_density"),
            Length = r.Number("assembly_length"),

            FlangeInner = Pick(input, FabricationSizeKeys.FlangeInner, insideDiameter + r.Number("flange_id_offset")),
            Pcd = Pick(input, FabricationSizeKeys.FlangePcd, insideDiameter + r.Number("flange_pcd_offset")),
            FlangeOuter = Pick(input, FabricationSizeKeys.FlangeOuter, insideDiameter + r.Number("flange_od_offset")),
            HoleDiameter = Pick(input, FabricationSizeKeys.FlangeHoleDia, r.Number("flange_hole_dia")),
            HoleCount = (int)Math.Round(Pick(input, FabricationSizeKeys.FlangeHoleCount, r.Count("flange_hole_count"))),
            FlangeThickness = r.Number("flange_thickness"),
            FlangeQuantity = r.Count("flange_qty"),

            ShellDiameter = shellDiameter,
            ShellLength = Math.PI * shellDiameter,
            ShellThickness = r.Number("shell_thickness"),
            ShellHeight = r.Number("assembly_length") - 2 * r.Number("flange_thickness"),

            RingLength = Math.PI * insideDiameter,
            RingWidth = r.Number("ring_width"),
            RingThickness = r.Number("ring_thickness"),
            RingQuantity = r.Count("ring_qty"),

            PodDiameter = podDiameter,
            PodRingLength = Math.PI * (podDiameter - 1),
            PodRingQuantity = r.Count("pod_ring_qty"),
            PodThickness = r.Number("pod_thickness"),
            PodLength = r.Number("pod_length"),
            ConeTipDiameter = r.Number("cone_tip_dia"),
            ConeHeight1 = r.Number("cone1_height"),
            ConeHeight2 = r.Number("cone2_height"),
            DiscDiameter = r.Number("disc_dia"),

            SheetThickness = r.Number("perforated_thickness"),
            PerforationDiameter = r.Number("perforation_dia"),
            OuterSheetDiameter = outerSheetDiameter,
            OuterSheetLength = Math.PI * outerSheetDiameter,
            OuterSheetHeight = r.Number("outer_sheet_height"),
            OuterSolidFraction = r.Number("outer_solid_fraction"),
            InnerSheetLength = Math.PI * (insideDiameter + r.Number("inner_sheet_dia_offset")),
            InnerSheetHeight = r.Number("inner_sheet_height"),
            InnerSolidFraction = r.Number("inner_solid_fraction"),

            StiffenerThickness = r.Number("stiffener_thickness"),
            StiffenerLength = Math.PI * (insideDiameter + r.Number("stiffener_thickness")),
            TabWidth = r.Number("stiffener_tab_width"),
            TabHeight = r.Number("stiffener_tab_height")
        };

        if (data.HoleCount < 2)
        {
            throw new InvalidOperationException("Flange hole count must be at least 2.");
        }

        if (data.PodDiameter <= data.ConeTipDiameter || data.InnerSheetLength <= 0)
        {
            throw new InvalidOperationException("Inside diameter is too small for this silencer.");
        }

        return data;
    }

    private sealed class SilencerData
    {
        public double InsideDiameter { get; init; }
        public string Material { get; init; } = string.Empty;
        public double Density { get; init; }
        public double RockwoolDensity { get; init; }
        public double Length { get; init; }

        public double FlangeInner { get; init; }
        public double Pcd { get; init; }
        public double FlangeOuter { get; init; }
        public double HoleDiameter { get; init; }
        public int HoleCount { get; init; }
        public double FlangeThickness { get; init; }
        public int FlangeQuantity { get; init; }

        public double ShellDiameter { get; init; }
        public double ShellLength { get; init; }
        public double ShellThickness { get; init; }
        public double ShellHeight { get; init; }

        public double RingLength { get; init; }
        public double RingWidth { get; init; }
        public double RingThickness { get; init; }
        public int RingQuantity { get; init; }

        public double PodDiameter { get; init; }
        public double PodRingLength { get; init; }
        public int PodRingQuantity { get; init; }
        public double PodThickness { get; init; }
        public double PodLength { get; init; }
        public double ConeTipDiameter { get; init; }
        public double ConeHeight1 { get; init; }
        public double ConeHeight2 { get; init; }
        public double DiscDiameter { get; init; }

        public double SheetThickness { get; init; }
        public double PerforationDiameter { get; init; }
        public double OuterSheetDiameter { get; init; }
        public double OuterSheetLength { get; init; }
        public double OuterSheetHeight { get; init; }
        public double OuterSolidFraction { get; init; }
        public double InnerSheetLength { get; init; }
        public double InnerSheetHeight { get; init; }
        public double InnerSolidFraction { get; init; }

        public double StiffenerThickness { get; init; }
        public double StiffenerLength { get; init; }
        public double TabWidth { get; init; }
        public double TabHeight { get; init; }
    }
}