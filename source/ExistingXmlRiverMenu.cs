using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Infragistics.Windows.Ribbon;
using KeyCollector.Core;
using KeyCollector.Services;

public sealed class ExistingXmlRiverMenu
{
	public const string Caption = "Собрать частоты имеющихся фраз";
    private const string SeasonalityCaption = "Сезонность по маскам XMLRiver";
    private const string QuickSerpCaption = "Быстрый сбор выдачи и позиций";

	private readonly IRibbonManager manager;

	private readonly ICommand phrases;

	private readonly ICommand frequencies;
    private readonly ICommand seasonality;
    private readonly ICommand quickSerp;

	private readonly string iconSource;

	private readonly HashSet<MenuTool> attached = new HashSet<MenuTool>();

	private DispatcherTimer retry;

	private int attempts;

	public ExistingXmlRiverMenu(IRibbonManager manager, ICommand phrases, ICommand frequencies, string iconSource = null,
        ICommand seasonality = null, ICommand quickSerp = null)
	{
		if (manager == null)
		{
			throw new ArgumentNullException("manager");
		}
		if (phrases == null)
		{
			throw new ArgumentNullException("phrases");
		}
		if (frequencies == null)
		{
			throw new ArgumentNullException("frequencies");
		}
		this.manager = manager;
		this.phrases = phrases;
		this.frequencies = frequencies;
        this.seasonality = seasonality;
        this.quickSerp = quickSerp;
		this.iconSource = iconSource;
	}

	public void Start()
	{
		if (TryAttach())
		{
			Stop();
		}
		else
		{
			if (retry != null && retry.IsEnabled)
			{
				return;
			}
			attempts = 0;
			retry = new DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(250.0)
			};
			retry.Tick += (object sender, EventArgs args) =>
			{
				try
				{
					if (TryAttach() || ++attempts >= 40)
					{
						Stop();
						if (attempts >= 40)
						{
							Program.Log("existing XMLRiver menu not found; frequency entry not attached");
						}
					}
				}
				catch (Exception ex)
				{
					Stop();
					Program.Log("existing XMLRiver menu retry failed type=" + ex.GetType().Name);
				}
			};
			retry.Start();
		}
	}

	private void Stop()
	{
		if (retry != null)
		{
			retry.Stop();
		}
	}

	public bool TryAttach()
	{
		HashSet<object> visited = new HashSet<object>();
		List<MenuTool> list = new List<MenuTool>();
		foreach (RibbonTabItem tab in manager.Tabs)
		{
			Visit(tab, visited, list);
		}
		MenuTool menuTool = list.FirstOrDefault((MenuTool menu) => menu.Items.OfType<ButtonTool>().Any((ButtonTool button) => object.ReferenceEquals(button.Command, phrases)));
		if (menuTool == null)
		{
			return false;
		}
		menuTool.Dispatcher.VerifyAccess();
		if (attached.Contains(menuTool))
		{
			return true;
		}
        string icon = iconSource ?? MenuIcon.GetUri(Path.Combine(KCEnvironment.KCAppDataFolder, "XMLRiverNew"));
		if (!menuTool.Items.OfType<ButtonTool>().Any(button => object.Equals(button.Caption, Caption)))
		{
			ButtonTool newItem = manager.CreateButtonTool(Caption, "Parsing.PaidAPI.XMLRiver.ExistingFrequencies", icon, "Частоты за выбранный период", "Выбери период и маски для отмеченных строк или пустых частот.", frequencies, null);
			menuTool.Items.Add(newItem);
		}
        if (seasonality != null && !menuTool.Items.OfType<ButtonTool>().Any(button => object.Equals(button.Caption, SeasonalityCaption)))
            menuTool.Items.Add(manager.CreateButtonTool(SeasonalityCaption, "Parsing.PaidAPI.XMLRiver.Seasonality", icon,
                "Сезонность по маскам XMLRiver", "Динамика отмеченных фраз за выбранный период с разбивкой по месяцам, неделям или дням.", seasonality, null));
        if (quickSerp != null && !menuTool.Items.OfType<ButtonTool>().Any(button => object.Equals(button.Caption, QuickSerpCaption)))
            menuTool.Items.Add(manager.CreateButtonTool(QuickSerpCaption, "Parsing.PaidAPI.XMLRiver.QuickSerp", icon,
                "Быстрый сбор выдачи и позиций", "Яндекс через Search API или живую выдачу XMLRiver.", quickSerp, null));
		attached.Add(menuTool);
		Program.Log("existing XMLRiver menu frequency entry attached; original menu preserved");
		return true;
	}

	private static void Visit(object value, HashSet<object> visited, List<MenuTool> menus)
	{
		if (value == null || value is string || !visited.Add(value))
		{
			return;
		}
		MenuTool menuTool = value as MenuTool;
		if (menuTool != null)
		{
			menus.Add(menuTool);
			Visit(menuTool.Items, visited, menus);
			return;
		}
		RibbonTabItem ribbonTabItem = value as RibbonTabItem;
		if (ribbonTabItem != null)
		{
			Visit(ribbonTabItem.RibbonGroups, visited, menus);
			return;
		}
		RibbonGroup ribbonGroup = value as RibbonGroup;
		if (ribbonGroup != null)
		{
			Visit(ribbonGroup.Items, visited, menus);
			return;
		}
		Panel panel = value as Panel;
		if (panel != null)
		{
			Visit(panel.Children, visited, menus);
			return;
		}
		ContentControl contentControl = value as ContentControl;
		if (contentControl != null)
		{
			Visit(contentControl.Content, visited, menus);
			return;
		}
		IEnumerable enumerable = value as IEnumerable;
		if (enumerable == null)
		{
			return;
		}
		foreach (object item in enumerable)
		{
			Visit(item, visited, menus);
		}
	}
}
