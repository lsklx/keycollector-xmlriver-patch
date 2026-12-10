using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shell;

internal sealed class WordstatTitleBar : DockPanel
{
    private const double BarHeight = 32;
    private const double ResizeBorder = 5;

    internal static Border Frame(DockPanel content)
    {
        return new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
                new SolidColorBrush(Color.FromRgb(221, 221, 221)),
            SnapsToDevicePixels = true,
            Child = content
        };
    }

    internal WordstatTitleBar(Window window)
    {
        Height = BarHeight;
        Brush foreground = SystemParameters.HighContrast ? SystemColors.ActiveCaptionTextBrush : Brushes.White;
        Background = SystemParameters.HighContrast
            ? SystemColors.ActiveCaptionBrush
            : new SolidColorBrush(Color.FromRgb(89, 131, 213));

        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = BarHeight - ResizeBorder,
            ResizeBorderThickness = new Thickness(ResizeBorder),
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        SetDock(commands, Dock.Right);
        Children.Add(commands);
        var minimize = CaptionButton("\uE921", "Свернуть", foreground, false);
        minimize.Click += (sender, args) => SystemCommands.MinimizeWindow(window);
        commands.Children.Add(minimize);

        var maximize = CaptionButton("\uE922", "Развернуть", foreground, false);
        maximize.Click += (sender, args) =>
        {
            if (window.WindowState == WindowState.Maximized)
                SystemCommands.RestoreWindow(window);
            else
                SystemCommands.MaximizeWindow(window);
        };
        window.StateChanged += (sender, args) =>
        {
            bool maximized = window.WindowState == WindowState.Maximized;
            maximize.Content = maximized ? "\uE923" : "\uE922";
            maximize.ToolTip = maximized ? "Восстановить" : "Развернуть";
            AutomationProperties.SetName(maximize, (string)maximize.ToolTip);
        };
        commands.Children.Add(maximize);

        var close = CaptionButton("\uE8BB", "Закрыть", foreground, true);
        close.Click += (sender, args) => SystemCommands.CloseWindow(window);
        commands.Children.Add(close);

        var title = new TextBlock
        {
            Margin = new Thickness(10, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = foreground,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.SetBinding(TextBlock.TextProperty, new Binding("Title") { Source = window });
        Children.Add(title);
    }

    private static Button CaptionButton(string glyph, string label, Brush foreground, bool isClose)
    {
        var button = new Button
        {
            Content = glyph,
            ToolTip = label,
            Width = 45,
            Background = Brushes.Transparent,
            Foreground = foreground,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10
        };
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, SystemParameters.HighContrast
            ? SystemColors.HighlightBrush
            : new SolidColorBrush(isClose ? Color.FromRgb(196, 43, 28) : Color.FromArgb(45, 255, 255, 255))));
        if (SystemParameters.HighContrast)
            hover.Setters.Add(new Setter(Control.ForegroundProperty, SystemColors.HighlightTextBrush));
        template.Triggers.Add(hover);
        button.Template = template;
        AutomationProperties.SetName(button, label);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }
}
