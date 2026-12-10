using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using KeyCollector.Module.YandexBase.Shared.Collections;

internal sealed class RegionPicker : StackPanel
{
    private static readonly Lazy<Dictionary<string, string>> DisplayNames = new Lazy<Dictionary<string, string>>(() =>
        Catalog().ToDictionary(entry => entry.Id.ToString(CultureInfo.InvariantCulture), entry => entry.Name));
    internal sealed class Entry
    {
        public readonly int Id;
        public string Name { get; private set; }

        internal Entry(int id, string name)
        {
            Id = id;
            Name = name;
        }
    }

    private readonly Entry[] entries;
    private readonly ComboBox selector;
    private readonly Button add = new Button { Content = "+ ещё регион", Margin = new Thickness(6, 0, 0, 0) };
    private readonly WrapPanel pinnedList = new WrapPanel { MaxWidth = 350 };
    private readonly List<Entry> pinned = new List<Entry>();
    private readonly bool allowMultiple;

    internal RegionPicker(bool allowMultiple = true)
    {
        this.allowMultiple = allowMultiple;
        entries = Catalog();
        selector = new ComboBox
        {
            ItemsSource = entries,
            DisplayMemberPath = "Name",
            IsEditable = true,
            IsTextSearchEnabled = true,
            MinWidth = 205,
            MaxWidth = 290,
            SelectedIndex = 0,
            ToolTip = allowMultiple
                ? "Начни вводить название или выбери регион из списка. Можно также ввести ID через запятую."
                : "Начни вводить название или выбери регион из списка. Можно также ввести ID."
        };
        TextSearch.SetTextPath(selector, "Name");
        System.Windows.Automation.AutomationProperties.SetName(selector, "Регион Яндекса");
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(selector);
        if (allowMultiple)
            line.Children.Add(add);
        Children.Add(line);
        Children.Add(pinnedList);
        add.IsEnabled = false;
        selector.SelectionChanged += RegionChanged;
        add.Click += AddSelectedRegion;
    }

    internal void Remember(Window window, string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 1024)
                Restore(File.ReadAllText(path));
        }
        catch (IOException error) { Program.Log("region preferences read failed type=" + error.GetType().Name); }
        catch (UnauthorizedAccessException error) { Program.Log("region preferences read failed type=" + error.GetType().Name); }

        window.Closed += (sender, args) =>
        {
            try
            {
                string value = GetRegionList();
                if (allowMultiple || !value.Contains(","))
                    Save(path, value);
            }
            catch (ArgumentException) { }
            catch (IOException error) { Program.Log("region preferences write failed type=" + error.GetType().Name); }
            catch (UnauthorizedAccessException error) { Program.Log("region preferences write failed type=" + error.GetType().Name); }
        };
    }

    private void Restore(string value)
    {
        if (value.Length == 0 || !Regex.IsMatch(value, @"\A[0-9]+(?:,[0-9]+)*\z") ||
            (!allowMultiple && value.Contains(",")))
            return;

        var matches = value.Split(',').Select(id => entries.FirstOrDefault(entry =>
            entry.Id > 0 && entry.Id.ToString(CultureInfo.InvariantCulture) == id)).ToArray();
        if (matches.Any(entry => entry == null))
        {
            selector.SelectedIndex = -1;
            selector.Text = value;
            return;
        }

        foreach (var entry in matches.Take(matches.Length - 1))
            Pin(entry);
        selector.SelectedItem = matches[matches.Length - 1];
    }

    private static void Save(string path, string value)
    {
        if (File.Exists(path) && File.ReadAllText(path) == value)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, value);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static Entry[] Catalog()
    {
        var regions = new YandexSERPRegionItemCollectionFactory().Create()
            .Where(item => item.Id > 0 && !string.IsNullOrWhiteSpace(item.Header))
            .GroupBy(item => item.Id).Select(group => group.First()).ToArray();
        var names = new HashSet<string>(regions.GroupBy(item => item.Header, StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.CurrentCultureIgnoreCase);
        return new[] { new Entry(0, "Все регионы") }.Concat(regions
            .Select(item => new Entry(item.Id, names.Contains(item.Header) ? item.Header + " (" + item.Id + ")" : item.Header))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }

    internal static string DisplayRegionNames(string ids)
    {
        if (string.IsNullOrEmpty(ids))
            return "Все регионы";
        return string.Join(", ", ids.Split(',').Select(id =>
        {
            string name;
            return DisplayNames.Value.TryGetValue(id, out name) ? name : id;
        }));
    }

    internal string GetRegionList()
    {
        var selected = selector.SelectedItem as Entry;
        return FormatRegions(selector.Text, selected, pinned);
    }

    internal static string FormatRegions(string text, Entry selected, IEnumerable<Entry> pinned)
    {
        string value = (text ?? "").Trim();
        var ids = pinned.Select(item => item.Id.ToString(CultureInfo.InvariantCulture)).ToList();
        if (selected != null && string.Equals(value, selected.Name, StringComparison.CurrentCultureIgnoreCase))
        {
            if (selected.Id > 0)
                ids.Add(selected.Id.ToString(CultureInfo.InvariantCulture));
        }
        else if (value.Length > 0)
        {
            if (value.Length > 1024 || !Regex.IsMatch(value, @"\A[0-9]+(?:,[0-9]+)*\z"))
                throw new ArgumentException("Выбери регион из списка или введи числовые ID через запятую.");
            ids.AddRange(value.Split(','));
        }
        string result = string.Join(",", ids.Distinct(StringComparer.Ordinal));
        if (result.Length > 1024)
            throw new ArgumentException("Слишком много регионов в одном запросе.");
        return result;
    }

    private void RegionChanged(object sender, SelectionChangedEventArgs args)
    {
        var selected = selector.SelectedItem as Entry;
        if (selected != null && selected.Id == 0)
        {
            pinned.Clear();
            pinnedList.Children.Clear();
        }
        add.IsEnabled = selected != null && selected.Id > 0 && !pinned.Contains(selected);
    }

    private void AddSelectedRegion(object sender, RoutedEventArgs args)
    {
        var selected = selector.SelectedItem as Entry;
        if (selected == null || selected.Id <= 0 || pinned.Contains(selected))
            return;
        Pin(selected);
        selector.SelectedIndex = -1;
        selector.Text = "";
        selector.Focus();
        selector.IsDropDownOpen = true;
    }

    private void Pin(Entry selected)
    {
        pinned.Add(selected);
        var remove = new Button
        {
            Content = selected.Name + " ×",
            Margin = new Thickness(0, 3, 5, 0),
            ToolTip = "Убрать регион"
        };
        remove.Click += (source, ignored) =>
        {
            pinned.Remove(selected);
            pinnedList.Children.Remove(remove);
            var current = selector.SelectedItem as Entry;
            add.IsEnabled = current != null && current.Id > 0 && !pinned.Contains(current);
        };
        pinnedList.Children.Add(remove);
    }
}
