using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Windows.Threading;
using System.Threading.Tasks;
using Infragistics.Windows.DataPresenter;
using KeyCollector.Controls;
using KeyCollector.Models;
using KeyCollector.Modules.Providers;
using KeyCollector.Modules.Providers.Models;
using KeyCollector.Providers.Models;
using KeyCollector.Project;
using KeyCollector.Services;

public sealed class XmlRiverFrequencyItemData : ModuleProvidedKeywordItemDataBase
{
    private readonly Dictionary<string, long?> values;

    internal XmlRiverFrequencyItemData(Dictionary<string, long?> values)
    {
        this.values = values;
    }

    private long? Read(string column)
    {
        long? value;
        return values.TryGetValue(column, out value) ? value : null;
    }

    public long? XRMonthBase { get { return Read("XRMonthBase"); } }
    public long? XRMonthQuote { get { return Read("XRMonthQuote"); } }
    public long? XRMonthExact { get { return Read("XRMonthExact"); } }
    public long? XRMonthMask { get { return Read("XRMonthMask"); } }
    public long? XRYearBase { get { return Read("XRYearBase"); } }
    public long? XRYearQuote { get { return Read("XRYearQuote"); } }
    public long? XRYearExact { get { return Read("XRYearExact"); } }
    public long? XRYearMask { get { return Read("XRYearMask"); } }
    public long? XRYearBaseDays { get { return Read("XRYearBaseDays"); } }
    public long? XRYearQuoteDays { get { return Read("XRYearQuoteDays"); } }
    public long? XRYearExactDays { get { return Read("XRYearExactDays"); } }
    public long? XRYearMaskDays { get { return Read("XRYearMaskDays"); } }
}

internal sealed class XmlRiverFrequencyColumns : ModuleKeywordItemDataProvider
{
    private static readonly string[] Names = { "Базовая", "\"\"", "\"!\"", "[\"!\"]" };
    private static readonly string[] PreviousNames = { "QUERY", "\"QUERY\"", "\"!QUERY\"", "Своя маска" };
    private static readonly string[] AllFields = XmlRiverFrequencyStore.MonthFields.Concat(XmlRiverFrequencyStore.YearFields)
        .Concat(XmlRiverFrequencyStore.CoverageFields).ToArray();
    private readonly FrequencyGridValues gridValues = new FrequencyGridValues(AllFields);
    private readonly Dictionary<string, MultiBinding> bindings = new Dictionary<string, MultiBinding>();

    internal XmlRiverFrequencyColumns(string moduleName, int moduleIndex) : base(moduleName, moduleIndex) { }

    internal void Register(IUIComponentService components, string icon)
    {
        var grid = components.DataGridManager;
        for (int i = 0; i < Names.Length; i++)
        {
            RegisterField(grid, XmlRiverFrequencyStore.MonthFields[i], Names[i] + " · месяц", "Последний полный календарный месяц.", icon);
            RegisterField(grid, XmlRiverFrequencyStore.YearFields[i], Names[i] + " · 12 мес.", "Сумма по известным датам за последние 12 полных календарных месяцев.", icon);
            RegisterField(grid, XmlRiverFrequencyStore.CoverageFields[i], Names[i] + " · дней", "Число дней с данными в колонке за 12 месяцев.", icon);
        }
        components.RegisterKeywordItemDataProvider(this);
    }

    private void RegisterField(IDataGridManager grid, string column, string title, string hint, string icon)
    {
        var field = grid.CreateDataGridField(column, XmlRiverFrequencyStore.Table, column, ModuleName,
            ModuleIndex, typeof(long?), false, new FieldLabel(title, title, "XMLRiver. " + hint, icon), column);
        ConfigureBinding(field, column);
        field.FieldMetadata.AutoAppendLeftJOINSQLPart = true;
        AddAssociateFieldName(field.Name);
        grid.RegisterField(field);
    }

    private void ConfigureBinding(FieldEx field, string column)
    {
        string path = "[" + ModuleIndex.ToString(CultureInfo.InvariantCulture) + "]." + column;
        field.FieldMetadata.DataItemPropertyPath = path;
        MultiBinding binding;
        if (!bindings.TryGetValue(column, out binding))
        {
            binding = gridValues.Bind(Array.IndexOf(AllFields, column));
            bindings.Add(column, binding);
        }
        if (!ReferenceEquals(field.AlternateBinding, binding))
            field.AlternateBinding = binding;
        if (field.BindingType != BindingType.UseAlternateBinding)
            field.BindingType = BindingType.UseAlternateBinding;
    }

    internal void UpdateGrid(IDataGridManager grid, IProjectManager project)
    {
        gridValues.SetProject(project);
        var registered = grid.RegisteredFields.OfType<FieldEx>().Where(field => AllFields.Contains(field.DbColumnName)).ToArray();
        var live = grid.GetFields().OfType<FieldEx>().Where(field => AllFields.Contains(field.DbColumnName)).ToArray();
        bool labelsUpdated = false;
        foreach (FieldEx field in registered.Concat(live).Distinct())
        {
            string column = field.DbColumnName;
            ConfigureBinding(field, column);
            labelsUpdated |= UpdateLabel(field.LabelData, field.DefaultLabelData, column);
        }
        if (labelsUpdated)
            grid.SaveFieldLabelSettings();
        Program.Log("XMLRiver grid columns registered=" + registered.Length + " in layout=" + live.Length +
            " module index=" + ModuleIndex + " updated labels=" + labelsUpdated);
    }

    internal static bool UpdateLabel(FieldLabel label, FieldLabel defaults, string column)
    {
        if (label == null || defaults == null)
            return false;
        int slot = Array.IndexOf(AllFields, column) % Names.Length;
        if (slot < 0)
            return false;
        bool changed = false;
        if (IsOldDefault(label.Header, defaults.Header, slot))
        {
            label.Header = defaults.Header;
            changed = true;
        }
        if (IsOldDefault(label.FullHeader, defaults.FullHeader, slot))
        {
            label.FullHeader = defaults.FullHeader;
            changed = true;
        }
        if (string.IsNullOrEmpty(label.IconPath) && !string.IsNullOrEmpty(defaults.IconPath))
        {
            label.IconPath = defaults.IconPath;
            changed = true;
        }
        return changed;
    }

    private static bool IsOldDefault(string value, string current, int slot)
    {
        return value == "XMLRiver " + current ||
            (value != null && value.StartsWith("XMLRiver " + PreviousNames[slot] + " · ", StringComparison.Ordinal));
    }

    public override bool PrepareReading(Dictionary<string, int> fieldIndexesMap)
    {
        return AllFields.Any(column => FindIndex(fieldIndexesMap, column) >= 0);
    }

    public override void FillModuleSpecificKeywordData(DbDataReader dataReader, Dictionary<string, int> fieldIndexesMap, IKeywordItem keywordItem)
    {
        var values = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (string column in AllFields)
        {
            int index = FindIndex(fieldIndexesMap, column);
            if (index >= 0 && !dataReader.IsDBNull(index))
                values[column] = dataReader.GetInt64(index);
        }
        keywordItem[ModuleIndex] = new XmlRiverFrequencyItemData(values);
    }

    private static int FindIndex(Dictionary<string, int> indexes, string column)
    {
        int index;
        return indexes.TryGetValue(column, out index) ||
            indexes.TryGetValue(XmlRiverFrequencyStore.Table + "." + column, out index) ? index : -1;
    }
}

internal sealed class FrequencyGridValues : INotifyPropertyChanged, IMultiValueConverter
{
    private readonly string[] columns;
    private readonly DispatcherTimer timer;
    private readonly HashSet<long> changedIds = new HashSet<long>();
    private readonly Dictionary<long, long?[]> rows = new Dictionary<long, long?[]>();
    private IProjectManager project;
    private bool reload;
    private bool loading;

    public int Revision { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    internal FrequencyGridValues(string[] columns)
    {
        this.columns = columns;
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += Reload;
        XmlRiverFrequencyStore.GridChanged += QueueChange;
    }

    internal MultiBinding Bind(int column)
    {
        var binding = new MultiBinding { Mode = BindingMode.OneWay, Converter = this, ConverterParameter = column };
        binding.Bindings.Add(new Binding());
        binding.Bindings.Add(new Binding("Revision") { Source = this });
        return binding;
    }

    internal void SetProject(IProjectManager current)
    {
        if (ReferenceEquals(project, current))
            return;
        project = current;
        changedIds.Clear();
        rows.Clear();
        NotifyChanged();
        reload = current != null;
        if (reload)
            timer.Start();
    }

    private void QueueChange(IProjectManager source, long? keywordId)
    {
        if (timer.Dispatcher.HasShutdownStarted)
            return;
        timer.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            if (!ReferenceEquals(source, project))
                return;
            if (keywordId.HasValue)
                changedIds.Add(keywordId.Value);
            else
                reload = true;
            timer.Start();
        }));
    }

    private async void Reload(object sender, EventArgs args)
    {
        timer.Stop();
        var current = project;
        if (loading || current == null || (!reload && changedIds.Count == 0))
            return;
        loading = true;
        bool all = reload;
        var ids = all ? new long[0] : changedIds.ToArray();
        reload = false;
        changedIds.Clear();
        bool failed = false;
        try
        {
            var data = await Task.Run(() => new XmlRiverFrequencyStore(current).ReadGrid(columns, ids));
            if (!ReferenceEquals(current, project))
                return;
            if (all)
                rows.Clear();
            else
                foreach (long id in ids)
                    rows.Remove(id);
            foreach (var row in data)
                rows[row.Key] = row.Value;
            NotifyChanged();
            if (all)
                Program.Log("XMLRiver grid loaded saved frequency rows=" + rows.Count);
        }
        catch (Exception error)
        {
            failed = true;
            Program.Log("XMLRiver grid frequency read failed type=" + error.GetType().Name);
            if (ReferenceEquals(project, current) && all)
                reload = true;
        }
        finally
        {
            loading = false;
            if (changedIds.Count != 0 || (reload && (!failed || !ReferenceEquals(current, project))))
                timer.Start();
        }
    }

    private void NotifyChanged()
    {
        Revision++;
        var changed = PropertyChanged;
        if (changed != null)
            changed(this, new PropertyChangedEventArgs("Revision"));
    }

    public object Convert(object[] values, Type targetType, object column, CultureInfo culture)
    {
        var keyword = values[0] as IKeywordItem;
        long?[] frequencies;
        return keyword != null && ReferenceEquals(keyword.KeywordsManager.ProjectManager, project) &&
            rows.TryGetValue(keyword.Id, out frequencies) ? frequencies[(int)column] : null;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
