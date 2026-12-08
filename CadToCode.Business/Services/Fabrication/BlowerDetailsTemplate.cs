using CadToCode.Business.Interfaces;
using CadToCode.Models.Dtos;
using netDxf;

namespace CadToCode.Business.Services.Fabrication;

public sealed class BlowerDetailsTemplate : IPartDrawingTemplate
{
    private sealed record Part(double Width, double Height, Action<FabricationSheet, SheetRect> Draw);

    public string DrawingCode => FabricationDrawingCodes.BlowerDetails;

    public string Title => "DETAILS DRG";

    public IReadOnlyList<string> RequiredSizeKeys => Array.Empty<string>();

    public DxfDocument Build(
        FabricationPartInput input,
        FabricationRuleSet rules,
        FabricationTitleBlock titleBlock)
    {
        var rows = Rows(rules);
        var width = SheetWidth(rows);
        var sheet = new FabricationSheet(width);
        sheet.DrawFrame(titleBlock);

        var area = sheet.DrawingArea;
        var pad = sheet.TextHeight * 11;
        var heights = rows.Select(r => r.Max(p => p.Height) + pad).ToList();
        var heightScale = area.Height / heights.Sum();
        var top = area.Top;

        for (var r = 0; r < rows.Count; r++)
        {
            var height = heights[r] * heightScale;
            var widths = rows[r].Select(p => p.Width + pad).ToList();
            var widthScale = area.Width / widths.Sum();
            var x = area.X;

            for (var c = 0; c < rows[r].Count; c++)
            {
                var cell = sheet.Cell(x, top - height, widths[c] * widthScale, height);
                rows[r][c].Draw(sheet, cell);
                x += cell.Width;
            }

            top -= height;
        }

        return sheet.Document;
    }

    private static double SheetWidth(List<List<Part>> rows)
    {
        var width = rows.Max(r => r.Sum(p => p.Width)) * 1.4;

        for (var i = 0; i < 6; i++)
        {
            var pad = width / 190.0 * 11;
            var byWidth = rows.Max(r => r.Sum(p => p.Width + pad)) / 0.97;
            var byHeight = rows.Sum(r => r.Max(p => p.Height) + pad) / 0.58;
            width = Math.Max(byWidth, byHeight);
        }

        return width;
    }

    // ------------------------------------------------------------------ parts

    private static List<List<Part>> Rows(FabricationRuleSet r)
    {
        var material = r.Text("material");
        var density = r.Number("density");

        var casingWidth = r.Number("casing_width");
        var casingBelow = r.Number("casing_below_centre");
        var casingAbove = r.Number("casing_above_centre");
        var outletWidth = r.Number("casing_outlet_width");
        var casingThk = r.Number("casing_thickness");
        var casingHeight = casingBelow + casingAbove;

        var scrollLength = r.Number("scroll_length");
        var scrollWidth = r.Number("scroll_width");

        var bigOd = r.Number("big_flange_od");
        var bigPcd = r.Number("big_flange_pcd");
        var bigHole = r.Number("big_flange_hole_dia");
        var bigCount = r.Count("big_flange_hole_count");
        var inletBore = r.Number("inlet_bore");
        var ringBore = r.Number("stiffener_ring_id");

        var frameLength = r.Number("frame_length");
        var frameWidth = r.Number("frame_width");

        var first = new List<Part>
        {
            Casing("MS CASING", casingWidth, casingBelow, casingAbove, outletWidth,
                r.Number("casing_shaft_hole"), material, casingThk, density),

            Casing("INLET SIDE CASING", casingWidth, casingBelow, casingAbove, outletWidth,
                ringBore, material, casingThk, density),

            Strips("SCROLL", material, casingThk, 1, density,
                (scrollLength, scrollWidth), (scrollLength, scrollWidth))
        };

        var second = new List<Part>
        {
            RingFlange("BIG INLET FLANGE", bigOd, inletBore, bigPcd, bigHole, bigCount,
                material, casingThk, 1, density),

            RingFlange("STIFFENER RING", bigOd, ringBore, bigPcd, bigHole, bigCount,
                material, casingThk, 1, density),

            Trapezoid("J-PLATE", r.Number("jplate_bottom"), r.Number("jplate_top"),
                r.Number("jplate_height"), material, r.Number("jplate_thickness"), density),

            Plate("O PLATE", r.Number("oplate_width"), r.Number("oplate_height"), 0,
                material, r.Number("oplate_thickness"), 2, density),

            Plate("PEDESTAL PLATE", r.Number("pedestal_width"), r.Number("pedestal_height"), 0,
                material, r.Number("pedestal_thickness"), 1, density)
        };

        var third = new List<Part>
        {
            BaseFrame(frameLength, frameWidth, r.Number("frame_inner_width"),
                r.Number("channel_flange"), r.Number("channel_kg_per_m"), r.Text("channel_size")),

            Strips("BASE PLATE", material, r.Number("base_plate_thickness"), 1, density,
                (frameLength, r.Number("base_strip_width")),
                (frameLength, r.Number("base_strip_width")),
                (r.Number("frame_inner_width"), r.Number("base_strip_width")),
                (r.Number("frame_inner_width"), r.Number("base_strip_width")),
                (r.Number("base_cross_length"), r.Number("base_cross_width"))),

            RingFlange("INLET + MATCHING FLANGE", r.Number("inlet_flange_od"), r.Number("inlet_flange_id"),
                r.Number("inlet_flange_pcd"), r.Number("small_hole_dia"), r.Count("small_hole_count"),
                material, casingThk, 2, density),

            RingFlange("O/L TP FLANGE + MATCHING", r.Number("tp_flange_od"), r.Number("tp_flange_id"),
                r.Number("tp_flange_pcd"), r.Number("small_hole_dia"), r.Count("small_hole_count"),
                material, casingThk, 2, density),

            RectFlange("OUTLET FLANGE + TP MATCHING", r.Number("outlet_outer_width"), r.Number("outlet_outer_height"),
                r.Number("outlet_inner_width"), r.Number("outlet_inner_height"), material, casingThk, 2, density)
        };

        var fourth = new List<Part>
        {
            Strips("CUTOFF PLATE", material, casingThk, 1, density,
                (r.Number("cutoff_length_1"), scrollWidth), (r.Number("cutoff_length_2"), scrollWidth)),

            Plate("INSPECTION DOOR", r.Number("door_width"), r.Number("door_height"), 0,
                material, casingThk, 1, density),

            Plate("SHAFT SEAL", r.Number("seal_width"), r.Number("seal_height"), r.Number("seal_bore"),
                r.Text("seal_material"), r.Number("seal_thickness"), 1, r.Number("seal_density")),

            Plate("LIFTING STIFFENER", r.Number("lifting_length"), r.Number("lifting_width"), 0,
                material, r.Number("lifting_thickness"), 2, density),

            Strips("INLET RING", material, r.Number("inlet_ring_thickness"), 1, density,
                (r.Number("inlet_ring_length"), r.Number("inlet_ring_width"))),

            WireMesh(r.Number("mesh_dia"))
        };

        return new List<List<Part>> { first, second, third, fourth };
    }

    private static Part Casing(
        string name, double width, double below, double above, double outlet, double bore,
        string material, double thickness, double density)
    {
        return new Part(width, below + above, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var radius = width / 2.0;
            var neckX = radius - outlet;
            var neckAngle = Math.Acos(Math.Clamp(neckX / radius, -1.0, 1.0)) * 180.0 / Math.PI;
            var area = Math.PI * radius * radius / 2.0 + width * (below + 0) * 0.9
                       + outlet * above - Disc(bore);

            Heading(sheet, cell, name, material, thickness, 1, Weight(area, thickness, 1, density));
            sheet.Text("PROFILE APPROXIMATE - VERIFY", cell.X + th, cell.Y + th);

            var cx = cell.CenterX;
            var cy = cell.Y + th * 5 + below;
            var baseHalf = radius * 0.9;

            sheet.Arc(cx, cy, radius, neckAngle, 180);
            sheet.Line(cx + neckX, cy + radius * Math.Sin(neckAngle * Math.PI / 180.0), cx + neckX, cy + above);
            sheet.Line(cx + neckX, cy + above, cx + radius, cy + above);
            sheet.Line(cx + radius, cy + above, cx + radius, cy);
            sheet.Arc(cx, cy, radius, 180, 360);
            sheet.Line(cx - radius, cy, cx - baseHalf, cy - below);
            sheet.Line(cx - baseHalf, cy - below, cx + baseHalf, cy - below);
            sheet.Line(cx + baseHalf, cy - below, cx + radius, cy);

            sheet.Circle(cx, cy, bore / 2.0);
            sheet.CenterMarks(cx, cy, radius);
            sheet.DiameterCallout(cx, cy, bore, 45, bore / 2.0 + th * 3);

            sheet.HorizontalDimension(cx - radius, cy, cx + radius, cy, cy - below - th * 3);
            sheet.HorizontalDimension(cx + neckX, cy + above, cx + radius, cy + above, cy + above + th * 3);
            sheet.VerticalDimension(cx - baseHalf, cy - below, cx, cy, cx - radius - th * 3);
            sheet.VerticalDimension(cx, cy, cx + neckX, cy + above, cx - radius - th * 3);
            sheet.VerticalDimension(cx + baseHalf, cy - below, cx + radius, cy + above, cx + radius + th * 3);
            sheet.HorizontalDimension(cx - baseHalf, cy - below, cx + baseHalf, cy - below, cy - below - th * 6);
        });
    }

    private static Part Strips(
        string name, string material, double thickness, int quantity, double density,
        params (double Length, double Width)[] pieces)
    {
        var width = pieces.Max(p => p.Length);
        var height = pieces.Sum(p => p.Width) * 2.2;

        return new Part(width, height, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var area = pieces.Sum(p => p.Length * p.Width);

            Heading(sheet, cell, name, material, thickness, quantity, Weight(area, thickness, quantity, density));

            var y = cell.Y + th * 5;

            foreach (var piece in pieces)
            {
                var x = cell.CenterX - piece.Length / 2.0;

                sheet.Rectangle(x, y, piece.Length, piece.Width);
                sheet.HorizontalDimension(x, y, x + piece.Length, y, y - th * 2.5);
                sheet.VerticalDimension(x + piece.Length, y, x + piece.Length, y + piece.Width, x + piece.Length + th * 2.5);
                y += piece.Width + Math.Max(th * 5, piece.Width * 0.8);
            }
        });
    }

    private static Part RingFlange(
        string name, double outer, double inner, double pcd, double hole, int holes,
        string material, double thickness, int quantity, double density)
    {
        return new Part(outer, outer, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var area = Disc(outer) - Disc(inner) - holes * Disc(hole);

            Heading(sheet, cell, name, material, thickness, quantity, Weight(area, thickness, quantity, density));

            var cx = cell.CenterX;
            var cy = cell.Y + th * 4 + outer / 2.0;
            var reach = outer / 2.0 + th * 2;

            sheet.Circle(cx, cy, outer / 2.0);
            sheet.Circle(cx, cy, inner / 2.0);
            sheet.BoltCircle(cx, cy, pcd, hole, holes);
            sheet.CenterMarks(cx, cy, outer / 2.0);
            sheet.DiameterCallout(cx, cy, outer, 45, reach);
            sheet.DiameterCallout(cx, cy, pcd, 15, reach);
            sheet.DiameterCallout(cx, cy, inner, -30, reach);
            if (holes > 0)
            {
                var holeAngle = 180.0 / holes;
                var holeRad = holeAngle * Math.PI / 180.0;
                sheet.DiameterDimension(
                    cx + pcd / 2.0 * Math.Cos(holeRad),
                    cy + pcd / 2.0 * Math.Sin(holeRad),
                    hole / 2.0,
                    holeAngle + 90.0);
            }
            sheet.Text($"{holes} HOLES %%C{F(hole)}", cx, cell.Y + th);
        });
    }

    private static Part RectFlange(
        string name, double outerWidth, double outerHeight, double innerWidth, double innerHeight,
        string material, double thickness, int quantity, double density)
    {
        return new Part(outerWidth, outerHeight, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var area = outerWidth * outerHeight - innerWidth * innerHeight;

            Heading(sheet, cell, name, material, thickness, quantity, Weight(area, thickness, quantity, density));

            var x = cell.CenterX - outerWidth / 2.0;
            var y = cell.Y + th * 5;
            var ix = cell.CenterX - innerWidth / 2.0;
            var iy = y + (outerHeight - innerHeight) / 2.0;

            sheet.Rectangle(x, y, outerWidth, outerHeight);
            sheet.Rectangle(ix, iy, innerWidth, innerHeight);
            sheet.HorizontalDimension(x, y, x + outerWidth, y, y - th * 3);
            sheet.HorizontalDimension(ix, iy + innerHeight, ix + innerWidth, iy + innerHeight, y + outerHeight + th * 3);
            sheet.VerticalDimension(x, y, x, y + outerHeight, x - th * 3);
            sheet.VerticalDimension(ix + innerWidth, iy, ix + innerWidth, iy + innerHeight, x + outerWidth + th * 3);
        });
    }

    private static Part Plate(
        string name, double width, double height, double bore,
        string material, double thickness, int quantity, double density)
    {
        return new Part(width, height, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var area = width * height - Disc(bore);

            Heading(sheet, cell, name, material, thickness, quantity, Weight(area, thickness, quantity, density));

            var x = cell.CenterX - width / 2.0;
            var y = cell.Y + th * 5;

            sheet.Rectangle(x, y, width, height);

            if (bore > 0)
            {
                sheet.Circle(cell.CenterX, y + height / 2.0, bore / 2.0);
                sheet.DiameterCallout(cell.CenterX, y + height / 2.0, bore, 45, bore / 2.0 + th * 3);
            }

            sheet.HorizontalDimension(x, y, x + width, y, y - th * 3);
            sheet.VerticalDimension(x + width, y, x + width, y + height, x + width + th * 3);
        });
    }

    private static Part Trapezoid(
        string name, double bottom, double top, double height,
        string material, double thickness, double density)
    {
        return new Part(bottom, height, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var area = (bottom + top) / 2.0 * height;

            Heading(sheet, cell, name, material, thickness, 1, Weight(area, thickness, 1, density));

            var cx = cell.CenterX;
            var y = cell.Y + th * 5;

            sheet.Line(cx - bottom / 2.0, y, cx + bottom / 2.0, y);
            sheet.Line(cx + bottom / 2.0, y, cx + top / 2.0, y + height);
            sheet.Line(cx + top / 2.0, y + height, cx - top / 2.0, y + height);
            sheet.Line(cx - top / 2.0, y + height, cx - bottom / 2.0, y);

            sheet.HorizontalDimension(cx - bottom / 2.0, y, cx + bottom / 2.0, y, y - th * 3);
            sheet.HorizontalDimension(cx - top / 2.0, y + height, cx + top / 2.0, y + height, y + height + th * 3);
            sheet.VerticalDimension(cx - bottom / 2.0, y, cx - top / 2.0, y + height, cx - bottom / 2.0 - th * 3);
        });
    }

    private static Part BaseFrame(
        double length, double width, double innerWidth, double flange, double kgPerMetre, string size)
    {
        return new Part(length, width, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            var crossLength = width - 10;
            var weight = (2 * length + 2 * innerWidth + crossLength) / 1000.0 * kgPerMetre;

            sheet.Heading(cell, "BASE FRAME", size, $"WT. - {weight:0.0} KG.");

            var x = cell.CenterX - length / 2.0;
            var y = cell.Y + th * 5;

            sheet.Rectangle(x, y, length, width);
            sheet.Rectangle(x + flange, y + flange, length - 2 * flange, width - 2 * flange);
            sheet.Line(cell.CenterX - flange / 2.0, y + flange, cell.CenterX - flange / 2.0, y + width - flange);
            sheet.Line(cell.CenterX + flange / 2.0, y + flange, cell.CenterX + flange / 2.0, y + width - flange);

            sheet.HorizontalDimension(x, y, x + length, y, y - th * 3);
            sheet.VerticalDimension(x, y, x, y + width, x - th * 3);
            sheet.HorizontalDimension(x + flange, y + flange, x + length - flange, y + flange, y - th * 6);
            sheet.VerticalDimension(x + flange, y + flange, x + flange, y + width - flange, x - th * 6);
        });
    }

    private static Part WireMesh(double diameter)
    {
        return new Part(diameter, diameter, (sheet, cell) =>
        {
            var th = sheet.TextHeight;
            sheet.Heading(cell, "OUTLET WIREMESH", "QTY. - 1 NO.");

            var cx = cell.CenterX;
            var cy = cell.Y + th * 4 + diameter / 2.0;
            var radius = diameter / 2.0;
            var pitch = diameter / 14.0;

            sheet.Circle(cx, cy, radius);

            for (var offset = -radius + pitch; offset < radius; offset += pitch)
            {
                var half = Math.Sqrt(radius * radius - offset * offset);
                sheet.Line(cx - half, cy + offset, cx + half, cy + offset);
                sheet.Line(cx + offset, cy - half, cx + offset, cy + half);
            }

            sheet.DiameterCallout(cx, cy, diameter, 45, radius + th * 2);
            sheet.Text($"MESH PITCH {F(pitch)}", cx - radius, cy - radius - th * 2);
        });
    }

    // ---------------------------------------------------------------- helpers

    private static void Heading(
        FabricationSheet sheet, SheetRect cell, string name,
        string material, double thickness, int quantity, double weight) =>
        sheet.Heading(cell,
            name,
            $"{material} {F(thickness)} MM THK",
            $"QTY. - {quantity} NOS.",
            $"WT. - {weight:0.0} KG.");

    private static string F(double value) => FabricationSheet.Format(value);

    private static double Disc(double diameter) => Math.PI / 4.0 * diameter * diameter;

    private static double Weight(double areaMm2, double thicknessMm, int quantity, double density) =>
        areaMm2 * thicknessMm * 1e-9 * density * quantity;
}