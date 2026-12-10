using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Infragistics.Windows.Ribbon;

public sealed class ExistingMenuActivation
{
	private readonly XamRibbon ribbon;

	private readonly Action attach;

	private bool registered;

	public ExistingMenuActivation(XamRibbon ribbon, Action attach)
	{
		if (ribbon == null)
		{
			throw new ArgumentNullException("ribbon");
		}
		if (attach == null)
		{
			throw new ArgumentNullException("attach");
		}
		this.ribbon = ribbon;
		this.attach = attach;
	}

	public void Start()
	{
		if (!registered)
		{
			DependencyPropertyDescriptor.FromProperty(XamRibbon.SelectedTabProperty, typeof(XamRibbon)).AddValueChanged(ribbon, OnSelected);
			registered = true;
		}
		AttachIfSelected();
	}

	private void OnSelected(object sender, EventArgs args)
	{
		((DispatcherObject)(object)ribbon).Dispatcher.BeginInvoke(new Action(AttachIfSelected), DispatcherPriority.ApplicationIdle);
	}

	private void AttachIfSelected()
	{
		RibbonTabItem selectedTab = ribbon.SelectedTab;
		if (selectedTab != null && (((FrameworkElement)(object)selectedTab).Name == "ParsingRibbonTabItem" || object.Equals(((HeaderedContentControl)(object)selectedTab).Header, "Парсинг")))
		{
			attach();
		}
	}
}
