using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TTDeployTool.Controller.Desktop.Core.ViewModels;

namespace TTDeployTool.Controller.Desktop;

/// <summary>
/// Core が作るメニューの項目（<see cref="RowMenuItem"/>）を MenuFlyout に並べる（行の右クリック・アカウントのメニュー。No.89・No.94）。
/// StartsGroup の前に区切りの線、IsDanger は赤、押せない項目は押せなくする。AutomationId は「Menu.」+ Id。
/// </summary>
internal static class MenuItems
{
    public static void AddTo(MenuFlyout menu, IReadOnlyList<RowMenuItem> items)
    {
        foreach (var item in items)
        {
            if (item.StartsGroup)
                menu.Items.Add(new MenuFlyoutSeparator());
            var entry = new MenuFlyoutItem { Text = item.Label, IsEnabled = item.IsEnabled };
            AutomationProperties.SetAutomationId(entry, "Menu." + item.Id);
            if (item.IsDanger)
                entry.Foreground = (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["SystemFillColorCriticalBrush"];
            entry.Click += (_, _) => _ = item.Run();
            menu.Items.Add(entry);
        }
    }
}
