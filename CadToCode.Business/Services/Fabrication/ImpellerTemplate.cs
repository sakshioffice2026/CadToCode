using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;

namespace CadToCode.Business.Services.Fabrication;

public sealed class ImpellerTemplate : IPartDrawingTemplate
{
    public string DrawingCode => FabricationDrawingCodes.Impeller;

    public string Title => "IMPELLER";

    public IReadOnlyList<string> RequiredSizeKeys => new[] { FabricationSizeKeys.ImpellerOuterDiameter };

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var d = Calculate(rules, input.Size(FabricationSizeKeys.ImpellerOuterDiameter));

        var sheet = new FabricationSheet(d.OuterDiameter * 5.2);
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var row1 = area.Height * 0.60;
        var row2 = area.Height - row1;
        var y1 = area.Top - row1;
        var w = area.Width;

        var front = sheet.Cell(area.X, y1, w * 0.16, row1);
        var inlet = sheet.Cell(area.X + w * 0.16, y1, w * 0.28, row1);
        var back = sheet.Cell(area.X + w * 0.44, y1, w * 0.28, row1);
        var shroud = sheet.Cell(area.X + w * 0.72, y1, w * 0.28, row1);

        var ring = sheet.Cell(area.X, area.Y, w * 0.40, row2);
        var washer = sheet.Cell(area.X + w * 0.40, area.Y, w * 0.20, row2);
        var strip = sheet.Cell(area.X + w * 0.60, area.Y, w * 0.20, row2);
        var blade = sheet.Cell(area.X + w * 0.80, area.Y, w * 0.20, row2);

        DrawFrontView(sheet, front, d);
        DrawInletView(sheet, inlet, d);
        DrawBackPlate(sheet, back, d);
        DrawShroud(sheet, shroud, d);
        DrawStiffenerRing(sheet, ring, d);
        DrawWasher(sheet, washer, d);
        DrawLockStrip(sheet, strip, d);
        DrawBlade(sheet, blade, d);

        return sheet.Document;
    }

    // --------------------------------------------------------------- assembly

    private static void DrawFrontView(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var cx = cell.CenterX - d.RootWidth / 2.0;
        var cy = cell.CenterY;
        var outer = d.OuterDiameter / 2.0;
        var inlet = d.InletDiameter / 2.0;
        var face = cx + d.BackThickness;

        sheet.Rectangle(cx, cy - outer, d.BackThickness, d.OuterDiameter);
        sheet.HatchRectangle(cx, cy - outer, d.BackThickness, d.OuterDiameter);
        foreach (var side in new[] { 1.0, -1.0 })
        {
            var tipY = cy + side * outer;
            var eyeY = cy + side * inlet;
            var tipX = face + d.TipWidth;
            var eyeX = face + d.RootWidth;

            sheet.Line(face, tipY, tipX, tipY);
            sheet.Line(tipX, tipY, eyeX, eyeY);
            sheet.Line(tipX + d.ShroudThickness, tipY, eyeX + d.ShroudThickness, eyeY);
            sheet.Line(tipX, tipY, tipX + d.ShroudThickness, tipY);
            sheet.Rectangle(eyeX, side > 0 ? eyeY : eyeY - d.RingThickness, d.RingWidth, d.RingThickness);
            sheet.HatchRectangle(eyeX, side > 0 ? eyeY : eyeY - d.RingThickness, d.RingWidth, d.RingThickness);
            sheet.HatchPolygon(new List<Vector2>
            {
                new(tipX, tipY),
                new(tipX + d.ShroudThickness, tipY),
                new(eyeX + d.ShroudThickness, eyeY),
                new(eyeX, eyeY)
            });
        }

        var hub = d.WasherOuter / 2.0;
        sheet.Rectangle(cx - d.RootWidth * 0.6, cy - hub, d.RootWidth * 0.6, d.WasherOuter);
        sheet.HatchRectangle(cx - d.RootWidth * 0.6, cy - hub, d.RootWidth * 0.6, d.WasherOuter);
        sheet.CenterLine(cx - d.RootWidth - th * 2, cy, face + d.RootWidth + th * 4, cy);

        sheet.VerticalDimension(cx, cy - outer, cx, cy + outer, cx - d.RootWidth - th * 3, "%%C<>");
        sheet.VerticalDimension(face + d.RootWidth, cy - inlet, face + d.RootWidth, cy + inlet,
            face + d.RootWidth + th * 5, "%%C<>");
        sheet.HorizontalDimension(face, cy + outer, face + d.TipWidth, cy + outer, cy + outer + th * 3);
        sheet.HorizontalDimension(face, cy - inlet, face + d.RootWidth, cy - inlet, cy - outer - th * 3);
        sheet.HorizontalDimension(cx, cy + outer, face, cy + outer, cy + outer + th * 6);
        sheet.HorizontalDimension(cx - d.RootWidth * 0.6, cy - hub, cx, cy - hub, cy - outer - th * 6);
        sheet.ViewLabel("FRONT VIEW", cell.CenterX, cy - outer - th * 8);
    }

    private static void DrawInletView(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var cx = cell.CenterX;
        var cy = cell.CenterY;
        var outer = d.OuterDiameter / 2.0;

        sheet.UnderlinedText($"NUMBER OF BLADES = {d.BladeCount}", cx, cell.Top - th * 3, 1.2, true);
        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.InletDiameter / 2.0);
        sheet.Circle(cx, cy, d.WasherOuter / 2.0);
        sheet.CenterMarks(cx, cy, outer);
        DrawBladeTraces(sheet, cx, cy, d);

        sheet.DiameterCallout(cx, cy, d.OuterDiameter, 45, outer + th * 3);
        sheet.ViewLabel("INLET SIDE VIEW", cx, cy - outer - th * 5);
        sheet.DiameterCallout(cx, cy, d.InletDiameter, 225, outer + th);
        sheet.DiameterCallout(cx, cy, d.WasherOuter, 135, outer + th);
        sheet.Text(d.BalanceNote, cell.X + th, cell.Y + th * 3);
        sheet.Text("BLADE FULLY WELDED TO BACK PLATE AND SHROUD ALL ROUND", cell.X + th, cell.Y + th);
    }

    // ------------------------------------------------------------------ plates

    private static void DrawBackPlate(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var area = Disc(d.OuterDiameter) - Disc(d.BackBoreDiameter);

        Heading(sheet, cell, "BACK PLATE", d, d.BackThickness, 1,
            Weight(area, d.BackThickness, 1, d.Density));

        var cx = cell.CenterX;
        var cy = cell.CenterY - th * 3;
        var outer = d.OuterDiameter / 2.0;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.BackBoreDiameter / 2.0);
        sheet.BoltCircle(cx, cy, d.HubPcd, d.HubHoleDiameter, d.HubHoleCount);
        sheet.CenterMarks(cx, cy, outer);
        DrawBladeTraces(sheet, cx, cy, d);

        sheet.DiameterCallout(cx, cy, d.OuterDiameter, 45, outer + th * 3);
        sheet.DiameterCallout(cx, cy, d.BackBoreDiameter, 225, outer + th);
        sheet.Note(cx, cy + d.HubPcd / 2.0, cx - outer, cy + outer + th * 2,
            $"{d.HubHoleCount} HOLES %%C{F(d.HubHoleDiameter)} ON PCD %%C{F(d.HubPcd)}");
        sheet.DiameterCallout(cx, cy, d.HubPcd, 315, outer + th);
        var holeAngle = 180.0 / d.HubHoleCount;
        var holeRad = holeAngle * Math.PI / 180.0;
        sheet.DiameterDimension(
            cx + d.HubPcd / 2.0 * Math.Cos(holeRad),
            cy + d.HubPcd / 2.0 * Math.Sin(holeRad),
            d.HubHoleDiameter / 2.0,
            holeAngle + 90.0); sheet.DiameterDimension(cx, cy + d.HubPcd / 2.0, d.HubHoleDiameter / 2.0, 70);
    }

    private static void DrawShroud(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var area = Disc(d.OuterDiameter) - Disc(d.InletDiameter);

        Heading(sheet, cell, "SHROUD", d, d.ShroudThickness, 1,
            Weight(area, d.ShroudThickness, 1, d.Density));

        var cx = cell.CenterX;
        var cy = cell.CenterY - th * 3;
        var outer = d.OuterDiameter / 2.0;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.InletDiameter / 2.0);
        sheet.CenterMarks(cx, cy, outer);
        DrawBladeTraces(sheet, cx, cy, d);

        sheet.DiameterCallout(cx, cy, d.OuterDiameter, 45, outer + th * 3);
        sheet.DiameterCallout(cx, cy, d.InletDiameter, 225, outer + th);
    }

    private static void DrawBladeTraces(FabricationSheet sheet, double cx, double cy, ImpellerData d)
    {
        var inner = d.InletDiameter / 2.0;
        var outer = d.OuterDiameter / 2.0;

        for (var i = 0; i < d.BladeCount; i++)
        {
            var start = 2.0 * Math.PI * i / d.BladeCount;
            var end = start + d.WrapAngle * Math.PI / 180.0;

            var x1 = inner * Math.Cos(start);
            var y1 = inner * Math.Sin(start);
            var x2 = outer * Math.Cos(end);
            var y2 = outer * Math.Sin(end);

            var dx = x2 - x1;
            var dy = y2 - y1;
            var chord = Math.Sqrt(dx * dx + dy * dy);
            var radius = Math.Max(d.BladeRadius, chord / 2.0 * 1.01);
            var height = Math.Sqrt(radius * radius - chord * chord / 4.0);

            var ax = (x1 + x2) / 2.0 - dy / chord * height;
            var ay = (y1 + y2) / 2.0 + dx / chord * height;

            var from = Math.Atan2(y1 - ay, x1 - ax) * 180.0 / Math.PI;
            var to = Math.Atan2(y2 - ay, x2 - ax) * 180.0 / Math.PI;

            sheet.Arc(cx + ax, cy + ay, radius, Normalize(from), Normalize(to));
        }
    }

    // ------------------------------------------------------------ small parts

    private static void DrawStiffenerRing(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;

        Heading(sheet, cell, "STIFFENER RING AT SHROUD", d, d.RingThickness, 1,
            Weight(d.RingLength * d.RingWidth, d.RingThickness, 1, d.Density));

        var x = cell.CenterX - d.RingLength / 2.0;
        var y = cell.CenterY - th * 4;

        sheet.Rectangle(x, y, d.RingLength, d.RingWidth);
        sheet.HorizontalDimension(x, y, x + d.RingLength, y, y - th * 3);
        sheet.VerticalDimension(x, y, x, y + d.RingWidth, x - th * 3);
    }

    private static void DrawWasher(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var area = Disc(d.WasherOuter) - Disc(d.WasherBore) - 2 * Disc(d.WasherHole);

        Heading(sheet, cell, "WASHER", d, d.WasherThickness, 1,
            Weight(area, d.WasherThickness, 1, d.Density));

        var cx = cell.CenterX;
        var cy = cell.CenterY - th * 4;
        var outer = d.WasherOuter / 2.0;
        var half = d.WasherPcd / 2.0;

        sheet.Circle(cx, cy, outer);
        sheet.Circle(cx, cy, d.WasherBore / 2.0);
        sheet.Circle(cx - half, cy, d.WasherHole / 2.0);
        sheet.Circle(cx + half, cy, d.WasherHole / 2.0);
        sheet.CenterMarks(cx, cy, outer);
        sheet.DiameterDimension(cx + half, cy, d.WasherHole / 2.0, 45);
        sheet.HorizontalDimension(cx - half, cy, cx + half, cy, cy + outer + th * 3);
        sheet.DiameterCallout(cx, cy, d.WasherOuter, 40, outer + th * 3);
        sheet.DiameterCallout(cx, cy, d.WasherBore, -50, outer + th * 3);
        sheet.Note(cx - half, cy, cx - outer - th * 4, cy - outer - th * 2, $"2 HOLES %%C{F(d.WasherHole)}");
    }

    private static void DrawLockStrip(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var area = d.StripLength * d.StripWidth - 2 * Disc(d.WasherHole);

        sheet.Heading(cell,
            "HUB LOCK STRIP",
            $"{d.Material} {F(d.StripThickness)} MM THK",
            "QTY. - 1 NO.",
            $"WT. - {Weight(area, d.StripThickness, 1, d.Density):0.00} KG.");

        var x = cell.CenterX - d.StripLength / 2.0;
        var y = cell.CenterY - th * 4;
        var middle = y + d.StripWidth / 2.0;
        var left = cell.CenterX - d.WasherPcd / 2.0;
        var right = cell.CenterX + d.WasherPcd / 2.0;

        sheet.Rectangle(x, y, d.StripLength, d.StripWidth);
        sheet.Circle(left, middle, d.WasherHole / 2.0);
        sheet.Circle(right, middle, d.WasherHole / 2.0);
        sheet.DiameterDimension(left, middle, d.WasherHole / 2.0, 135, $"2 HOLES %%C{F(d.WasherHole)}");
        sheet.HorizontalDimension(left, middle, right, middle, y + d.StripWidth + th * 3);
        sheet.HorizontalDimension(x, y, x + d.StripLength, y, y - th * 3);
        sheet.VerticalDimension(x + d.StripLength, y, x + d.StripLength, y + d.StripWidth, x + d.StripLength + th * 3);
    }

    private static void DrawBlade(FabricationSheet sheet, SheetRect cell, ImpellerData d)
    {
        var th = sheet.TextHeight;
        var area = d.BladeLength * (d.RootWidth + d.TipWidth) / 2.0 * d.BladeWeightFactor;

        Heading(sheet, cell, "BLADE", d, d.BladeThickness, d.BladeCount,
            Weight(area, d.BladeThickness, d.BladeCount, d.Density));

        var x = cell.CenterX - d.RootWidth / 2.0;
        var y = cell.CenterY - d.BladeLength / 2.0 - th * 3;
        var top = y + d.BladeLength;

        sheet.Line(x, y, x, top);
        sheet.Line(x, y, x + d.RootWidth, y);
        sheet.Line(x + d.RootWidth, y, x + d.TipWidth, top);
        sheet.Line(x + d.TipWidth, top, x, top);

        sheet.VerticalDimension(x, y, x, top, x - th * 3);
        sheet.HorizontalDimension(x, y, x + d.RootWidth, y, y - th * 3);
        sheet.HorizontalDimension(x, top, x + d.TipWidth, top, top + th * 3);
        sheet.Text($"ROLL TO R{F(d.BladeRadius)}", x, y - th * 7);
    }

    // ---------------------------------------------------------------- helpers

    private static void Heading(
        FabricationSheet sheet,
        SheetRect cell,
        string name,
        ImpellerData d,
        double thickness,
        int quantity,
        double weight) =>
        sheet.Heading(cell,
            name,
            $"{d.Material} {F(thickness)} MM THK",
            $"QTY. - {quantity} NOS.",
            $"WT. - {weight:0.00} KG.");

    private static string F(double value) => FabricationSheet.Format(value);

    private static double Normalize(double degrees) => (degrees % 360.0 + 360.0) % 360.0;

    private static double Disc(double diameter) => Math.PI / 4.0 * diameter * diameter;

    private static double Weight(double areaMm2, double thicknessMm, int quantity, double density) =>
        areaMm2 * thicknessMm * 1e-9 * density * quantity;

    private static ImpellerData Calculate(FabricationRuleSet r, double outerDiameter)
    {
        var k = outerDiameter / r.Number("outer_dia");
        var inlet = r.Number("inlet_dia") * k; ;

        var data = new ImpellerData
        {
            Material = r.Text("material"),
            BalanceNote = r.Text("balance_note"),
            Density = r.Number("density"),
            OuterDiameter = outerDiameter,
            InletDiameter = inlet,
            BackThickness = r.Number("back_plate_thickness"),
            BackBoreDiameter = r.Number("back_plate_bore"),
            HubPcd = r.Number("hub_pcd") * k,
            HubHoleDiameter = r.Number("hub_hole_dia"),
            HubHoleCount = r.Count("hub_hole_count"),
            ShroudThickness = r.Number("shroud_thickness"),
            BladeCount = r.Count("blade_count"),
            BladeThickness = r.Number("blade_thickness"),
            BladeLength = r.Number("blade_length") * k,
            RootWidth = r.Number("blade_root_width") * k,
            TipWidth = r.Number("blade_tip_width") * k,
            BladeRadius = r.Number("blade_radius") * k,
            WrapAngle = r.Number("blade_wrap_angle"),
            BladeWeightFactor = r.Number("blade_weight_factor"),
            RingThickness = r.Number("ring_thickness"),
            RingWidth = r.Number("ring_width") * k,
            RingLength = Math.PI * (inlet + r.Number("ring_thickness")),
            WasherOuter = r.Number("washer_od") * k,
            WasherBore = r.Number("washer_bore") * k,
            WasherHole = r.Number("washer_hole_dia"),
            WasherPcd = r.Number("washer_pcd") * k,
            WasherThickness = r.Number("washer_thickness"),
            StripLength = r.Number("strip_length") * k,
            StripWidth = r.Number("strip_width"),
            StripThickness = r.Number("strip_thickness")
        };

        if (data.BladeCount < 2 || data.HubHoleCount < 2)
        {
            throw new InvalidOperationException("Blade count and hub hole count must be at least 2.");
        }

        if (data.InletDiameter >= data.OuterDiameter || data.BackBoreDiameter >= data.OuterDiameter)
        {
            throw new InvalidOperationException("Impeller diameters in the fabrication rules are not consistent.");
        }

        return data;
    }

    private sealed class ImpellerData
    {
        public string Material { get; init; } = string.Empty;
        public string BalanceNote { get; init; } = string.Empty;
        public double Density { get; init; }
        public double OuterDiameter { get; init; }
        public double InletDiameter { get; init; }
        public double BackThickness { get; init; }
        public double BackBoreDiameter { get; init; }
        public double HubPcd { get; init; }
        public double HubHoleDiameter { get; init; }
        public int HubHoleCount { get; init; }
        public double ShroudThickness { get; init; }
        public int BladeCount { get; init; }
        public double BladeThickness { get; init; }
        public double BladeLength { get; init; }
        public double RootWidth { get; init; }
        public double TipWidth { get; init; }
        public double BladeRadius { get; init; }
        public double WrapAngle { get; init; }
        public double BladeWeightFactor { get; init; }
        public double RingThickness { get; init; }
        public double RingWidth { get; init; }
        public double RingLength { get; init; }
        public double WasherOuter { get; init; }
        public double WasherBore { get; init; }
        public double WasherHole { get; init; }
        public double WasherPcd { get; init; }
        public double WasherThickness { get; init; }
        public double StripLength { get; init; }
        public double StripWidth { get; init; }
        public double StripThickness { get; init; }
    }
}