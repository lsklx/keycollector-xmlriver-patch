using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Castle.DynamicProxy;
using Infragistics.Windows.DockManager;
using Infragistics.Windows.Ribbon;
using KeyCollector.Core;
using KeyCollector.Models;
using KeyCollector.Module.SERP.Shared.Models;
using KeyCollector.Module.SERP.Shared.Models.Data;
using KeyCollector.Module.SERP.Shared.Models.Position;
using KeyCollector.Module.SERP.Shared.Parsing;
using KeyCollector.Module.SERP.Shared.Project;
using KeyCollector.Module.XMLRiver.Models;
using KeyCollector.Modules;
using KeyCollector.Parsing;
using KeyCollector.Project;
using KeyCollector.Services;
using KeyCollector.Tasks.Decorators;
using Ninject;
using Ninject.Parameters;
using Prism.Commands;
using Prism.Ioc;
using Prism.Modularity;

[Module(ModuleName = "XMLRiverNewCompatibility", OnDemand = false)]
[ModuleDependency("XMLRiverModule")]
public sealed class NativeWordstatModule : AModule
{
	private sealed class ModuleInfoData : IModuleMetadata
	{
		public string Name
		{
			get
			{
				return "XMLRiver Wordstat New compatibility";
			}
		}

		public string Description
		{
			get
			{
				return "Штатный сбор фраз XMLRiver: база и автоматическая частота с кавычками и восклицательными знаками";
			}
		}

		public string URL
		{
			get
			{
				return "https://xmlriver.com/apiwordstatnew/apiwn-connect/";
			}
		}

		public string Notes
		{
			get
			{
				return "Existing XMLRiver menu includes frequency command; native phrase and existing-row tasks";
			}
		}

		public string Hash
		{
			get
			{
				return "d620ec37d49445fba2178b8497941c90";
			}
		}

		public string Version
		{
			get
			{
				return "1.3";
			}
		}
	}

	private readonly ModuleInfoData metadata = new ModuleInfoData();

	private bool bound;

	private ExistingXmlRiverMenu menuExtension;

	private ExistingMenuActivation menuActivation;

    private IProjectManager activeProject;
    private SimpleClientProvider clientProvider;
    private SeasonalityPanel seasonalityPanel;
    private bool seasonalityPanelRestored;
    private XmlRiverFrequencyColumns frequencyColumns;
    private readonly ProjectToolWindows frequencyWindows = new ProjectToolWindows();
    private readonly ProjectToolWindows serpWindows = new ProjectToolWindows();

	public override string Name
	{
		get
		{
			return "XMLRiverNewCompatibility";
		}
	}

	public override IModuleMetadata Metadata
	{
		get
		{
			return metadata;
		}
	}

	public NativeWordstatModule(IKernel kernel)
		: base(kernel)
	{
	}

	protected override void InitializeKernel()
	{
	}

	public override void OnInitialized(IContainerProvider containerProvider)
	{
		base.OnInitialized(containerProvider);
		Bind();
		ScheduleMenuAttachment();
	}

	public override void OnAfterProjectLoaded(IProjectManager projectManager)
	{
        activeProject = projectManager;
		Bind();
		ScheduleMenuAttachment();
	}

    public override void OnBeforeProjectClosed(IProject project)
    {
        base.OnBeforeProjectClosed(project);
        var manager = project == null ? null : project.ProjectManager;
        if (manager == null)
            return;
        if (ReferenceEquals(activeProject, manager))
            activeProject = null;
        var current = Application.Current;
        if (current == null || current.Dispatcher.HasShutdownStarted)
            return;
        Action close = () =>
        {
            frequencyWindows.Close(manager);
            serpWindows.Close(manager);
        };
        if (current.Dispatcher.CheckAccess())
            close();
        else
            current.Dispatcher.BeginInvoke(close, DispatcherPriority.Send);
    }

    public override void InitializeProjectStructure(IProjectManager projectManager)
    {
        base.InitializeProjectStructure(projectManager);
        new XmlRiverFrequencyStore(projectManager).Initialize();
    }

    protected override void ConfigureUIComponents(IUIComponentService uiComponentService)
    {
        base.ConfigureUIComponents(uiComponentService);
        if (frequencyColumns != null)
            return;
        try
        {
            var columns = new XmlRiverFrequencyColumns(Name, ModuleLoadingIndex);
            columns.Register(uiComponentService, XmlRiverIcon());
            frequencyColumns = columns;
            Program.Log("XMLRiver monthly and rolling frequency columns registered");
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver frequency column registration failed type=" + error.GetType().Name);
        }
    }

	private void ScheduleMenuAttachment()
	{
		Application current = Application.Current;
		if (current == null || current.Dispatcher.HasShutdownStarted)
		{
			return;
		}
		current.Dispatcher.BeginInvoke((Action)(() =>
		{
			try
			{
				var components = Kernel.Get<IUIComponentService>(new IParameter[0]);
				IRibbonManager manager = components.RibbonManager;
                AttachSeasonalityPanelEntry(manager);
                RestoreSeasonalityPanel();
				if (menuActivation == null)
				{
					menuActivation = new ExistingMenuActivation(manager.Ribbon, () =>
					{
						AttachMenu(manager);
					});
				}
				menuActivation.Start();
                if (frequencyColumns != null)
                    frequencyColumns.UpdateGrid(components.DataGridManager, activeProject);
			}
			catch (Exception ex)
			{
				Program.Log("existing XMLRiver menu attachment failed type=" + ex.GetType().Name);
			}
		}), DispatcherPriority.ApplicationIdle);
	}

	private void AttachMenu(IRibbonManager manager)
	{
		try
		{
			if (menuExtension == null)
			{
				AModule aModule = Kernel.Get<IModuleController>(new IParameter[0]).AttachedModules.FirstOrDefault((AModule m) => m.GetType().FullName == "KeyCollector.Module.XMLRiver.XMLRiverModule");
				if (aModule == null)
				{
					return;
				}
				ICommand phrases = (ICommand)aModule.GetType().GetProperty("OpenKeywordsParsingDialogCommand").GetValue(aModule, null);
				menuExtension = new ExistingXmlRiverMenu(manager, phrases, new DelegateCommand(ShowWordstatWindow),
                    quickSerp: new DelegateCommand(ShowQuickSerpWindow));
			}
			menuExtension.Start();
		}
		catch (Exception ex)
		{
			Program.Log("deferred existing XMLRiver menu attachment failed type=" + ex.GetType().Name);
		}
	}

    private void AttachSeasonalityPanelEntry(IRibbonManager manager)
    {
        try
        {
            var panels = manager.ShowAdditionalPanelsItemSource;
            if (panels.OfType<ButtonTool>().Any(button => Equals(button.Caption, SeasonalityPanel.Caption)))
                return;
            panels.Add(manager.CreateButtonTool(SeasonalityPanel.Caption, "View.XMLRiver.Seasonality", XmlRiverIcon(),
                SeasonalityPanel.Caption, "История и суммарная сезонность выделенных фраз.",
                new DelegateCommand(ShowSeasonalityPanel), null));
            Program.Log("seasonality panel menu entry attached");
        }
        catch (Exception error)
        {
            Program.Log("seasonality panel menu attachment failed type=" + error.GetType().Name);
        }
    }

    private void ShowWordstatWindow()
    {
        var project = activeProject;
        if (project == null || clientProvider == null)
        {
            MessageBox.Show("Открой проект Key Collector.", ExistingXmlRiverMenu.Caption);
            return;
        }
        try
        {
            if (frequencyWindows.TryActivate(project))
                return;
            var groupManager = project.KeywordGroupManager;
            var group = groupManager.ActiveKeywordGroup as KeywordGroup;
            var window = new SeasonalityWindow(project, clientProvider,
                frequencyColumns == null ? (Func<Task>)null : () => RefreshFrequencies(project), groupManager.GetActiveKeywordGroupIds(),
                group == null ? null : group.Header, RegionPreferences("seasonality"),
                () => { if (ReferenceEquals(activeProject, project) && seasonalityPanel != null) seasonalityPanel.Refresh(); });
            frequencyWindows.Show(project, window, Application.Current.MainWindow);
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver batch window failed type=" + error.GetType().Name);
            MessageBox.Show("Не удалось открыть окно XMLRiver: " + error.GetType().Name + ".", "XMLRiver");
        }
    }

    private void ShowSeasonalityPanel()
    {
        OpenSeasonalityPanel(true);
    }

    private void RestoreSeasonalityPanel()
    {
        if (seasonalityPanelRestored)
            return;

        if (File.Exists(SeasonalityPanelHiddenPreference()))
        {
            seasonalityPanelRestored = true;
            return;
        }

        OpenSeasonalityPanel(false);
    }

    private static string SeasonalityPanelHiddenPreference()
    {
        return Path.Combine(KCEnvironment.KCAppDataFolder, "XMLRiverNew", "preferences", "seasonality-panel-hidden");
    }

    private static void RememberSeasonalityPanelHidden(bool hidden)
    {
        try
        {
            string path = SeasonalityPanelHiddenPreference();
            if (hidden)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, string.Empty);
            }
            else
                File.Delete(path);
        }
        catch (Exception error)
        {
            Program.Log("seasonality panel preference failed type=" + error.GetType().Name);
        }
    }

    private void OpenSeasonalityPanel(bool activate)
    {
        try
        {
            var components = Kernel.Get<IUIComponentService>();
            var dock = components.DockManagerHelper;
            ContentPane pane;
            if (!dock.TryFindContentPane(SeasonalityPanel.PaneName, out pane))
            {
                seasonalityPanel = new SeasonalityPanel(components.DataGridManager, () => activeProject);
                pane = dock.AddContentPane(new AdditionalContentPaneCreationParameters(AdditionalContentPaneAreaTarget.DefaultBottom)
                {
                    Name = SeasonalityPanel.PaneName,
                    Header = SeasonalityPanel.Caption,
                    IconPath = XmlRiverIcon(),
                    Content = seasonalityPanel,
                    AutoRemoveWhenClosed = true,
                    BeforeCloseAction = closed =>
                    {
                        seasonalityPanel = null;
                        if (!Application.Current.Dispatcher.HasShutdownStarted)
                            RememberSeasonalityPanelHidden(true);
                    }
                });
            }
            pane.Visibility = Visibility.Visible;
            seasonalityPanelRestored = true;
            if (activate)
            {
                pane.Activate();
                RememberSeasonalityPanelHidden(false);
            }
            if (seasonalityPanel != null)
                seasonalityPanel.Refresh();
            Program.Log("seasonality panel opened");
        }
        catch (Exception error)
        {
            Program.Log("seasonality panel opening failed type=" + error.GetType().Name);
            if (activate)
                MessageBox.Show("Не удалось открыть панель сезонности XMLRiver.", "XMLRiver");
        }
    }

    private static string XmlRiverIcon()
    {
        return MenuIcon.GetUri(Path.Combine(KCEnvironment.KCAppDataFolder, "XMLRiverNew"));
    }

    private void ShowQuickSerpWindow()
    {
        var project = activeProject;
        if (project == null || clientProvider == null)
        {
            MessageBox.Show("Открой проект Key Collector.", "XMLRiver");
            return;
        }
        try
        {
            if (serpWindows.TryActivate(project))
                return;
            var modules = Kernel.Get<IModuleController>().AttachedModules;
            var kernelProperty = typeof(AModule).GetProperty("Kernel", BindingFlags.Instance | BindingFlags.NonPublic);
            var kernels = new[] { Kernel }.Concat(modules
                .Where(module => module.GetType().FullName.StartsWith("KeyCollector.Module.SERP", StringComparison.Ordinal))
                .Select(module => (IKernel)kernelProperty.GetValue(module, null))).Where(kernel => kernel != null).Distinct().ToArray();
            var engines = ResolveSerpService<ISearchEngineInfoManager>(kernels);
            var parsing = ResolveSerpService<IParsingProjectManagerFactory>(kernels);
            var serp = ResolveSerpService<ISERPParsingProjectManagerFactory>(kernels);
            ISearchEngineInfo engine;
            if (engines == null || parsing == null || serp == null ||
                !engines.TryGetProjectSearchEngineInfo("Yandex", out engine) ||
                !(engine is ISERPDataSupportedSearchEngineInfo) || !(engine is ISERPPositionSupportedSearchEngineInfo))
                throw new InvalidOperationException("Native Yandex SERP services unavailable.");
            var nativeSerp = engines.GetType().Assembly;
            var settingsType = nativeSerp.GetType("KeyCollector.Module.SERP.Models.ISERPModuleSettings");
            var writeSecondaryData = settingsType == null ? null : settingsType.GetProperty("WriteSecondaryData");
            var settings = writeSecondaryData == null ? null : kernels.Select(kernel => kernel.TryGet(settingsType)).FirstOrDefault(value => value != null);
            if (settings == null)
                Program.Log("Native SERP secondary data setting unavailable");
            var calculatorType = nativeSerp.GetType("KeyCollector.Module.SERP.Services.Data.ISERPDataCalculationServiceFactory", true);
            var calculatorFactory = kernels.Select(kernel => kernel.TryGet(calculatorType)).FirstOrDefault(value => value != null);
            if (calculatorFactory == null)
                throw new InvalidOperationException("Native SERP calculation service unavailable.");
            var createCalculator = calculatorType.GetMethod("Create");
            var calculate = createCalculator.ReturnType.GetMethod("CalculateSERPData");
            var store = new QuickSerpProject(project, parsing, serp, engine, () =>
            {
                var calculator = createCalculator.Invoke(calculatorFactory, null);
                return (data, phrase) => (SERPCalculatedData)calculate.Invoke(calculator, new object[] { data, phrase, false });
            });
            var groups = project.KeywordGroupManager;
            var group = groups.ActiveKeywordGroup as KeywordGroup;
            var window = new QuickSerpWindow(new SeasonalityStore(project), new QuickSerpJobStore(project), store, clientProvider,
                groups.GetActiveKeywordGroupIds(), group == null ? null : group.Header, () => RefreshFrequencies(project),
                ToolPreferencePath("quick-serp-region"), () => settings != null && (bool)writeSecondaryData.GetValue(settings, null),
                ToolPreferencePath("quick-serp-site"));
            serpWindows.Show(project, window, Application.Current.MainWindow);
        }
        catch (Exception error)
        {
            Program.Log("XMLRiver quick SERP window failed type=" + error.GetType().Name);
            MessageBox.Show("Не удалось открыть сбор выдачи. Проверь, что в Key Collector доступен штатный модуль Яндекса.", "XMLRiver");
        }
    }

    private static T ResolveSerpService<T>(IKernel[] kernels) where T : class
    {
        foreach (var kernel in kernels)
        {
            var service = kernel.TryGet<T>();
            if (service != null)
                return service;
        }
        return null;
    }

    private static string RegionPreferences(string window)
    {
        return ToolPreferencePath(window + "-region");
    }

    private static string ToolPreferencePath(string name)
    {
        return Path.Combine(KCEnvironment.KCAppDataFolder, "XMLRiverNew", "preferences", name + ".txt");
    }

    private Task RefreshFrequencies(IProjectManager project)
    {
        if (!ReferenceEquals(activeProject, project))
            return Task.FromResult(false);
        var group = project.KeywordGroupManager.ActiveKeywordGroup;
        var manager = group == null ? null : group.KeywordManager;
        return manager == null || !manager.IsDataSourceInitialized
            ? Task.FromResult(false)
            : manager.RefreshDataProviderAndDataSourceCollectionDataAsync();
    }

	private void Bind()
	{
		if (bound)
		{
			return;
		}
		Program.SetLogDirectory(Path.Combine(KCEnvironment.KCAppDataFolder, "XMLRiverNew", "logs"));
		AModule aModule = Kernel.Get<IModuleController>(new IParameter[0]).AttachedModules.FirstOrDefault((AModule m) => m.GetType().FullName == "KeyCollector.Module.XMLRiver.XMLRiverModule");
		if (aModule == null)
		{
			Program.Log("native module waiting for XMLRiver");
			return;
		}
		IKernel kernel = (IKernel)typeof(AModule).GetProperty("Kernel", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(aModule, null);
		IXMLRiverSettings settings = kernel.Get<IXMLRiverSettings>(new IParameter[0]);
		if (settings.MaxBaseFrequencyWhenParsingKeywords <= 0)
		{
			settings.MaxBaseFrequencyWhenParsingKeywords = 1000000L;
		}
		if (settings.MaxPageIndexToParse <= 0)
		{
			settings.MaxPageIndexToParse = 40;
		}
		NormalizeUrl(settings);
		INotifyPropertyChanged notifyPropertyChanged = settings as INotifyPropertyChanged;
		if (notifyPropertyChanged != null)
		{
			notifyPropertyChanged.PropertyChanged += (object sender, PropertyChangedEventArgs args) =>
			{
				if (args.PropertyName == "WordstatAPIURL")
				{
					NormalizeUrl(settings);
				}
			};
		}
		Type type = aModule.GetType().Assembly.GetType("KeyCollector.Module.XMLRiver.Services.IXMLRiver", true);
		SimpleClientProvider provider = new SimpleClientProvider(settings);
        clientProvider = provider;
		object value = new ProxyGenerator().CreateInterfaceProxyWithoutTarget(type, new NativeWordstatInterceptor(provider));
		kernel.Rebind(type).ToConstant(value);
		Type type2 = aModule.GetType().Assembly.GetType("KeyCollector.Module.XMLRiver.Parsing.Keywords.IKeywordsParsingSettingsFactory", true);
		object target = kernel.Get(type2);
		kernel.Rebind(type2).ToConstant(new ProxyGenerator().CreateInterfaceProxyWithTarget(type2, target, new NativeTaskSettingsInterceptor()));
		Type type3 = aModule.GetType().Assembly.GetType("KeyCollector.Module.XMLRiver.Parsing.Keywords.IKeywordsParserFactory", true);
		object target2 = kernel.Get(type3);
		kernel.Rebind(type3).ToConstant(new ProxyGenerator().CreateInterfaceProxyWithTarget(type3, target2, new AutoStrictParserFactory(provider)));
		Type type4 = aModule.GetType().Assembly.GetType("KeyCollector.Module.XMLRiver.Parsing.KeywordDashboard.IKeywordDashboardParserFactory", true);
		object target3 = kernel.Get(type4);
		kernel.Rebind(type4).ToConstant(new ProxyGenerator().CreateInterfaceProxyWithTarget(type4, target3, new ExistingKeywordParserFactory(provider)));
		IParsingTaskFactory target4 = kernel.Get<IParsingTaskFactory>(new IParameter[0]);
		kernel.Rebind<IParsingTaskFactory>().ToConstant(new ProxyGenerator().CreateInterfaceProxyWithTarget(target4, new ExistingKeywordQueueCompatibility()));
		bound = true;
		Program.Log("native XMLRiver service registered; phrase parsing and existing-keyword frequencies; max frequency=" + settings.MaxBaseFrequencyWhenParsingKeywords + " pages=" + settings.MaxPageIndexToParse);
	}

	private static void NormalizeUrl(IXMLRiverSettings settings)
	{
		Uri result;
		if (Uri.TryCreate(settings.WordstatAPIURL, UriKind.Absolute, out result) && result.Host == "xmlriver.com" && result.AbsolutePath == "/wordstat/new/json")
		{
			UriBuilder uriBuilder = new UriBuilder(result);
			uriBuilder.Scheme = "https";
			uriBuilder.Port = -1;
			uriBuilder.Path = "/wordstat/json";
			UriBuilder uriBuilder2 = uriBuilder;
			settings.WordstatAPIURL = uriBuilder2.Uri.AbsoluteUri;
		}
	}
}
