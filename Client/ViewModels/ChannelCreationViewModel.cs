using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;

namespace SecureChat.Client.ViewModels;

/// <summary>
/// ViewModel диалога создания канала: название, выбор участников с поиском
/// по имени/@username, валидация названия.
/// </summary>
public partial class ChannelCreationViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;

    public ObservableCollection<ContactSelectionItem> AllItems { get; }
    public ICollectionView ItemsView { get; }

    [ObservableProperty] private string _channelName = "";
    [ObservableProperty] private string _searchQuery = "";

    /// <summary>Тип чата: false — «Группа» (пишут все), true — «Канал» (трансляция: публикуют владелец и админы).</summary>
    [ObservableProperty] private bool _isBroadcast;

    /// <summary>Username выбранных участников (для MainViewModel после закрытия диалога).</summary>
    public List<string> SelectedMemberUsernames => AllItems
        .Where(i => i.IsSelected && !string.IsNullOrWhiteSpace(i.Username))
        .Select(i => i.Username)
        .ToList();

    /// <summary>Тип создаваемого чата для CreateChannelPayload ("Group" | "Channel").</summary>
    public string ChannelType => IsBroadcast ? "Channel" : "Group";

    /// <summary>Валидация пройдена — представление закрывает окно с DialogResult=true.</summary>
    public event EventHandler? ConfirmRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? FocusNameRequested;

    public ChannelCreationViewModel(IEnumerable<ContactItem> contacts, IDialogService dialogs)
    {
        _dialogs = dialogs;
        AllItems = new ObservableCollection<ContactSelectionItem>(
            contacts.Select(c => new ContactSelectionItem
            {
                Id = c.Id,
                Username = c.Username,
                Name = c.Name,
                RawName = c.RawName,
                IsOnline = c.IsOnline,
                IsSelected = false
            })
        );
        ItemsView = CollectionViewSource.GetDefaultView(AllItems);
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        string query = SearchQuery.Trim();
        if (string.IsNullOrEmpty(query))
        {
            ItemsView.Filter = null;
        }
        else
        {
            string normQuery = Validators.NormalizeUsername(query);
            ItemsView.Filter = item =>
            {
                if (item is ContactSelectionItem ci)
                {
                    return (!string.IsNullOrEmpty(ci.RawName) && ci.RawName.Contains(query, StringComparison.OrdinalIgnoreCase))
                        || ci.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(normQuery) && !string.IsNullOrEmpty(ci.Username) &&
                            ci.Username.Contains(normQuery, StringComparison.OrdinalIgnoreCase));
                }
                return false;
            };
        }
        ItemsView.Refresh();
    }

    [RelayCommand]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(ChannelName.Trim()))
        {
            _dialogs.ShowWarning("Введите название канала.", "Ошибка");
            FocusNameRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        ConfirmRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel() => CancelRequested?.Invoke(this, EventArgs.Empty);
}
