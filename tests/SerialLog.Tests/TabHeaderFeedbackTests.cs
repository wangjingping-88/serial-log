using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;

namespace SerialLog.Tests;

public class TabHeaderFeedbackTests
{
    [Fact]
    public void Selected_tab_keeps_its_appearance_when_dropdown_moves_between_items()
    {
        RunOnSta(() =>
        {
            var view = CreateView();
            using var host = CreateHiddenHost(view);
            var tabs = (TabControl)view.Children[0];
            var selected = (TabItem)tabs.Items[0];
            var combo = (ComboBox)selected.Content;
            var popup = TemplatePart<Popup>(combo, "PART_Popup");
            // 保留 ComboBox 的原生展开状态，但不把测试弹层显示到用户的屏幕上。
            popup.IsOpen = false;
            combo.IsDropDownOpen = true;
            Drain(view);
            Assert.True(combo.IsDropDownOpen);

            var chrome = TemplatePart<Border>(selected, "Chrome");
            var header = TemplatePart<Grid>(selected, "HeaderRoot");
            var underline = TemplatePart<Border>(selected, "SelectionLine");
            var cue = TemplatePart<FrameworkElement>(selected, "HeaderKeyboardCue");
            var before = chrome.RenderSize;
            var pixels = RenderHeader(header);
            foreach (var overContent in new[] { true, false, true })
            {
                // 模拟下拉项取得／失去焦点时反向传播给逻辑祖先的只读状态，不移动真实指针或焦点。
                SetUiState(selected, nameof(UIElement.IsMouseOver), overContent);
                SetUiState(selected, nameof(UIElement.IsKeyboardFocusWithin), overContent);
                Assert.Equal(overContent, (bool)selected.GetValue(UIElement.IsMouseOverProperty));
                Assert.Equal(overContent, (bool)selected.GetValue(UIElement.IsKeyboardFocusWithinProperty));
                Assert.True(selected.IsSelected);
                Assert.Equal(0, combo.SelectedIndex);
                Assert.Same(view.Resources["AccentSoftBrush"], chrome.Background);
                Assert.Same(view.Resources["FocusBrush"], chrome.BorderBrush);
                Assert.Equal(Visibility.Visible, underline.Visibility);
                Assert.Equal(Visibility.Collapsed, cue.Visibility);
                Assert.Equal(before, chrome.RenderSize);
                Assert.Equal(pixels, RenderHeader(header));
            }
        });
    }

    [Fact]
    public void Selected_tab_pixels_do_not_change_when_mouse_enters_the_three_text_editors()
    {
        RunOnSta(() =>
        {
            var view = CreateView(withTextEditors: true);
            using var host = CreateHiddenHost(view);
            var tabs = (TabControl)view.Children[0];
            var selected = (TabItem)tabs.Items[0];
            var header = TemplatePart<Grid>(selected, "HeaderRoot");
            var editors = Assert.IsType<StackPanel>(selected.Content);
            Assert.Equal(new[] { "单条命令", "循环间隔", "循环次数" }, editors.Children.Cast<TextBox>()
                .Select(editor => System.Windows.Automation.AutomationProperties.GetName(editor)).ToArray());

            var device = Mouse.PrimaryDevice;
            var prior = device.DirectlyOver;
            var changeMouseOver = typeof(MouseDevice).GetMethod("ChangeMouseOver", BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(IInputElement), typeof(int) }, null);
            Assert.NotNull(changeMouseOver);
            // 只推动本 STA 的 WPF 命中状态，不调用 OS 鼠标移动，也不抢焦点。
            void MoveTo(IInputElement? target) => changeMouseOver.Invoke(device, new object?[] { target, Environment.TickCount });
            try
            {
                MoveTo(null);
                var pixels = RenderHeader(header);
                foreach (TextBox editor in editors.Children)
                {
                    Assert.True(editor.ActualWidth > 16 && editor.ActualHeight > 0);
                    // 从输入框右侧空白命中实际的文本编辑模板，而非直接设置外层页签的依赖属性。
                    var target = editor.InputHitTest(new Point(editor.ActualWidth - 8, editor.ActualHeight / 2));
                    Assert.NotNull(target);
                    MoveTo(target);
                    Assert.True(editor.IsMouseOver);
                    Assert.False(header.IsMouseOver);
                    Assert.True(selected.IsSelected);
                    Assert.Equal(pixels, RenderHeader(header));
                    MoveTo(null);
                    Assert.False(editor.IsMouseOver);
                    Assert.Equal(pixels, RenderHeader(header));
                }
            }
            finally { MoveTo(prior); }
        });
    }

    [Fact]
    public void Only_the_header_itself_shows_hover_or_keyboard_focus_feedback()
    {
        RunOnSta(() =>
        {
            var view = CreateView();
            using var host = CreateHiddenHost(view);
            var tabs = (TabControl)view.Children[0];
            var unselected = (TabItem)tabs.Items[1];
            var chrome = TemplatePart<Border>(unselected, "Chrome");
            var header = TemplatePart<Grid>(unselected, "HeaderRoot");
            var cue = TemplatePart<FrameworkElement>(unselected, "HeaderKeyboardCue");

            Assert.Null(unselected.FocusVisualStyle);
            Assert.Null(unselected.Template.FindName("HoverLayer", unselected));
            Assert.Null(unselected.Template.FindName("FocusLayer", unselected));
            SetUiState(unselected, nameof(UIElement.IsMouseOver), true);
            SetUiState(unselected, nameof(UIElement.IsKeyboardFocusWithin), true);
            Assert.Same(view.Resources["PanelAltBrush"], chrome.Background);
            Assert.Equal(Visibility.Collapsed, cue.Visibility);

            SetUiState(header, nameof(UIElement.IsMouseOver), true);
            Assert.Same(view.Resources["ControlHoverBrush"], chrome.Background);
            SetUiState(unselected, nameof(UIElement.IsKeyboardFocused), true);
            Assert.Equal(Visibility.Visible, cue.Visibility);

            tabs.SelectedIndex = 1;
            Assert.Same(view.Resources["AccentSoftBrush"], chrome.Background);
            Assert.Equal(Visibility.Visible, TemplatePart<Border>(unselected, "SelectionLine").Visibility);
            SetUiState(unselected, nameof(UIElement.IsKeyboardFocused), false);
            Assert.Equal(Visibility.Collapsed, cue.Visibility);
            Assert.Same(view.Resources["AccentSoftBrush"], chrome.Background);
        });
    }

    private static T TemplatePart<T>(Control control, string name) where T : class =>
        Assert.IsAssignableFrom<T>(control.Template.FindName(name, control));

    private static byte[] RenderHeader(FrameworkElement header)
    {
        header.UpdateLayout();
        var width = (int)Math.Ceiling(header.ActualWidth);
        var height = (int)Math.Ceiling(header.ActualHeight);
        Assert.True(width > 0 && height > 0, "页签标题没有参与布局");
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(header);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        image.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static void SetUiState(UIElement element, string property, bool value)
    {
        var field = typeof(UIElement).GetField(property + "PropertyKey", BindingFlags.Static | BindingFlags.NonPublic);
        var key = Assert.IsType<DependencyPropertyKey>(field?.GetValue(null));
        element.SetValue(key, value);
    }

    private static Grid CreateView(bool withTextEditors = false)
    {
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var appPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/App.xaml"));
        var app = XElement.Load(appPath);
        var content = withTextEditors
            ? new XElement(ui + "StackPanel", new XAttribute("Width", 180),
                new[] { (Name: "单条命令", Text: "AT"), (Name: "循环间隔", Text: "1000"), (Name: "循环次数", Text: "0") }
                    .Select(editor => new XElement(ui + "TextBox", new XAttribute("AutomationProperties.Name", editor.Name),
                        new XAttribute("Text", editor.Text), new XAttribute("Height", 28))))
            : new XElement(ui + "ComboBox", new XAttribute("SelectedIndex", 0), new XAttribute("Width", 100),
                new XAttribute("VerticalAlignment", "Top"),
                new XElement(ui + "ComboBoxItem", "文本"), new XElement(ui + "ComboBoxItem", "HEX"));
        var view = new XElement(ui + "Grid", new XAttribute(XNamespace.Xmlns + "x", xaml),
            new XElement(ui + "Grid.Resources", app.Element(ui + "Application.Resources")!.Elements().Where(item =>
                item.Name == ui + "SolidColorBrush" || item.Name == ui + "Style" &&
                (string?)item.Attribute("TargetType") is "TabItem" or "TabControl" or "ComboBox" or "ComboBoxItem" or "TextBox")),
            new XElement(ui + "TabControl", new XAttribute("SelectedIndex", 0),
                new XElement(ui + "TabItem", new XAttribute("Header", "单条命令"), content),
                new XElement(ui + "TabItem", new XAttribute("Header", "命令组"))));
        return (Grid)XamlReader.Parse(view.ToString());
    }

    private static HwndSource CreateHiddenHost(Grid view)
    {
        var host = new HwndSource(new HwndSourceParameters("TabHeaderFeedbackTest")
        {
            Width = 280, Height = 130, PositionX = -20000, PositionY = -20000,
            WindowStyle = unchecked((int)0x80000000)
        });
        host.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
        host.RootVisual = view;
        Drain(view);
        view.Measure(new Size(280, 130));
        view.Arrange(new Rect(0, 0, 280, 130));
        view.UpdateLayout();
        return host;
    }

    private static void Drain(FrameworkElement view) => view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "页签样式测试超时");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
