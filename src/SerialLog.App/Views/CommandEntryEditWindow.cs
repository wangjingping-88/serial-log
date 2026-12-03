using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SerialLog.App.Infrastructure;
using SerialLog.App.ViewModels;
using SerialLog.Core.Commands;

namespace SerialLog.App.Views;

internal static class CommandEntryEditWindow
{
    public static CommandEntry? Prompt(Window? owner, CommandEntry entry)
    {
        var window = new Window
        {
            Title = "编辑命令组中的命令",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner
        };
        AppearanceResources.CaptureOwner(window, owner);
        window.SetResourceReference(Window.BackgroundProperty, "BackgroundBrush");

        var root = new StackPanel { Margin = new(14) };
        var hint = new TextBlock { Margin = new(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        root.Children.Add(hint);

        var fields = new DockPanel();
        var format = new ComboBox { Width = 76, Margin = new(0, 0, 8, 0), ItemsSource = new[] { "文本", "HEX" } };
        AutomationProperties.SetName(format, "命令格式");
        DockPanel.SetDock(format, Dock.Left);
        fields.Children.Add(format);
        var input = new TextBox { Text = entry.Content, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, "命令内容");
        InputMethod.SetIsInputMethodEnabled(input, true);
        fields.Children.Add(input);
        root.Children.Add(fields);

        var error = new TextBlock { Margin = new(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        root.Children.Add(error);
        format.SelectionChanged += (_, _) =>
        {
            var isHex = format.SelectedIndex == 1;
            InputMethod.SetIsInputMethodEnabled(input, !isHex);
            input.AcceptsReturn = isHex;
            input.Height = isHex ? 56 : 28;
            input.VerticalContentAlignment = isHex ? VerticalAlignment.Top : VerticalAlignment.Center;
            input.VerticalScrollBarVisibility = isHex ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            UpdateHint();
        };
        format.SelectedIndex = entry.Format == CommandFormat.Hex ? 1 : 0;
        input.TextChanged += (_, _) => UpdateHint();

        CommandEntry? result = null;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var save = new Button { Content = "保存", MinWidth = 76, Margin = new(0, 0, 8, 0), IsDefault = true };
        save.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        save.Click += (_, _) =>
        {
            var content = input.Text.Trim();
            var selectedFormat = format.SelectedIndex == 1 ? CommandFormat.Hex : CommandFormat.Text;
            if (selectedFormat == CommandFormat.Hex)
            {
                if (!HexCodec.TryParse(content, out var bytes, out var reason))
                {
                    ShowError(reason);
                    return;
                }
                content = HexCodec.Format(bytes);
            }
            else if (content.Length == 0)
            {
                ShowError("命令不能为空。");
                return;
            }
            result = new(selectedFormat, content);
            window.DialogResult = true;
        };
        actions.Children.Add(save);
        actions.Children.Add(new Button { Content = "取消", MinWidth = 76, IsCancel = true });
        root.Children.Add(actions);

        window.Content = root;
        window.ContentRendered += (_, _) => CommandPanelViewModel.InitializeCommandEditorInput(input);
        return window.ShowDialog() == true ? result : null;

        void UpdateHint()
        {
            error.Visibility = Visibility.Collapsed;
            if (format.SelectedIndex != 1)
            {
                hint.Text = "保存后替换选中的命令，不会新增条目。文本沿用该组的行尾和转义设置。";
                return;
            }
            var valid = HexCodec.TryParse(input.Text, out var bytes, out var reason);
            hint.Text = $"{bytes.Length:N0} 字节 · 例如 AA 01 00 FF · 不追加行尾";
            if (!valid && !string.IsNullOrWhiteSpace(input.Text))
            {
                error.Text = reason;
                error.Visibility = Visibility.Visible;
            }
        }

        void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
            input.Focus();
        }
    }
}
