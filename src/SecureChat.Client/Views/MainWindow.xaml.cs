using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using SecureChat.Client.Models;
using SecureChat.Client.Printing;
using SecureChat.Client.ViewModels;
using Serilog;

namespace SecureChat.Client.Views;

/// <summary>
/// Представление главного окна: вся логика и состояние — в <see cref="MainViewModel"/>.
/// В code-behind остаются только чисто-визуальные вещи: печать (диалоги печати, XPS),
/// фокус полей, прокрутка к найденному сообщению и выбор строки правым кликом.
/// </summary>
public partial class MainWindow : Window
{
    private static readonly ILogger Log = Serilog.Log.ForContext<MainWindow>();

    private readonly MainViewModel _vm;

    /// <summary>Окно собирается DI-контейнером: ViewModel приходит через конструктор,
    /// данные сессии берутся из ISessionContext (положены при входе/автологине).</summary>
    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = _vm;

        _vm.FocusMessageRequested += (_, _) => MessageTextBox.Focus();
        _vm.FocusSearchRequested += (_, _) => ChatSearchBox.Focus();
        _vm.ScrollToMessageRequested += (_, msg) => MessagesListBox.ScrollIntoView(msg);

        Loaded += async (_, _) => await _vm.InitializeAsync();
    }

    // ---------- Чисто-визуальные обработчики ----------

    /// <summary>Правый клик по строке сообщения — выбираем её, чтобы меню работало с SelectedItem.</summary>
    private void MessageRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && item.DataContext is DialogMessage)
            MessagesListBox.SelectedItem = item.DataContext;
    }

    /// <summary>Правый клик по строке чата/канала/группы — выбираем элемент и подставляем подходящее контекстное меню.</summary>
    private void ChatListRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;
        if (item.DataContext is ContactItem)
        {
            ContactsListBox.SelectedItem = item.DataContext;
            item.ContextMenu = (ContextMenu)FindResource("ContactListItemMenu");
        }
        else if (item.DataContext is ChannelItem)
        {
            ContactsListBox.SelectedItem = item.DataContext;
            item.ContextMenu = (ContextMenu)FindResource("ChannelListItemMenu");
        }
    }

    private void MessageTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            // Ctrl+Enter — новая строка в позиции курсора (перехват до нативной вставки);
            // правка Text с привязкой PropertyChanged уводит значение в ViewModel
            var textBox = (TextBox)sender;
            int caret = textBox.CaretIndex;
            textBox.Text = textBox.Text.Insert(caret, Environment.NewLine);
            textBox.CaretIndex = caret + Environment.NewLine.Length;
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            // Enter — отправка сообщения; Shift+Enter остаётся нативной новой строкой
            _vm.SendTextCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---------- Печать чата: view-специфичный поток печати ----------

    private void PrintChat_Click(object sender, RoutedEventArgs e)
    {
        var textRows = _vm.CollectCurrentChatRows();
        if (textRows == null)
        {
            MessageBox.Show("Выберите чат для печати.", "Печать",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var fileRows = _vm.CollectCurrentChatFileRows();

        // Весь поток (настройки → предпросмотр с «Назад» → печать/XPS) — в PrintService
        var service = new PrintService(_vm.UserName);
        service.RunChatPrintFlow(this, _vm.GetChatTitle(), textRows, fileRows);
    }

    private void Window_Closing(object? sender, CancelEventArgs e) => _ = _vm.OnWindowClosingAsync();
}