using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using SerialLog.App;
using SerialLog.App.Infrastructure;

namespace SerialLog.Tests;

public class ComboBoxFocusTests
{
    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string AppProject => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App"));

    [Fact]
    public void Dropdown_open_and_keyboard_focus_share_one_non_animated_border()
    {
        var app = XElement.Load(Path.Combine(AppProject, "App.xaml"));
        var template = app.Descendants(Ui + "ControlTemplate").Single(element => (string?)element.Attribute("TargetType") == "ComboBox");
        Assert.DoesNotContain(template.Descendants(Ui + "Border"), element =>
            (string?)element.Attribute(Xaml + "Name") is "FocusLayer" or "HoverLayer");

        var triggers = template.Element(Ui + "ControlTemplate.Triggers")!;
        Assert.All(new[] { "IsDropDownOpen", "IsKeyboardFocusWithin" }, property =>
        {
            var active = Assert.Single(triggers.Elements(Ui + "Trigger").Where(trigger =>
                (string?)trigger.Attribute("Property") == property && (string?)trigger.Attribute("Value") == "True"));
            Assert.Contains(active.Elements(Ui + "Setter"), setter =>
                (string?)setter.Attribute("TargetName") == "Chrome" && (string?)setter.Attribute("Property") == "BorderBrush" &&
                (string?)setter.Attribute("Value") == "{DynamicResource FocusBrush}");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Real_template_keeps_one_border_in_place_from_open_to_close_and_retains_error_precedence(bool isEditable)
    {
        RunOnSta(() =>
        {
            var view = CreateDropdownView(new XElement(Ui + "ComboBox",
                new XAttribute("Width", "140"), new XAttribute("VerticalAlignment", "Top")));
            var combo = (ComboBox)view.Children[0];
            combo.IsEditable = isEditable;
            combo.ItemsSource = new[] { "文本", "HEX" };
            combo.SelectedIndex = 0;
            using var host = CreateHiddenHost(view);

            var chrome = Assert.IsType<Border>(combo.Template.FindName("Chrome", combo));
            SuppressNativePopup(combo);
            var fieldSize = chrome.RenderSize;
            Assert.True(fieldSize.Width > 0 && fieldSize.Height > 0);

            var initialBorder = chrome.BorderBrush;
            Assert.Same(view.Resources["InputBorderBrush"], initialBorder);
            combo.IsDropDownOpen = true;
            PumpDispatcher(view);
            Assert.True(combo.IsDropDownOpen);
            Assert.Same(view.Resources["FocusBrush"], chrome.BorderBrush);
            Assert.Same(view.Resources["PanelBrush"], chrome.Background);
            Assert.Equal(fieldSize, chrome.RenderSize);
            Assert.Equal(new Thickness(1), chrome.BorderThickness);

            var expression = BindingOperations.SetBinding(combo, ComboBox.TagProperty,
                new Binding { Source = "value" });
            Validation.MarkInvalid(expression, new ValidationError(new ExceptionValidationRule(), expression, "无效", null));
            Assert.Same(view.Resources["DangerBrush"], chrome.BorderBrush);
            Validation.ClearInvalid(expression);
            Assert.Same(view.Resources["FocusBrush"], chrome.BorderBrush);

            combo.IsDropDownOpen = false;
            PumpDispatcher(view);
            Assert.Same(initialBorder, chrome.BorderBrush);
            Assert.Equal(fieldSize, chrome.RenderSize);
        });
    }

    [Fact]
    public void Workspace_dropdown_keeps_a_single_outer_border_and_stable_open_background()
    {
        RunOnSta(() =>
        {
            var main = XElement.Load(Path.Combine(AppProject, "MainWindow.xaml"));
            var workspaceFrame = new XElement(main.Descendants(Ui + "Grid").Single(element =>
                (string?)element.Attribute(Xaml + "Name") == "WorkspaceSelectorFrame"));
            foreach (var attr in workspaceFrame.DescendantsAndSelf().Attributes().Where(attribute =>
                attribute.Name.LocalName is "SelectionChanged" or "WindowChrome.IsHitTestVisibleInChrome").ToArray()) attr.Remove();
            var view = CreateDropdownView(workspaceFrame);
            var combo = Assert.IsType<ComboBox>(view.FindName("WorkspaceSelector"));
            var outline = Assert.IsType<Border>(view.FindName("WorkspaceSelectorOutline"));
            using var host = CreateHiddenHost(view);
            SuppressNativePopup(combo);
            var surface = Assert.IsType<Border>(combo.Template.FindName("Surface", combo));
            var outlineSize = outline.RenderSize;

            Assert.Same(view.Resources["InputBorderBrush"], outline.BorderBrush);
            combo.IsDropDownOpen = true;
            PumpDispatcher(view);
            Assert.True(combo.IsDropDownOpen);
            Assert.Same(view.Resources["FocusBrush"], outline.BorderBrush);
            Assert.Same(view.Resources["AccentSoftBrush"], surface.Background);
            Assert.Equal(new Thickness(0), surface.BorderThickness);
            Assert.Equal(new Thickness(1), outline.BorderThickness);
            Assert.Equal(outlineSize, outline.RenderSize);

            combo.IsDropDownOpen = false;
            PumpDispatcher(view);
            Assert.Same(view.Resources["InputBorderBrush"], outline.BorderBrush);
            Assert.Equal(outlineSize, outline.RenderSize);
        });
    }

    private static Grid CreateDropdownView(XElement content)
    {
        var app = XElement.Load(Path.Combine(AppProject, "App.xaml"));
        var root = new XElement(Ui + "Grid", new XAttribute(XNamespace.Xmlns + "x", Xaml),
            new XAttribute(XNamespace.Xmlns + "sys", "clr-namespace:System;assembly=mscorlib"),
            new XAttribute(XNamespace.Xmlns + "local", "clr-namespace:SerialLog.App;assembly=SerialLog.App"),
            new XElement(Ui + "Grid.Resources", app.Element(Ui + "Application.Resources")!.Elements()), content);
        return (Grid)XamlReader.Parse(root.ToString());
    }

    private static HwndSource CreateHiddenHost(Grid view)
    {
        var host = new HwndSource(new HwndSourceParameters("DropdownChromeTest")
        {
            Width = 240, Height = 120, PositionX = -20000, PositionY = -20000,
            WindowStyle = unchecked((int)0x80000000)
        });
        host.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        host.RootVisual = view;
        PumpDispatcher(view);
        view.Measure(new Size(240, 120));
        view.Arrange(new Rect(0, 0, 240, 120));
        view.UpdateLayout();
        return host;
    }

    private static void SuppressNativePopup(ComboBox combo)
    {
        // 验证真实模板的控件状态，不创建会被钳制到当前屏幕的原生弹层。
        var popup = Assert.IsType<Popup>(combo.Template.FindName("PART_Popup", combo));
        popup.IsOpen = false;
    }

    private static void PumpDispatcher(FrameworkElement element) =>
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public void Plain_and_workspace_dropdowns_do_not_switch_transparency_or_animate_on_open()
    {
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App"));
        var app = XElement.Load(Path.Combine(project, "App.xaml"));
        var main = XElement.Load(Path.Combine(project, "MainWindow.xaml"));
        var shared = app.Descendants(ui + "ControlTemplate").Single(template => (string?)template.Attribute("TargetType") == "ComboBox");
        var workspace = main.Descendants(ui + "ComboBox").Single(element => (string?)element.Attribute(xaml + "Name") == "WorkspaceSelector");
        foreach (var template in new[] { shared, workspace })
        {
            var popup = template.Descendants(ui + "Popup").Single(element => (string?)element.Attribute(xaml + "Name") == "PART_Popup");
            Assert.Equal("False", (string?)popup.Attribute("AllowsTransparency"));
            Assert.Equal("None", (string?)popup.Attribute("PopupAnimation"));
            Assert.Equal("{TemplateBinding IsDropDownOpen}", (string?)popup.Attribute("IsOpen"));
            Assert.Null(popup.Attribute("Opened"));
        }
    }

    [Fact]
    public void Native_popup_frame_is_not_reapplied_to_combo_box_but_remains_available_to_menu_items()
    {
        RunOnSta(() =>
        {
            static ControlTemplate MakeTemplate(Type targetType)
            {
                var template = new ControlTemplate(targetType);
                template.VisualTree = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
                return template;
            }

            foreach (var isEditable in new[] { false, true })
            {
                var combo = new ComboBox { Template = MakeTemplate(typeof(ComboBox)), IsEditable = isEditable };
                combo.ApplyTemplate();
                Assert.IsType<Popup>(combo.Template.FindName("PART_Popup", combo));
                Assert.Null(AppearanceResources.FindPopupForNativeChrome(combo));
            }

            var menu = new MenuItem { Template = MakeTemplate(typeof(MenuItem)) };
            menu.ApplyTemplate();
            var popup = Assert.IsType<Popup>(menu.Template.FindName("PART_Popup", menu));
            Assert.Same(popup, AppearanceResources.FindPopupForNativeChrome(menu));
        });
    }

    [Fact]
    public void Detached_dropdown_item_and_its_content_keep_focus_and_do_not_start_card_drag()
    {
        RunOnSta(() =>
        {
            // 模拟 Popup 边界：选项的可视父链中没有 ComboBox。
            var run = new Run("460800");
            var text = new TextBlock(run);
            var border = new Border { Child = text };
            var item = new ComboBoxItem { Content = border };
            var template = new ControlTemplate(typeof(ComboBoxItem));
            template.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            item.Template = template;
            item.Measure(new Size(100, 30));
            item.Arrange(new Rect(0, 0, 100, 30));
            item.UpdateLayout();
            Assert.NotNull(VisualTreeHelper.GetParent(text));
            foreach (var source in new DependencyObject[] { item, border, text, run })
            {
                Assert.True(MainWindow.IsTextEditingElement(source));
                Assert.True(MainWindow.IsInteractiveElement(source));
            }
        });
    }

    [Fact]
    public void Normal_editors_remain_protected_and_blank_area_can_release_focus()
    {
        RunOnSta(() =>
        {
            Assert.True(MainWindow.IsTextEditingElement(new TextBox()));
            Assert.True(MainWindow.IsTextEditingElement(new PasswordBox()));
            Assert.True(MainWindow.IsTextEditingElement(new ComboBox()));
            Assert.False(MainWindow.IsTextEditingElement(new Border()));
            Assert.False(MainWindow.IsTextEditingElement(null));
            Assert.False(MainWindow.IsInteractiveElement(new Border()));
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { failure = e; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "下拉框焦点测试超时");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
