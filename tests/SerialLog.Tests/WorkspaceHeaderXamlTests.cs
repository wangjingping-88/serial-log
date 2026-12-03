using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using SerialLog.App.ViewModels;
using SerialLog.Core.Collaboration;
using SerialLog.Core.Commands;

namespace SerialLog.Tests;

public sealed class WorkspaceHeaderXamlTests
{
    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static XElement ReadWindow() => XElement.Load(Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "../../../../../src/SerialLog.App/MainWindow.xaml")));
    private static XElement Named(XElement root, string name) => root.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name);

    [Fact]
    public void Moving_the_window_below_to_the_right_refreshes_the_same_expand_button()
    {
        InSta(() =>
        {
            using var left = new SerialWindowViewModel("six", "串口 6", refreshPortsOnCreate: false) { PageIndex = 1, PagePosition = 0 };
            using var top = new SerialWindowViewModel("seven", "串口 7", refreshPortsOnCreate: false) { PageIndex = 1, PagePosition = 1 };
            using var below = new SerialWindowViewModel("five", "串口 5", refreshPortsOnCreate: false) { PageIndex = 1, PagePosition = 4 };
            var layout = new WorkspaceLayoutViewModel([left, top, below], _ => { }) { CurrentPageIndex = 1 };
            var slot = layout.CurrentPageWindows.Single(item => ReferenceEquals(item.Window, top));
            var button = new Button { CommandParameter = slot, Command = layout.ToggleWindowExpansionCommand };
            Assert.False(button.IsEnabled);

            layout.MoveSerialWindow(below.Id, 1, 2);
            Assert.Same(slot, layout.CurrentPageWindows.Single(item => ReferenceEquals(item.Window, top)));
            Assert.True(slot.CanExpand);
            Assert.True(button.IsEnabled);

            button.Command.Execute(button.CommandParameter);
            Assert.True(slot.IsExpanded);
            Assert.Equal(2, slot.GridRowSpan);
            Assert.True(button.IsEnabled);
            button.Command.Execute(button.CommandParameter);
            Assert.False(slot.IsExpanded);

            layout.MoveSerialWindow(below.Id, 1, 4);
            Assert.False(slot.CanExpand);
            Assert.False(button.IsEnabled);
        });
    }

    [Fact]
    public void Serial_menu_highlights_before_waiting_for_render_and_opening_the_manager()
    {
        var root = ReadWindow();
        Assert.Equal("ShowPortInventory_Click", (string?)Named(root, "PortInventoryMenuButton").Attribute("Click"));
        var style = root.Descendants(Ui + "Style").Single(element => (string?)element.Attribute(Xaml + "Key") == "TitleBarMenuAction");
        Assert.Contains(style.Descendants(Ui + "DataTrigger"), trigger =>
            ((string?)trigger.Attribute("Binding"))?.Contains("IsPortInventoryOpen", StringComparison.Ordinal) == true);

        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/PortInventoryActions.cs"));
        var source = File.ReadAllText(path);
        var click = source[source.IndexOf("void ShowPortInventory_Click", StringComparison.Ordinal)..
            source.IndexOf("private void LocatePortWindow", StringComparison.Ordinal)];
        var highlight = click.IndexOf("SetValue(IsPortInventoryOpenPropertyKey, true)", StringComparison.Ordinal);
        var render = click.IndexOf("Dispatcher.Yield(DispatcherPriority.Background)", StringComparison.Ordinal);
        var open = click.IndexOf("dialog.Show()", StringComparison.Ordinal);
        Assert.True(highlight >= 0 && highlight < render && render < open);
        Assert.Contains("SetValue(IsPortInventoryOpenPropertyKey, false)", click[render..]);
    }

    [Fact]
    public void Workspace_template_displays_live_name_instead_of_object_type()
    {
        var selector = Named(ReadWindow(), "WorkspaceSelector");
        Assert.Null(selector.Attribute("DisplayMemberPath"));
        var templateXaml = selector.Element(Ui + "ComboBox.ItemTemplate")!.Element(Ui + "DataTemplate")!.ToString();
        InSta(() =>
        {
            var template = (DataTemplate)XamlReader.Parse(templateXaml);
            var label = (TextBlock)template.LoadContent();
            var item = new HeaderItem { DisplayName = "默认测试 · 连接 0" };
            label.DataContext = item;
            label.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(item.DisplayName, label.Text);
            item.DisplayName = "网关测试 · 连接 2 · 循环中";
            label.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(item.DisplayName, label.Text);
            Assert.Equal(TextTrimming.CharacterEllipsis, label.TextTrimming);
        });
    }

    [Fact]
    public void Workspace_menu_has_same_spacing_as_adjacent_menus()
    {
        var root = ReadWindow();
        var workspace = Named(root, "WorkspaceMenuToggle");
        var page = Named(root, "PageMenuToggle");
        Assert.Equal((string?)page.Attribute("Style"), (string?)workspace.Attribute("Style"));
        Assert.Null(workspace.Attribute("Margin"));
        var margin = (Thickness)new ThicknessConverter().ConvertFromInvariantString((string)workspace.Parent!.Attribute("Margin")!)!;
        Assert.Equal(0, margin.Right);
    }

    [Fact]
    public void Workspace_selector_content_is_inset_inside_pixel_aligned_outline()
    {
        var root = ReadWindow();
        var frame = Named(root, "WorkspaceSelectorFrame");
        var selector = Named(root, "WorkspaceSelector");
        var outline = Named(root, "WorkspaceSelectorOutline");
        Assert.Same(outline, selector.Parent);
        Assert.Same(frame, outline.Parent);
        Assert.Same(outline, frame.Elements().Last());
        Assert.Equal("175", (string?)frame.Attribute("Width"));
        Assert.Equal("28", (string?)frame.Attribute("Height"));
        Assert.Equal("0", (string?)selector.Attribute("Margin"));
        Assert.Equal("1", (string?)outline.Attribute("BorderThickness"));
        Assert.Equal("1", (string?)outline.Attribute("Margin"));
        Assert.Equal("0", (string?)selector.Attribute("MinHeight"));
        Assert.Equal("True", (string?)outline.Attribute("SnapsToDevicePixels"));
        var outlineStyle = outline.Element(Ui + "Border.Style")!.Element(Ui + "Style")!;
        Assert.Contains(outlineStyle.Elements(Ui + "Setter"), setter =>
            (string?)setter.Attribute("Property") == "BorderBrush" && (string?)setter.Attribute("Value") == "{DynamicResource InputBorderBrush}");
        Assert.NotNull(selector.Element(Ui + "ComboBox.Template"));
        Assert.Contains(selector.Descendants(Ui + "Popup"), p => (string?)p.Attribute(Xaml + "Name") == "PART_Popup");
    }

    [Fact]
    public void Empty_workspace_background_is_hit_testable_for_menu_dismissal()
    {
        var viewport = Named(ReadWindow(), "WorkspaceViewport");
        Assert.Equal("WorkspaceViewport_PreviewMouseDown", (string?)viewport.Attribute("PreviewMouseDown"));
        var background = (string?)viewport.Attribute("Background");
        Assert.Equal("Transparent", background);
        InSta(() =>
        {
            var grid = new Grid { Background = (Brush)new BrushConverter().ConvertFromInvariantString(background!)! };
            var root = new Border { Background = Brushes.LightGray, Child = grid };
            root.Measure(new Size(400, 300));
            root.Arrange(new Rect(0, 0, 400, 300));
            root.UpdateLayout();
            Assert.Same(grid, VisualTreeHelper.HitTest(root, new Point(200, 150))?.VisualHit);
        });
    }

    [Fact]
    public void Serial_header_reuses_the_expand_slot_for_receive_format_and_keeps_expand_in_the_status_column()
    {
        var root = ReadWindow();
        var selector = Named(root, "LogReceiveFormatSelector");
        Assert.Equal("删除", (string?)selector.ElementsBeforeSelf().Last().Attribute("Content"));
        var controls = selector.Ancestors(Ui + "Viewbox").Single();
        Assert.Equal("0", (string?)controls.Attribute("Grid.Column"));
        Assert.Equal(new[] { "文本", "HEX" }, selector.Elements(Ui + "ComboBoxItem").Select(option => (string?)option.Attribute("Content")));

        var expand = Named(root, "LogWindowExpandButton");
        var status = expand.Ancestors(Ui + "StackPanel").First();
        Assert.Equal("1", (string?)status.Attribute("Grid.Column"));
        Assert.Same(controls.Parent, status.Parent);
        Assert.Equal("Right", (string?)expand.Attribute("HorizontalAlignment"));
        Assert.Contains("ToggleWindowExpansionCommand", (string?)expand.Attribute("Command"));
        Assert.Contains("AncestorType=ContentPresenter", (string?)expand.Attribute("CommandParameter"));
        Assert.NotNull(expand.Parent!.Element(Ui + "Ellipse"));
        Assert.Contains(status.Elements(Ui + "TextBlock"), item => (string?)item.Attribute("Text") == "{Binding LineCount}");
    }

    [Fact]
    public void Header_receive_selector_switches_only_its_local_window_and_disables_while_flashing()
    {
        InSta(() =>
        {
            var host = LoadSerialHeaderControl("LogReceiveFormatSelector");
            var selector = (ComboBox)host.FindName("LogReceiveFormatSelector");
            using var local = new SerialWindowViewModel("local", "串口", refreshPortsOnCreate: false);
            using var other = new SerialWindowViewModel("other", "另一个串口", refreshPortsOnCreate: false);
            using var remote = SerialWindowViewModel.CreateRemote(new CollaborationClientSnapshot("other-pc", "远端", "#123456", []),
                new("node", "远端串口", "COM7", 115200, true, 0), null);
            host.DataContext = local;
            LayoutHeaderControl(host);
            Assert.Equal(Visibility.Visible, selector.Visibility);
            Assert.True(selector.IsEnabled);
            Assert.Equal(CommandFormat.Text, selector.SelectedValue);
            Assert.Equal("文本", AutomationProperties.GetItemStatus(selector));

            selector.SetCurrentValue(ComboBox.SelectedValueProperty, CommandFormat.Hex);
            LayoutHeaderControl(host);
            Assert.Equal(CommandFormat.Hex, local.ReceiveFormat);
            Assert.Equal(CommandFormat.Text, other.ReceiveFormat);
            Assert.Equal("HEX", AutomationProperties.GetItemStatus(selector));
            local.ReceiveFormat = CommandFormat.Text;
            LayoutHeaderControl(host);
            Assert.Equal(CommandFormat.Text, selector.SelectedValue);

            local.SetFirmwareBusy(true);
            LayoutHeaderControl(host);
            Assert.Equal(Visibility.Visible, selector.Visibility);
            Assert.False(selector.IsEnabled);
            local.SetFirmwareBusy(false);
            LayoutHeaderControl(host);
            Assert.True(selector.IsEnabled);

            host.DataContext = remote;
            LayoutHeaderControl(host);
            Assert.Equal(Visibility.Collapsed, selector.Visibility);
            Assert.False(selector.IsEnabled);
        });
    }

    [Fact]
    public void Header_expand_icon_and_accessible_name_follow_the_slot_state()
    {
        InSta(() =>
        {
            var host = LoadSerialHeaderControl("LogWindowExpandButton");
            var button = (Button)host.FindName("LogWindowExpandButton");
            using var first = new SerialWindowViewModel("first", "串口 A", refreshPortsOnCreate: false) { PagePosition = 0 };
            using var next = new SerialWindowViewModel("next", "串口 B", refreshPortsOnCreate: false) { PagePosition = 1 };
            var layout = new WorkspaceLayoutViewModel([first, next], _ => { });
            var slot = layout.CurrentPageWindows.Single(slot => ReferenceEquals(slot.Window, first));
            // 独立控件没有实际窗口/ContentPresenter 祖先；上面的结构测试已校验生产绑定路径。
            button.Command = layout.ToggleWindowExpansionCommand;
            button.CommandParameter = slot;
            LayoutHeaderControl(host);
            var glyph = Assert.IsType<System.Windows.Shapes.Path>(button.Content);
            var expandGeometry = glyph.Data.ToString();
            Assert.True(button.IsEnabled);
            Assert.Equal("放大日志窗口", AutomationProperties.GetName(button));
            Assert.True(SerialLog.App.MainWindow.IsInteractiveElement(glyph));

            button.Command.Execute(button.CommandParameter);
            LayoutHeaderControl(host);
            Assert.True(slot.IsExpanded);
            Assert.Equal("还原日志窗口", AutomationProperties.GetName(button));
            Assert.NotEqual(expandGeometry, glyph.Data.ToString());

            button.Command.Execute(button.CommandParameter);
            LayoutHeaderControl(host);
            Assert.False(slot.IsExpanded);
            Assert.Equal(expandGeometry, glyph.Data.ToString());
        });
    }

    private static Grid LoadSerialHeaderControl(string name)
    {
        var window = ReadWindow();
        var appPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/App.xaml"));
        var appResources = XElement.Load(appPath).Element(Ui + "Application.Resources")!;
        var wrapper = new XElement(Ui + "Grid", new XAttribute(XNamespace.Xmlns + "x", Xaml),
            new XAttribute(XNamespace.Xmlns + "sys", "clr-namespace:System;assembly=mscorlib"),
            new XAttribute(XNamespace.Xmlns + "local", "clr-namespace:SerialLog.App;assembly=SerialLog.App"),
            new XAttribute(XNamespace.Xmlns + "commands", "clr-namespace:SerialLog.Core.Commands;assembly=SerialLog.Core"),
            new XElement(Ui + "Grid.Resources", appResources.Elements()), new XElement(Named(window, name)));
        return (Grid)XamlReader.Parse(wrapper.ToString());
    }

    private static void LayoutHeaderControl(Grid host)
    {
        host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        host.Measure(new Size(100, 36));
        host.Arrange(new Rect(0, 0, 100, 36));
        host.UpdateLayout();
    }

    [Fact]
    public void Collaboration_actions_have_consistent_vertical_spacing()
    {
        var popup = Named(ReadWindow(), "CollaborationMenuPopup");
        var panel = popup.Descendants(Ui + "StackPanel").Single(e => (string?)e.Attribute("Grid.Row") == "6");
        var panelMargin = (Thickness)new ThicknessConverter().ConvertFromInvariantString((string)panel.Attribute("Margin")!)!;
        Assert.Equal(6, panelMargin.Top);
        var buttons = panel.Elements(Ui + "Button").ToArray();
        Assert.Equal(3, buttons.Length);
        foreach (var button in buttons)
        {
            var margin = (Thickness)new ThicknessConverter().ConvertFromInvariantString((string)button.Attribute("Margin")!)!;
            Assert.Equal(new Thickness(4, 3, 4, 3), margin);
        }
    }

    [Fact]
    public void Workspace_actions_use_page_menu_spacing_with_separated_groups()
    {
        var root = ReadWindow();
        var panel = Named(root, "WorkspaceMenuPopup").Descendants(Ui + "StackPanel").Single();
        var buttons = panel.Elements(Ui + "Button").ToArray();
        Assert.Equal(9, buttons.Length);
        Assert.Equal(new[] { "new", "copy", "rename", "stop", "delete", "export", "import", "send", "receive" }, buttons.Select(b => (string?)b.Attribute("Tag")));
        var page = Named(root, "PageMenuPopup");
        var pageSpacing = (string?)page.Descendants(Ui + "Button").Single(b => (string?)b.Attribute("Content") == "删除当前页").Attribute("Margin");
        foreach (var index in new[] { 1, 2, 4, 6, 7, 8 })
            Assert.Equal(pageSpacing, (string?)buttons[index].Attribute("Margin"));
        Assert.Equal((string?)page.Descendants(Ui + "Separator").First().Attribute("Margin"),
            (string?)panel.Element(Ui + "Separator")!.Attribute("Margin"));
    }

    [Fact]
    public void Workspace_name_enables_ime_without_changing_default_textbox_protection()
    {
        InSta(() =>
        {
            var appXaml = XElement.Load(Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "../../../../../src/SerialLog.App/App.xaml")));
            var setter = appXaml.Descendants(Ui + "Style")
                .Single(e => (string?)e.Attribute("TargetType") == "TextBox" && e.Attribute(Xaml + "Key") is null)
                .Elements(Ui + "Setter").Single(e => (string?)e.Attribute("Property") == "InputMethod.IsInputMethodEnabled");
            var style = new Style(typeof(TextBox));
            style.Setters.Add(new Setter(System.Windows.Input.InputMethod.IsInputMethodEnabledProperty,
                bool.Parse((string)setter.Attribute("Value")!)));
            var ordinary = new TextBox { Style = style };
            var name = SerialLog.App.MainWindow.CreateWorkspaceNameInput("中文测试 副本");
            name.Style = style;
            Assert.False(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(ordinary));
            Assert.True(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(name));
            Assert.Equal("中文测试 副本", name.Text);
            Assert.Equal(80, name.MaxLength);
            Assert.Equal("False", (string?)ReadWindow().Attribute("InputMethod.IsInputMethodEnabled"));
        });
    }

    [Theory]
    [InlineData("CommandText")]
    [InlineData("SelectedCommandGroup.NewCommand")]
    [InlineData("SelectedAtCommandSet.Name")]
    [InlineData("SelectedCommandGroup.Name")]
    public void Command_editors_override_disabled_ime_in_docked_and_floating_panels(string bindingPath)
    {
        var fileName = bindingPath.StartsWith("SelectedCommandGroup.", StringComparison.Ordinal)
            ? "CommandGroupEditorView.xaml" : "CommandPanelView.xaml";
        var panel = XElement.Load(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../../src/SerialLog.App/Views/", fileName)));
        var editor = panel.Descendants(Ui + "TextBox")
            .Single(e => ((string?)e.Attribute("Text"))?.StartsWith("{Binding " + bindingPath + ",") == true);
        InSta(() =>
        {
            foreach (var inheritedEnabled in new[] { false, true })
            {
                var parent = new Grid();
                System.Windows.Input.InputMethod.SetIsInputMethodEnabled(parent, inheritedEnabled);
                var style = new Style(typeof(TextBox));
                style.Setters.Add(new Setter(System.Windows.Input.InputMethod.IsInputMethodEnabledProperty, false));
                var input = (TextBox)XamlReader.Parse(editor.ToString());
                input.Style = style;
                parent.Children.Add(input);
                Assert.True(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(input));
                Assert.True(SerialLog.App.MainWindow.ShouldEnableInputMethod(input));
                input.IsReadOnly = true;
                Assert.False(SerialLog.App.MainWindow.ShouldEnableInputMethod(input));
            }
            Assert.False(SerialLog.App.MainWindow.ShouldEnableInputMethod(new ListBox()));
            Assert.False(SerialLog.App.MainWindow.ShouldEnableInputMethod(null));
        });
    }

    [Fact]
    public void Serial_window_name_enables_ime_and_updates_chinese_title()
    {
        var editor = ReadWindow().Descendants(Ui + "TextBox")
            .Single(e => (string?)e.Attribute("Text") == "{Binding Title, UpdateSourceTrigger=PropertyChanged}");
        editor.Attribute("Style")!.Remove();
        InSta(() =>
        {
            using var window = new SerialLog.App.ViewModels.SerialWindowViewModel("ime-test", "串口 1");
            var parent = new Grid();
            System.Windows.Input.InputMethod.SetIsInputMethodEnabled(parent, false);
            var style = new Style(typeof(TextBox));
            style.Setters.Add(new Setter(System.Windows.Input.InputMethod.IsInputMethodEnabledProperty, false));
            var input = (TextBox)XamlReader.Parse(editor.ToString());
            input.Style = style;
            input.DataContext = window;
            parent.Children.Add(input);
            input.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(input));
            Assert.True(SerialLog.App.MainWindow.ShouldEnableInputMethod(input));
            Assert.Equal(window.Title, input.Text);
            input.Text = "网关中文测试";
            input.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal("网关中文测试", window.Title);
            Assert.False(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(parent));
            Assert.False(SerialLog.App.MainWindow.ShouldEnableInputMethod(new ListBox()));
        });
    }

    [Fact]
    public void Delete_confirmation_matches_update_check_style_and_defaults_to_cancel()
    {
        var directory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/Views"));
        var delete = XElement.Load(Path.Combine(directory, "DeleteConfirmationWindow.xaml"));
        var update = XElement.Load(Path.Combine(directory, "UpdateCheckWindow.xaml"));
        foreach (var property in new[] { "Width", "Background", "WindowStyle", "AllowsTransparency", "ShowInTaskbar", "ResizeMode", "WindowStartupLocation" })
            Assert.Equal((string?)update.Attribute(property), (string?)delete.Attribute(property));
        var cancel = Named(delete, "CancelButton");
        Assert.Equal("True", (string?)cancel.Attribute("IsCancel"));
        Assert.Equal("True", (string?)cancel.Attribute("IsDefault"));
        var confirm = Named(delete, "DeleteButton");
        Assert.Null(confirm.Attribute("IsDefault"));
        Assert.Equal("{StaticResource CompactDangerButton}", (string?)confirm.Attribute("Style"));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Workspace_selector_renders_both_vertical_edges(double scale)
    {
        InSta(() =>
        {
            var frameXml = new XElement(Named(ReadWindow(), "WorkspaceSelectorFrame"));
            frameXml.SetAttributeValue("Margin", "0");
            foreach (var attribute in frameXml.DescendantsAndSelf().Attributes().Where(a =>
                a.Name.LocalName == "SelectionChanged" || a.Name.LocalName == "WindowChrome.IsHitTestVisibleInChrome").ToArray()) attribute.Remove();
            var app = XElement.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/App.xaml")));
            frameXml.AddFirst(new XElement(Ui + "Grid.Resources", app.Descendants(Ui + "SolidColorBrush").Select(b => new XElement(b))));
            var frame = (Grid)XamlReader.Parse(frameXml.ToString());
            VisualTreeHelper.SetRootDpi(frame, new DpiScale(scale, scale));
            var selector = (ComboBox)frame.FindName("WorkspaceSelector");
            selector.Items.Add(new HeaderItem { DisplayName = "EcoLink-OTA测试 · 连接 8" });
            selector.SelectedIndex = 0;
            frame.Measure(new Size(175, 28));
            frame.Arrange(new Rect(0, 0, 175, 28));
            frame.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(175 * scale), (int)Math.Ceiling(28 * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var imageDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/selector-render"));
            Directory.CreateDirectory(imageDirectory);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(imageDirectory, $"selector-{scale}.png"))) encoder.Save(stream);
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            var y = bitmap.PixelHeight / 2;
            bool EdgePixel(int x) { var i = (y * bitmap.PixelWidth + x) * 4; return pixels[i + 3] > 150 && pixels[i + 2] < 190; }
            Assert.True(Enumerable.Range(0, 3).Any(EdgePixel), "左边线缺失");
            Assert.True(Enumerable.Range(bitmap.PixelWidth - 3, 3).Any(EdgePixel), "右边线缺失");
        });
    }

    public sealed class HeaderItem : INotifyPropertyChanged
    {
        private string _name = "";
        public string DisplayName
        {
            get => _name;
            set { _name = value; PropertyChanged?.Invoke(this, new(nameof(DisplayName))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static void InSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
