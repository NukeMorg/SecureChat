using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SecureChat.Client.Models;
using SecureChat.Client.Views;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Разметка единого списка чатов (MainWindow.xaml): горизонтальный скролл отключён,
/// бейдж непрочитанных в шаблоне контакта/канала стоит в собственной колонке у правого края —
/// длинное имя обрезается многоточием и не выталкивает и не перекрывает индикатор.
/// Шаблоны загружаются из реального окна на UI-потоке и раскладываются при узкой ширине.
/// </summary>
public class ChatListTemplateTests
{
    private const string LongText =
        "Очень длинное название чата или контакта, которое заведомо не помещается в панель и должно обрезаться";

    private static void WithWindow(Action<MainWindow> action)
    {
        var window = new MainWindow(new MainViewModelFixture([]).ViewModel);
        try { action(window); }
        finally { window.Close(); }
    }

    [Fact]
    public Task ContactsListBox_DisablesHorizontalScrollBar() => WpfTestHost.RunAsync(() =>
    {
        WithWindow(window =>
        {
            var list = (ListBox)window.FindName("ContactsListBox");
            Assert.Equal(ScrollBarVisibility.Disabled, ScrollViewer.GetHorizontalScrollBarVisibility(list));
        });
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("ContactTemplate")]
    [InlineData("ChannelTemplate")]
    public Task ChatItemTemplate_LongText_KeepsBadgePinnedToRightEdge(string templateKey) =>
        WpfTestHost.RunAsync(() =>
        {
            WithWindow(window =>
            {
                object item = templateKey == "ContactTemplate"
                    ? new ContactItem { Id = 1, RawName = LongText, StatusText = LongText, UnreadCount = 250 }
                    : new ChannelItem { Id = "ch-1", Name = LongText, Subtitle = LongText, UnreadCount = 250 };

                var root = (Border)((DataTemplate)window.FindResource(templateKey)).LoadContent();
                root.DataContext = item;

                // ширина строки как в левой панели: контент не должен её превышать
                const double width = 264;
                root.Measure(new Size(width, double.PositiveInfinity));
                root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
                root.UpdateLayout();

                var grid = (Grid)root.Child;
                var texts = Descendants<TextBlock>(grid).ToList();
                var badgeBox = Bounds(texts.Single(t => t.Text == "● 99+"), grid);

                Assert.True(badgeBox.Width > 0);                      // индикатор видим
                Assert.Equal(grid.ActualWidth, badgeBox.Right, 1);    // прижат к правому краю
                Assert.True(root.DesiredSize.Width <= width);         // без горизонтального переполнения

                var clipped = texts.Where(t => t.Text == LongText).ToList();
                Assert.NotEmpty(clipped);
                foreach (var text in clipped)
                {
                    Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
                    Assert.True(Bounds(text, grid).Right <= badgeBox.Left); // имя не заезжает под бейдж
                }
            });
            return Task.CompletedTask;
        });

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
