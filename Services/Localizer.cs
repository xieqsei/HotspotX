using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace XHotspot.Services;

/// <summary>
/// 遍历元素树，把 Tag 中标记的资源 Key 应用到对应文案上，实现运行时切换语言。
/// 注意：构造阶段控件模板尚未生成，可视化树走不到 Button 内容与卡片内部，
/// 因此以逻辑树（Content/Child/Children）为主，可视化树作为补充。
/// </summary>
public static class Localizer
{
    public static void Apply(DependencyObject root)
    {
        Apply(root, new HashSet<DependencyObject>());
    }

    private static void Apply(DependencyObject node, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(node)) return;

        switch (node)
        {
            case TextBlock tb when tb.Tag is string textKey:
                tb.Text = I18n.T(textKey);
                break;
            case TextBox box when box.Tag is string boxKey:
                box.PlaceholderText = I18n.T(boxKey);
                break;
            case PasswordBox pass when pass.Tag is string passKey:
                pass.PlaceholderText = I18n.T(passKey);
                break;
            case ComboBoxItem item when item.Tag is string itemKey:
                item.Content = I18n.T(itemKey);
                break;
            case CalendarDatePicker picker when picker.Tag is string pickerKey:
                picker.PlaceholderText = I18n.T(pickerKey);
                break;
        }

        // 纯文本内容的按钮（如「查看全部」「应用配置」）；导航按钮的 Tag 是页面标识、内容为元素，不受影响
        if (node is ContentControl textButton && textButton.Tag is string contentKey && textButton.Content is string)
            textButton.Content = I18n.T(contentKey);

        // 逻辑树
        if (node is ContentControl contentControl && contentControl.Content is DependencyObject content)
            Apply(content, visited);

        if (node is Border border && border.Child is { } borderChild)
            Apply(borderChild, visited);

        if (node is Panel panel)
            foreach (var child in panel.Children)
                Apply(child, visited);

        if (node is ItemsControl itemsControl)
            foreach (var item in itemsControl.Items)
                if (item is DependencyObject itemObject)
                    Apply(itemObject, visited);

        // 可视化树（模板已生成时才会包含更多节点）
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            Apply(VisualTreeHelper.GetChild(node, i), visited);
    }
}
