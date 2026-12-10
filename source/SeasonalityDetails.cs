using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

internal sealed class SeasonalityDetails : TabControl
{
    private readonly DataGrid table = SeasonalityWindow.CreateGrid();
    private readonly SeasonalityChart chart = new SeasonalityChart();
    private readonly SeasonalityChart columns = new SeasonalityChart(true);

    internal SeasonalityDetails()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        SeasonalityWindow.Column(table, "Начало периода", "Date");
        SeasonalityWindow.Column(table, "Запросов", "Count");
        Items.Add(new TabItem { Header = "График", Content = chart });
        Items.Add(new TabItem { Header = "Столбцы", Content = columns });
        Items.Add(new TabItem { Header = "Таблица", Content = table });
        SelectedIndex = 0;
    }

    internal void ShowSeries(SavedSeasonality series)
    {
        var points = series == null ? new SeasonalityPoint[0] : series.Points().ToArray();
        table.ItemsSource = points;
        string grouping = series == null ? null : series.Grouping;
        chart.ShowPoints(points, grouping);
        columns.ShowPoints(points, grouping);
    }

    internal Grid WithResults(DataGrid results)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 115 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 });
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = SystemColors.ControlLightBrush,
            Cursor = Cursors.SizeWE,
            ToolTip = "Изменить ширину списка и графика"
        };
        AutomationProperties.SetName(splitter, "Ширина списка и графика сезонности");
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(this, 2);
        grid.Children.Add(results);
        grid.Children.Add(splitter);
        grid.Children.Add(this);
        return grid;
    }
}

internal sealed class SeasonalityChart : FrameworkElement
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly Typeface Font = new Typeface("Segoe UI");
    private readonly bool columns;
    private SeasonalityPoint[] points = new SeasonalityPoint[0];
    private string grouping;
    private Rect plot;

    internal SeasonalityChart(bool columns = false)
    {
        this.columns = columns;
        AutomationProperties.SetName(this, columns ? "Столбчатый график сезонности" : "График сезонности");
    }

    internal void ShowPoints(SeasonalityPoint[] values, string grouping = "month")
    {
        points = values;
        this.grouping = grouping;
        plot = Rect.Empty;
        ToolTip = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        plot = Rect.Empty;
        if (ActualWidth < 120 || ActualHeight < 68)
            return;

        drawing.DrawRectangle(SystemColors.WindowBrush, null, new Rect(RenderSize));
        if (!points.Any(point => point.Count.HasValue))
        {
            string message = points.Length == 0 ? "Выбери строку сезонности." : "За этот период данных нет.";
            drawing.DrawText(Label(message), new Point(8, 8));
            return;
        }

        double step = Math.Max(1, Math.Ceiling(points.Max(point => point.Count.GetValueOrDefault()) / 4.0));
        double top = step * 4;
        double left = Label(top.ToString("N0", Culture)).Width + 18;
        if (ActualWidth <= left + 14)
            return;
        plot = new Rect(left, 12, ActualWidth - left - 12, ActualHeight - 36);
        var grid = new Pen(SystemColors.ControlLightBrush, 1);
        for (int tick = 0; tick <= 4; tick++)
        {
            double y = plot.Bottom - plot.Height * tick / 4.0;
            drawing.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Label((tick * step).ToString("N0", Culture));
            drawing.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        Brush brush = SystemParameters.HighContrast ? SystemColors.HighlightBrush
            : new SolidColorBrush(Color.FromRgb(57, 96, 167));
        var line = new Pen(brush, 2);
        double barWidth = Math.Min(30, plot.Width * 0.72 / points.Length);
        Point? previous = null;
        for (int i = 0; i < points.Length; i++)
        {
            var value = points[i].Count;
            if (!value.HasValue)
            {
                previous = null;
                continue;
            }
            var current = new Point(X(i), plot.Bottom - plot.Height * value.Value / top);
            if (columns)
            {
                if (value.Value == 0)
                    drawing.DrawLine(line, new Point(current.X - barWidth / 2, plot.Bottom), new Point(current.X + barWidth / 2, plot.Bottom));
                else
                    drawing.DrawRectangle(brush, null, new Rect(current.X - barWidth / 2, current.Y, barWidth, plot.Bottom - current.Y));
                continue;
            }
            if (previous.HasValue)
                drawing.DrawLine(line, previous.Value, current);
            if (!previous.HasValue || i == points.Length - 1 || !points[i + 1].Count.HasValue || points.Length <= 24)
                drawing.DrawEllipse(brush, null, current, 2.5, 2.5);
            previous = current;
        }

        int labels = Math.Min(points.Length, Math.Max(1, (int)plot.Width / 90 + 1));
        for (int i = 0; i < labels; i++)
        {
            int index = labels == 1 ? 0 : (int)Math.Round((points.Length - 1.0) * i / (labels - 1));
            var label = Label(FormatDate(points[index].Date, grouping));
            double x = Math.Max(0, Math.Min(X(index) - label.Width / 2, ActualWidth - label.Width));
            drawing.DrawText(label, new Point(x, plot.Bottom + 5));
        }
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (plot.IsEmpty)
            return;
        Point position = args.GetPosition(this);
        if (!plot.Contains(position))
        {
            ToolTip = null;
            return;
        }
        double scale = (position.X - plot.Left) / plot.Width;
        int index = columns ? Math.Min(points.Length - 1, (int)(points.Length * scale)) :
            (int)Math.Round((points.Length - 1) * scale);
        var point = points[index];
        string value = point.Count.HasValue ? point.Count.Value.ToString("N0", Culture) + " запросов" : "нет данных";
        string hint = FormatDate(point.Date, grouping) + " — " + value;
        if (!Equals(ToolTip, hint))
            ToolTip = hint;
    }

    private double X(int index)
    {
        if (columns)
            return plot.Left + plot.Width * (index + 0.5) / points.Length;
        return points.Length == 1 ? plot.Left + plot.Width / 2 : plot.Left + plot.Width * index / (points.Length - 1);
    }

    internal static string FormatDate(string date, string grouping)
    {
        var value = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return grouping == "month"
            ? Culture.DateTimeFormat.GetMonthName(value.Month).ToLower(Culture) + " " + value.ToString("yyyy", Culture)
            : value.ToString("dd.MM.yyyy", Culture);
    }

    private FormattedText Label(string text)
    {
        return new FormattedText(text, Culture, FlowDirection.LeftToRight, Font, 11,
            SystemColors.WindowTextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}
