using System.Globalization;
using CadToCode.Models.Dtos;
using netDxf;
using netDxf.Entities;
using netDxf.Header;
using netDxf.Tables;

namespace CadToCode.Business.Services.Fabrication;

public readonly record struct SheetRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Top => Y + Height;
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
}

public sealed class FabricationSheet
{
    private readonly Layer _object = new("OBJECT") { Color = AciColor.Default };
    private readonly Layer _center = new("CENTER") { Color = AciColor.Red, Linetype = Linetype.Center };
    private readonly Layer _hidden = new("HIDDEN") { Color = AciColor.Yellow, Linetype = Linetype.Dashed };
    private readonly Layer _dim = new("DIM") { Color = AciColor.Cyan };
    private readonly Layer _text = new("TEXT") { Color = AciColor.Default };
    private readonly Layer _frame = new("FRAME") { Color = AciColor.Default };
    private readonly Layer _hatch = new("HATCH") { Color = AciColor.Green };
    private readonly DimensionStyle _dimStyle;
    private readonly double _margin;

    public DxfDocument Document { get; } = new(DxfVersion.AutoCad2018);

    public double Width { get; }
    public double Height { get; }
    public double TextHeight { get; }
    public SheetRect DrawingArea { get; }

    public FabricationSheet(double width)
    {
        Width = width;
        Height = width * 0.72;
        TextHeight = width / 190.0;
        _margin = width * 0.015;

        var footer = Height * 0.15;
        DrawingArea = new SheetRect(_margin, _margin + footer, Width - 2 * _margin, Height - 2 * _margin - footer);

        _dimStyle = new DimensionStyle("FABRICATION")
        {
            TextHeight = TextHeight,
            ArrowSize = TextHeight,
            ExtLineOffset = TextHeight * 0.4,
            ExtLineExtend = TextHeight * 0.6,
            TextOffset = TextHeight * 0.3,
            LengthPrecision = 1,
            SuppressLinearTrailingZeros = true,
            DimLineColor = AciColor.Cyan,
            ExtLineColor = AciColor.Cyan,
            TextColor = AciColor.Cyan
        };
    }

    // ------------------------------------------------------------- primitives

    public void Line(double x1, double y1, double x2, double y2) => AddLine(x1, y1, x2, y2, _object);

    public void CenterLine(double x1, double y1, double x2, double y2) => AddLine(x1, y1, x2, y2, _center);

    public void HiddenLine(double x1, double y1, double x2, double y2) => AddLine(x1, y1, x2, y2, _hidden);

    public void Rectangle(double x, double y, double width, double height) => AddRectangle(x, y, width, height, _object);

    public void Circle(double cx, double cy, double radius) =>
        Add(new Circle(new Vector2(cx, cy), radius), _object);

    public void CenterCircle(double cx, double cy, double radius) =>
        Add(new Circle(new Vector2(cx, cy), radius), _center);

    public void Arc(double cx, double cy, double radius, double startAngle, double endAngle) =>
        Add(new Arc(new Vector2(cx, cy), radius, startAngle, endAngle), _object);

    public void CenterMarks(double cx, double cy, double radius)
    {
        var reach = radius + TextHeight;
        CenterLine(cx - reach, cy, cx + reach, cy);
        CenterLine(cx, cy - reach, cx, cy + reach);
    }

    public void BoltCircle(double cx, double cy, double pcd, double holeDiameter, int count)
    {
        CenterCircle(cx, cy, pcd / 2.0);
        if (count <= 0) return;

        var step = 2.0 * Math.PI / count;

        for (var i = 0; i < count; i++)
        {
            var angle = step / 2.0 + i * step;
            Circle(cx + pcd / 2.0 * Math.Cos(angle), cy + pcd / 2.0 * Math.Sin(angle), holeDiameter / 2.0);
        }
    }

    // ------------------------------------------------------------------- text

    public void Text(string value, double x, double y, double scale = 1.0, TextAlignment alignment = TextAlignment.BaselineLeft)
    {
        if (string.IsNullOrWhiteSpace(value)) return;

        var text = new Text(value, new Vector2(x, y), TextHeight * scale) { Alignment = alignment };
        Add(text, _text);
    }

    public void UnderlinedText(string value, double x, double y, double scale = 1.0, bool centered = false)
    {
        var alignment = centered ? TextAlignment.BaselineCenter : TextAlignment.BaselineLeft;
        Text(value, x, y, scale, alignment);

        var width = value.Length * TextHeight * scale * 0.72;
        var start = centered ? x - width / 2.0 : x;
        var below = y - TextHeight * scale * 0.35;
        AddLine(start, below, start + width, below, _text);
    }

    public void Heading(SheetRect cell, params string[] lines)
    {
        var y = cell.Top - TextHeight * 1.8;

        foreach (var line in lines)
        {
            UnderlinedText(line, cell.X + TextHeight, y);
            y -= TextHeight * 1.7;
        }
    }

    public void ViewLabel(string value, double centerX, double y) => UnderlinedText(value, centerX, y, 1.1, true);

    public void Note(double tipX, double tipY, double textX, double textY, params string[] lines)
    {
        AddLine(tipX, tipY, textX, textY, _dim);
        AddLine(textX, textY, textX + TextHeight, textY, _dim);

        var y = textY - TextHeight * 0.5;

        foreach (var line in lines)
        {
            Text(line, textX + TextHeight * 1.4, y);
            y -= TextHeight * 1.5;
        }
    }

    public void MultiLineText(string value, double x, double y, double scale = 1.0)
    {
        if (string.IsNullOrWhiteSpace(value)) return;

        var mtext = new MText(value.Replace("\r\n", "\\P").Replace("\n", "\\P"), new Vector2(x, y), TextHeight * scale)
        {
            AttachmentPoint = MTextAttachmentPoint.TopLeft
        };
        Add(mtext, _text);
    }

    public void HatchRectangle(double x, double y, double width, double height, double angle = 45.0, double scale = 0.0)
    {
        var corners = new List<Vector2>
        {
            new(x, y),
            new(x + width, y),
            new(x + width, y + height),
            new(x, y + height)
        };

        HatchBoundaryPath path = new(new List<EntityObject> { new Polyline2D(corners, true) });
        HatchPattern pattern = HatchPattern.Line;
        pattern.Angle = angle;
        pattern.Scale = scale > 0 ? scale : TextHeight * 0.6;

        Add(new Hatch(pattern, new List<HatchBoundaryPath> { path }, false), _hatch);
    }

    public void HatchRing(double cx, double cy, double innerRadius, double outerRadius, double angle = 45.0, double scale = 0.0)
    {
        HatchBoundaryPath outer = new(new List<EntityObject> { new Circle(new Vector2(cx, cy), outerRadius) });
        HatchBoundaryPath inner = new(new List<EntityObject> { new Circle(new Vector2(cx, cy), innerRadius) });
        HatchPattern pattern = HatchPattern.Line;
        pattern.Angle = angle;
        pattern.Scale = scale > 0 ? scale : TextHeight * 0.6;

        Add(new Hatch(pattern, new List<HatchBoundaryPath> { outer, inner }, false), _hatch);
    }

    public void HatchPolygon(IList<Vector2> corners, double angle = 45.0, double scale = 0.0)
    {
        if (corners.Count < 3) return;

        HatchBoundaryPath path = new(new List<EntityObject> { new Polyline2D(corners.ToList(), true) });
        HatchPattern pattern = HatchPattern.Line;
        pattern.Angle = angle;
        pattern.Scale = scale > 0 ? scale : TextHeight * 0.6;

        Add(new Hatch(pattern, new List<HatchBoundaryPath> { path }, false), _hatch);
    }
    // ------------------------------------------------------------- dimensions

    public void HorizontalDimension(double x1, double y1, double x2, double y2, double lineY, string? userText = null)
    {
        var dimension = new LinearDimension(new Vector2(x1, y1), new Vector2(x2, y2), TextHeight, 0, _dimStyle);
        dimension.SetDimensionLinePosition(new Vector2((x1 + x2) / 2.0, lineY));
        AddDimension(dimension, userText);
    }

    public void VerticalDimension(double x1, double y1, double x2, double y2, double lineX, string? userText = null)
    {
        var dimension = new LinearDimension(new Vector2(x1, y1), new Vector2(x2, y2), TextHeight, 90, _dimStyle);
        dimension.SetDimensionLinePosition(new Vector2(lineX, (y1 + y2) / 2.0));
        AddDimension(dimension, userText);
    }

    public void DiameterCallout(double cx, double cy, double diameter, double angleDegrees, double reach)
    {
        var angle = angleDegrees * Math.PI / 180.0;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        var tipX = cx + diameter / 2.0 * cos;
        var tipY = cy + diameter / 2.0 * sin;
        var endX = cx + reach * cos;
        var endY = cy + reach * sin;
        var direction = cos >= 0 ? 1.0 : -1.0;
        var shelf = TextHeight * 5.0;

        AddLine(tipX, tipY, endX, endY, _dim);
        AddLine(endX, endY, endX + direction * shelf, endY, _dim);
        AddArrow(tipX, tipY, cos, sin);

        Text(
            "%%c" + Format(diameter),
            endX + direction * TextHeight * 0.4,
            endY + TextHeight * 0.35,
            1.0,
            direction > 0 ? TextAlignment.BaselineLeft : TextAlignment.BaselineRight);
    }

    public void DiameterDimension(double cx, double cy, double radius, double angleDegrees, string? userText = null)
    {
        var dimension = new DiametricDimension(new Circle(new Vector2(cx, cy), radius), angleDegrees, _dimStyle);
        AddDimension(dimension, userText);
    }

    public void RadiusDimension(double cx, double cy, double radius, double angleDegrees, string? userText = null)
    {
        var dimension = new RadialDimension(new Circle(new Vector2(cx, cy), radius), angleDegrees, _dimStyle);
        AddDimension(dimension, userText);
    }
    public static string Format(double value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ cells

    public SheetRect Cell(double x, double y, double width, double height)
    {
        AddRectangle(x, y, width, height, _frame);
        return new SheetRect(x, y, width, height);
    }

    // ---------------------------------------------------- frame / title block

    public void DrawFrame(FabricationTitleBlock info)
    {
        AddRectangle(0, 0, Width, Height, _frame);
        AddRectangle(_margin, _margin, Width - 2 * _margin, Height - 2 * _margin, _frame);

        DrawZones();

        var footerHeight = DrawingArea.Y - _margin;
        AddLine(_margin, DrawingArea.Y, Width - _margin, DrawingArea.Y, _frame);

        var inner = Width - 2 * _margin;
        var toleranceWidth = inner * 0.34;
        var propertyWidth = inner * 0.16;
        var revisionWidth = inner * 0.22;
        var titleWidth = inner - toleranceWidth - propertyWidth - revisionWidth;

        var x = _margin;
        DrawToleranceTable(new SheetRect(x, _margin, toleranceWidth, footerHeight * 0.75));
        x += toleranceWidth;
        DrawPropertyNote(new SheetRect(x, _margin, propertyWidth, footerHeight * 0.75), info);
        x += propertyWidth;
        DrawRevisionTable(new SheetRect(x, _margin, revisionWidth, footerHeight * 0.5));
        x += revisionWidth;
        DrawTitleBlock(new SheetRect(x, _margin, titleWidth, footerHeight), info);
    }

    private void DrawZones()
    {
        const int columns = 8;
        const string rows = "HGFEDCBA";

        var columnWidth = (Width - 2 * _margin) / columns;
        var rowHeight = (Height - 2 * _margin) / rows.Length;

        for (var i = 0; i < columns; i++)
        {
            var left = _margin + i * columnWidth;
            var middle = left + columnWidth / 2.0;
            var label = (i + 1).ToString(CultureInfo.InvariantCulture);

            if (i > 0)
            {
                AddLine(left, 0, left, _margin, _frame);
                AddLine(left, Height - _margin, left, Height, _frame);
            }

            Text(label, middle, _margin / 2.0, 0.9, TextAlignment.MiddleCenter);
            Text(label, middle, Height - _margin / 2.0, 0.9, TextAlignment.MiddleCenter);
        }

        for (var i = 0; i < rows.Length; i++)
        {
            var bottom = _margin + i * rowHeight;
            var middle = bottom + rowHeight / 2.0;
            var label = rows[i].ToString();

            if (i > 0)
            {
                AddLine(0, bottom, _margin, bottom, _frame);
                AddLine(Width - _margin, bottom, Width, bottom, _frame);
            }

            Text(label, _margin / 2.0, middle, 0.9, TextAlignment.MiddleCenter);
            Text(label, Width - _margin / 2.0, middle, 0.9, TextAlignment.MiddleCenter);
        }
    }

    private void DrawToleranceTable(SheetRect area)
    {
        string[][] rows =
        {
            new[] { "ABOVE", "0.5", "3", "6", "30", "120", "400", "1000", "2000" },
            new[] { "UP TO", "3", "6", "30", "120", "400", "1000", "2000", "4000" },
            new[] { "FINE", "%%p0.05", "%%p0.05", "%%p0.1", "%%p0.15", "%%p0.2", "%%p0.3", "%%p0.5", "-" },
            new[] { "MEDIUM", "%%p0.1", "%%p0.1", "%%p0.2", "%%p0.3", "%%p0.5", "%%p0.8", "%%p1.2", "%%p2.0" },
            new[] { "COARSE", "%%p0.2", "%%p0.3", "%%p0.5", "%%p0.8", "%%p1.2", "%%p2.0", "%%p3.0", "%%p4.0" }
        };

        AddRectangle(area.X, area.Y, area.Width, area.Height, _frame);

        var rowHeight = area.Height / (rows.Length + 1);
        var firstWidth = area.Width * 0.16;
        var cellWidth = (area.Width - firstWidth) / 8.0;

        Text("DEVIATIONS FOR LINEAR DIMENSIONS IN MM AS PER IS:2102",
            area.CenterX, area.Top - rowHeight / 2.0, 0.8, TextAlignment.MiddleCenter);

        for (var r = 0; r < rows.Length; r++)
        {
            var top = area.Top - rowHeight * (r + 1);
            AddLine(area.X, top, area.Right, top, _frame);

            for (var c = 0; c < rows[r].Length; c++)
            {
                var center = c == 0
                    ? area.X + firstWidth / 2.0
                    : area.X + firstWidth + cellWidth * (c - 1) + cellWidth / 2.0;

                Text(rows[r][c], center, top - rowHeight / 2.0, 0.7, TextAlignment.MiddleCenter);
            }
        }

        for (var c = 0; c < 8; c++)
        {
            var x = area.X + firstWidth + cellWidth * c;
            AddLine(x, area.Y, x, area.Top - rowHeight, _frame);
        }
    }

    private void DrawPropertyNote(SheetRect area, FabricationTitleBlock info)
    {
        AddRectangle(area.X, area.Y, area.Width, area.Height, _frame);

        string[] lines =
        {
            "THIS PRINT IS THE PROPERTY OF",
            info.CompanyName,
            "& MUST NOT BE COPIED OR LENT",
            "WITHOUT THEIR PERMISSION IN WRITING.",
            "ALL DIMENSIONS ARE IN MM."
        };

        var step = area.Height / (lines.Length + 1);
        var y = area.Top - step;

        foreach (var line in lines)
        {
            Text(line, area.CenterX, y, 0.75, TextAlignment.MiddleCenter);
            y -= step;
        }
    }

    private void DrawRevisionTable(SheetRect area)
    {
        string[] headers = { "REV.", "REVISION NOTE", "DATE", "DRAWN BY", "CHKD. BY", "APPD." };
        double[] fractions = { 0.09, 0.39, 0.13, 0.14, 0.14, 0.11 };

        AddRectangle(area.X, area.Y, area.Width, area.Height, _frame);

        var rowHeight = area.Height / 4.0;

        for (var r = 1; r < 4; r++)
        {
            AddLine(area.X, area.Y + rowHeight * r, area.Right, area.Y + rowHeight * r, _frame);
        }

        var x = area.X;

        for (var i = 0; i < headers.Length; i++)
        {
            var width = area.Width * fractions[i];
            Text(headers[i], x + width / 2.0, area.Y + rowHeight / 2.0, 0.65, TextAlignment.MiddleCenter);
            x += width;
            if (i < headers.Length - 1) AddLine(x, area.Y, x, area.Top, _frame);
        }
    }

    private void DrawTitleBlock(SheetRect area, FabricationTitleBlock info)
    {
        AddRectangle(area.X, area.Y, area.Width, area.Height, _frame);

        (string LeftLabel, string LeftValue, string RightLabel, string RightValue)[] rows =
        {
            ("DRAWN", info.DrawnBy, "PO NO. :-", info.PoNo),
            ("CHECKED", info.CheckedBy, "PROJECT :-", info.Project),
            ("APPROVED", info.ApprovedBy, "CLIENT :-", info.Client),
            ("DATE", info.Date.ToString("dd/MM/yy", CultureInfo.InvariantCulture), "MODEL :-", info.Model),
            ("SCALE", info.Scale, "TITLE :-", info.Title),
            ("JOB NO.", info.JobNo, "DRAWING NO :-", info.DrawingNo + "   REV " + info.Revision)
        };

        var rowHeight = area.Height / (rows.Length + 1.5);
        var companyBottom = area.Y + rowHeight * rows.Length;

        AddLine(area.X, companyBottom, area.Right, companyBottom, _frame);
        Text(info.CompanyName, area.CenterX, (companyBottom + area.Top) / 2.0, 1.2, TextAlignment.MiddleCenter);

        var c1 = area.X + area.Width * 0.14;
        var c2 = area.X + area.Width * 0.30;
        var c3 = area.X + area.Width * 0.52;

        AddLine(c1, area.Y, c1, companyBottom, _frame);
        AddLine(c2, area.Y, c2, companyBottom, _frame);

        for (var i = 0; i < rows.Length; i++)
        {
            var bottom = companyBottom - rowHeight * (i + 1);
            var middle = bottom + rowHeight / 2.0;
            var row = rows[i];

            AddLine(area.X, bottom, area.Right, bottom, _frame);
            Text(row.LeftLabel, area.X + TextHeight * 0.3, middle, 0.7, TextAlignment.MiddleLeft);
            Text(row.LeftValue, c1 + TextHeight * 0.3, middle, 0.7, TextAlignment.MiddleLeft);
            Text(row.RightLabel, c2 + TextHeight * 0.3, middle, 0.7, TextAlignment.MiddleLeft);
            Text(row.RightValue, c3 + TextHeight * 0.3, middle, 0.8, TextAlignment.MiddleLeft);
        }
    }

    // ---------------------------------------------------------------- helpers

    private void AddDimension(Dimension dimension, string? userText)
    {
        if (!string.IsNullOrWhiteSpace(userText)) dimension.UserText = userText;
        Add(dimension, _dim);
    }

    private void AddArrow(double tipX, double tipY, double cos, double sin)
    {
        var length = TextHeight;
        var half = TextHeight * 0.18;
        var baseX = tipX + cos * length;
        var baseY = tipY + sin * length;

        AddLine(tipX, tipY, baseX - sin * half, baseY + cos * half, _dim);
        AddLine(tipX, tipY, baseX + sin * half, baseY - cos * half, _dim);
        AddLine(baseX - sin * half, baseY + cos * half, baseX + sin * half, baseY - cos * half, _dim);
    }

    private void AddLine(double x1, double y1, double x2, double y2, Layer layer) =>
        Add(new Line(new Vector2(x1, y1), new Vector2(x2, y2)), layer);

    private void AddRectangle(double x, double y, double width, double height, Layer layer)
    {
        var corners = new List<Vector2>
        {
            new(x, y),
            new(x + width, y),
            new(x + width, y + height),
            new(x, y + height)
        };

        Add(new Polyline2D(corners, true), layer);
    }

    private void Add(EntityObject entity, Layer layer)
    {
        entity.Layer = layer;

        if (ReferenceEquals(layer, _center) || ReferenceEquals(layer, _hidden))
        {
            entity.LinetypeScale = TextHeight;
        }

        Document.Entities.Add(entity);
    }
}