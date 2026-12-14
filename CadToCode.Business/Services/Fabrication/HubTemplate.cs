using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Entities;

namespace CadToCode.Business.Services.Fabrication;

public sealed class HubTemplate : IPartDrawingTemplate
{
    public string DrawingCode => FabricationDrawingCodes.Hub;

    public string Title => "HUB";

    public IReadOnlyList<string> RequiredSizeKeys => new[] { FabricationSizeKeys.ImpellerOuterDiameter, FabricationSizeKeys.HubBore };

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var d = Calculate(
            rules,
            input.Size(FabricationSizeKeys.ImpellerOuterDiameter),
            input.Size(FabricationSizeKeys.HubBore));

        var sheet = new FabricationSheet(Math.Max(d.PlateDiameter * 5.0, d.BossLength * 8.0));
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var th = sheet.TextHeight;

        sheet.UnderlinedText($"MATERIAL :- {d.Material}", area.X + th * 2, area.Top - th * 3, 1.4);
        sheet.Text("ALL SHARP CORNERS TO BE REMOVED", area.X + th * 2, area.Top - th * 6);

        var viewY = area.Y + area.Height * 0.60;

        DrawSection(sheet, area.X + area.Width * 0.24, viewY, d);
        DrawSideView(sheet, area.X + area.Width * 0.68, viewY, d);
        DrawWeldDetail(sheet, area.X + area.Width * 0.18, area.Y + area.Height * 0.14, d);
        DrawMaterialTable(
            sheet,
            new SheetRect(area.X + area.Width * 0.55, area.Y, area.Width * 0.45, th * 9),
            d);

        return sheet.Document;
    }

    // ---------------------------------------------------------------- section

    private static void DrawSection(FabricationSheet sheet, double centerX, double cy, HubData d)
    {
        var th = sheet.TextHeight;
        var x = centerX - d.BossLength / 2.0;
        var end = x + d.BossLength;
        var boss = d.BossDiameter / 2.0;
        var bore = d.BoreDiameter / 2.0;
        var plate = d.PlateDiameter / 2.0;
        var spigot = d.SpigotDiameter / 2.0;
        var plateLeft = x + d.PlateOffset;
        var plateRight = plateLeft + d.PlateThickness;
        var spigotRight = plateRight + d.SpigotLength;

        sheet.Rectangle(x, cy - boss, d.BossLength, d.BossDiameter);
        sheet.Line(x, cy + bore, end, cy + bore);
        sheet.Line(x, cy - bore, end, cy - bore);

        Hatch(sheet, x, cy + bore, plateLeft, cy + boss);
        Hatch(sheet, x, cy - boss, plateLeft, cy - bore);

        foreach (var side in new[] { 1.0, -1.0 })
        {
            var inner = cy + side * boss;
            var outer = cy + side * plate;
            var step = cy + side * spigot;

            sheet.Line(plateLeft, inner, plateLeft, outer);
            sheet.Line(plateLeft, outer, plateRight, outer);
            sheet.Line(plateRight, outer, plateRight, step);
            sheet.Line(plateRight, step, spigotRight, step);
            sheet.Line(spigotRight, step, spigotRight, inner);

            Hatch(sheet, plateLeft, Math.Min(inner, outer), plateRight, Math.Max(inner, outer));

            var weld = d.WeldSize;
            sheet.Line(plateLeft - weld, inner, plateLeft, inner + side * weld);
            sheet.Line(spigotRight + Math.Min(weld, end - spigotRight), inner, spigotRight, inner + side * weld);

            sheet.CenterLine(plateLeft - th * 2, cy + side * d.Pcd / 2.0, spigotRight + th * 2, cy + side * d.Pcd / 2.0);
        }

        sheet.CenterLine(x - th * 3, cy, end + th * 3, cy);

        var top = cy + plate;
        sheet.HorizontalDimension(x, cy + boss, plateLeft, top, top + th * 5);
        sheet.HorizontalDimension(plateLeft, top, plateRight, top, top + th * 5);
        sheet.HorizontalDimension(plateRight, top, spigotRight, cy + spigot, top + th * 2.5);
        sheet.HorizontalDimension(plateRight, top, end, cy + boss, top + th * 8);
        sheet.HorizontalDimension(x, cy - boss, end, cy - boss, cy - plate - th * 3);
        sheet.VerticalDimension(x, cy - boss, x, cy + boss, x - th * 4, "%%C<>");
        sheet.VerticalDimension(spigotRight, cy - spigot, spigotRight, cy + spigot, end + th * 6,
            $"%%C<> {d.SpigotTolerance}");
        sheet.VerticalDimension(x, cy - bore, x, cy + bore, x - th * 9, $"%%C<> {d.BoreTolerance}");
        sheet.VerticalDimension(plateRight, cy - plate, plateRight, cy + plate, end + th * 12, "%%C<>");
        sheet.Note(
            end, cy,
            end + th * 2, cy - plate - th * 6,
            $"DRILL %%C{F(d.TapDrill)} (DEEP {F(d.DrillDepth)} MM)",
            $"& M{F(d.TapSize)} TAP (DEEP {F(d.TapDepth)} MM)",
            $"ON PCD {F(d.TapPcd)} MM");

        sheet.ViewLabel("FRONT VIEW", centerX, cy - plate - th * 14);
    }

    // -------------------------------------------------------------- side view

    private static void DrawSideView(FabricationSheet sheet, double cx, double cy, HubData d)
    {
        var th = sheet.TextHeight;
        var plate = d.PlateDiameter / 2.0;
        var bore = d.BoreDiameter / 2.0;
        var keyHalf = d.KeyWidth / 2.0;
        var keyStart = Math.Sqrt(bore * bore - keyHalf * keyHalf);
        var keyTop = d.KeyDepthDiameter - bore;
        var right = Math.Atan2(keyStart, keyHalf) * 180.0 / Math.PI;

        sheet.Circle(cx, cy, plate);
        sheet.Circle(cx, cy, d.SpigotDiameter / 2.0);
        sheet.Circle(cx, cy, d.BossDiameter / 2.0);
        sheet.BoltCircle(cx, cy, d.Pcd, d.HoleDiameter, d.HoleCount);

        sheet.Arc(cx, cy, bore, 180.0 - right, right);
        sheet.Line(cx - keyHalf, cy + keyStart, cx - keyHalf, cy + keyTop);
        sheet.Line(cx - keyHalf, cy + keyTop, cx + keyHalf, cy + keyTop);
        sheet.Line(cx + keyHalf, cy + keyTop, cx + keyHalf, cy + keyStart);

        sheet.Circle(cx - d.TapPcd / 2.0, cy, d.TapSize / 2.0);
        sheet.Circle(cx + d.TapPcd / 2.0, cy, d.TapSize / 2.0);
        sheet.CenterMarks(cx, cy, plate);

        sheet.DiameterDimension(cx - d.TapPcd / 2.0, cy, d.TapSize / 2.0, 135, $"2 NOS. M{F(d.TapSize)}");
        sheet.DiameterDimension(cx, cy, d.BoreDiameter / 2.0, 20, $"%%C<> {d.BoreTolerance}");
        sheet.HorizontalDimension(cx - keyHalf, cy + keyTop, cx + keyHalf, cy + keyTop, cy + plate + th * 3,
            $"<> {d.KeyTolerance}");
        sheet.VerticalDimension(cx, cy - bore, cx, cy + keyTop, cx + plate + th * 3,
            $"%%C<> {d.KeyDepthTolerance}");

        sheet.DiameterCallout(cx, cy, d.PlateDiameter, 45, plate + th * 3);
        sheet.DiameterCallout(cx, cy, d.BossDiameter, 225, plate + th * 3);
        sheet.DiameterCallout(cx, cy, d.SpigotDiameter, 250, plate + th * 3);
        sheet.Note(
            cx + bore * Math.Cos(-Math.PI / 4.0), cy + bore * Math.Sin(-Math.PI / 4.0),
            cx + plate * 0.8, cy - plate - th * 2,
            $"%%C{F(d.BoreDiameter)} {d.BoreTolerance}");

        var step = 360.0 / d.HoleCount;
        var angle = step / 2.0 * Math.PI / 180.0;
        sheet.Note(
            cx - d.Pcd / 2.0 * Math.Cos(angle), cy + d.Pcd / 2.0 * Math.Sin(angle),
            cx - plate - th * 12, cy + plate + th * 3,
            $"{d.HoleCount} HOLES %%C{F(d.HoleDiameter)}",
            $"ON PCD %%C{F(d.Pcd)}");

        sheet.ViewLabel("SIDE VIEW", cx, cy - plate - th * 7);
    }

    // ----------------------------------------------------------- detail/table

    private static void DrawWeldDetail(FabricationSheet sheet, double cx, double cy, HubData d)
    {
        var th = sheet.TextHeight;
        var half = d.PlateThickness / 2.0;
        var reach = d.WeldSize * 2.0;

        sheet.Line(cx - reach, cy, cx + reach, cy);
        sheet.Rectangle(cx - half, cy, d.PlateThickness, reach);
        sheet.Line(cx - half - d.WeldSize, cy, cx - half, cy + d.WeldSize);
        sheet.Line(cx + half + d.WeldSize, cy, cx + half, cy + d.WeldSize);

        sheet.Note(cx - half - d.WeldSize / 2.0, cy + d.WeldSize / 2.0, cx - reach - th * 6, cy + reach,
            $"{F(d.WeldSize)} X {F(d.WeldSize)} FILLET WELD", "ALL ROUND");
        sheet.ViewLabel("DETAIL VIEW 'X'", cx, cy - th * 4);
    }

    private static void DrawMaterialTable(FabricationSheet sheet, SheetRect table, HubData d)
    {
        var bossRaw = Disc(d.RawBossDiameter) * d.RawBossLength * 1e-9 * d.Density;
        var plateRaw = Disc(d.RawPlateDiameter) * d.RawPlateThickness * 1e-9 * d.Density;
        var bossFinish = (Disc(d.BossDiameter) - Disc(d.BoreDiameter)) * d.BossLength * 1e-9 * d.Density;
        var plateFinish = (Disc(d.PlateDiameter) - Disc(d.BossDiameter) - d.HoleCount * Disc(d.HoleDiameter))
                          * d.PlateThickness * 1e-9 * d.Density;

        string[][] rows =
        {
            new[] { "HUB PLATE", $"DIA {F(d.RawPlateDiameter)} X {F(d.RawPlateThickness)} THK", $"{plateRaw:0.00} KG", $"{plateFinish:0.00} KG" },
            new[] { "HUB BOSS", $"DIA {F(d.RawBossDiameter)} X {F(d.RawBossLength)} LG", $"{bossRaw:0.00} KG", $"{bossFinish:0.00} KG" },
            new[] { "ITEM", "RM SIZE", "RM WT.", "FINISH WT." }
        };

        double[] fractions = { 0.22, 0.40, 0.19, 0.19 };
        var rowHeight = table.Height / rows.Length;

        for (var r = 0; r < rows.Length; r++)
        {
            var bottom = table.Top - rowHeight * (r + 1);
            var x = table.X;

            for (var c = 0; c < fractions.Length; c++)
            {
                var width = table.Width * fractions[c];
                sheet.Cell(x, bottom, width, rowHeight);
                sheet.Text(rows[r][c], x + width / 2.0, bottom + rowHeight / 2.0, 0.9, TextAlignment.MiddleCenter);
                x += width;
            }

            var totalFinish = plateFinish + bossFinish;
            var totalRaw = plateRaw + bossRaw;
            sheet.Text(
                $"TOTAL RM WT. = {totalRaw:0.00} KG   TOTAL FINISH WT. = {totalFinish:0.00} KG",
                table.X,
                table.Top + sheet.TextHeight * 1.5,
                0.9);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static void Hatch(FabricationSheet sheet, double x0, double y0, double x1, double y1)
    {
        if (x1 <= x0 || y1 <= y0) return;

        sheet.HatchRectangle(x0, y0, x1 - x0, y1 - y0, 45.0, sheet.TextHeight * 0.9);
    }

    private static string F(double value) => FabricationSheet.Format(value);

    private static double Disc(double diameter) => Math.PI / 4.0 * diameter * diameter;

    private static HubData Calculate(FabricationRuleSet r, double impellerOd, double bore)
    {
        var k = impellerOd / r.Number("ref_impeller_od");

        var data = new HubData
        {
            Material = r.Text("material"),
            Density = r.Number("density"),
            BossDiameter = r.Number("boss_dia") * k,
            BossLength = r.Number("boss_length") * k,
            PlateDiameter = r.Number("plate_dia") * k,
            PlateThickness = r.Number("plate_thickness"),
            PlateOffset = r.Number("plate_offset") * k,
            SpigotDiameter = r.Number("spigot_dia") * k,
            SpigotLength = r.Number("spigot_length"),
            BoreDiameter = bore,
            KeyWidth = r.Number("key_width"),
            KeyDepthDiameter = bore + (r.Number("key_depth_dia") - r.Number("bore_dia")),
            Pcd = r.Number("pcd") * k,
            HoleDiameter = r.Number("hole_dia"),
            HoleCount = r.Count("hole_count"),
            TapPcd = r.Number("tap_pcd") * k,
            TapDrill = r.Number("tap_drill_dia"),
            TapSize = r.Number("tap_size"),
            DrillDepth = r.Number("drill_depth"),
            TapDepth = r.Number("tap_depth"),
            WeldSize = r.Number("weld_size"),
            RawBossDiameter = r.Number("rm_boss_dia") * k,
            RawBossLength = r.Number("rm_boss_length") * k,
            RawPlateDiameter = r.Number("rm_plate_dia") * k,
            RawPlateThickness = r.Number("rm_plate_thickness"),
            BoreTolerance = r.Text("tol_bore"),
            SpigotTolerance = r.Text("tol_spigot"),
            KeyTolerance = r.Text("tol_key"),
            KeyDepthTolerance = r.Text("tol_key_depth")
        };

        if (data.HoleCount < 2)
        {
            throw new InvalidOperationException("Hub hole count must be at least 2.");
        }

        if (data.KeyWidth >= data.BoreDiameter
            || data.BoreDiameter >= data.BossDiameter
            || data.BossDiameter >= data.PlateDiameter
            || data.PlateOffset + data.PlateThickness + data.SpigotLength > data.BossLength)
        {
            throw new InvalidOperationException("Hub sizes in the fabrication rules are not consistent.");
        }

        return data;
    }

    private sealed class HubData
    {
        public string Material { get; init; } = string.Empty;
        public double Density { get; init; }
        public double BossDiameter { get; init; }
        public double BossLength { get; init; }
        public double PlateDiameter { get; init; }
        public double PlateThickness { get; init; }
        public double PlateOffset { get; init; }
        public double SpigotDiameter { get; init; }
        public double SpigotLength { get; init; }
        public double BoreDiameter { get; init; }
        public double KeyWidth { get; init; }
        public double KeyDepthDiameter { get; init; }
        public double Pcd { get; init; }
        public double HoleDiameter { get; init; }
        public int HoleCount { get; init; }
        public double TapPcd { get; init; }
        public double TapDrill { get; init; }
        public double TapSize { get; init; }
        public double DrillDepth { get; init; }
        public double TapDepth { get; init; }
        public double WeldSize { get; init; }
        public double RawBossDiameter { get; init; }
        public double RawBossLength { get; init; }
        public double RawPlateDiameter { get; init; }
        public double RawPlateThickness { get; init; }
        public string BoreTolerance { get; init; } = string.Empty;
        public string SpigotTolerance { get; init; } = string.Empty;
        public string KeyTolerance { get; init; } = string.Empty;
        public string KeyDepthTolerance { get; init; } = string.Empty;
    }
}