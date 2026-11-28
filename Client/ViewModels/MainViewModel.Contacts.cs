using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using SecureChat.Client.Models;
using SecureChat.Client.Services;
using SecureChat.Core;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>Домен «Контакты» ViewModel: поиск/добавление, список, обновления профилей (партиал).</summary>
public partial class MainViewModel
{
    // ---------- Поиск/добавление контактов ----------

    partial void OnSearchQueryChanged(string value) => ApplyContactsFilter();

    private void ApplyContactsFilter()
    {
        string query = SearchQuery.Trim();
        if (string.IsNullOrEmpty(query)) _contactsView.Filter = null;
        else
        {
            _contactsView.Filter = item =>
            {
                if (item is ContactItem contact)
                {
                    // Поиск по имени из профиля (регистронезависимо, запрос уже обрезан);
                    // точный ID оставлен для добавления/открытия диалога по ID
                    return contact.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || contact.Id.ToString() == query;
                }
                return false;
            };
        }
        _contactsView.Refresh();
    }

    [RelayCommand]
    private async Task AddContactFromSearchAsync()
    {
        string input = SearchQuery.Trim();
        if (string.IsNullOrEmpty(input)) return;

        if (int.TryParse(input, out int id) && id > 0)
        {
            if (id == _clientId)
            {
                _dialogs.ShowWarning("Нельзя начать диалог с самим собой.", "Ошибка");
                return;
            }
            var existingContact = _contacts.FirstOrDefault(c => c.Id == id);
            if (existingContact != null)
            {
                SearchQuery = "";
                SelectedChat = existingContact;
                return;
            }

            var newContact = new ContactItem { Id = id, RawName = $"User {id}", IsOnline = false };
            _contacts.Add(newContact);
            if (!_allDialogs.ContainsKey(id)) _allDialogs[id] = new ObservableCollection<DialogMessage>();

            var addResp = await _network.AddContactAsync(new AddContactPayload { ContactId = id });
            if (addResp is { Status: "NotFound" })
            {
                RemoveUnknownContact(id);
                return;
            }

            // имя из профиля — сразу из typed-ответа
            var info = await _network.GetUserInfoAsync(new GetUserInfoPayload { TargetId = id });
            if (info is { Status: "Ok" }) newContact.RawName = info.UserName;

            SearchQuery = "";
            SelectedChat = newContact;
        }
        else
        {
            var matchingContacts = _contactsView.Cast<ContactItem>().ToList();
            if (matchingContacts.Count == 1) SelectedChat = matchingContacts[0];
        }
    }

    // Публичные ключи собеседников — в IContactPublicKeyService (кэш + typed-запрос).

    // ---------- События профиля контактов ----------

    private void OnUserProfileUpdated(UserProfileUpdatedPayload update)
    {
        RunOnUi(() =>
        {
            var contact = _contacts.FirstOrDefault(c => c.Id == update.UserId);
            if (contact != null) contact.RawName = update.UserName;
        });
    }

    /// <summary>Имя из профиля контакта (typed-ответ GetUserInfo) — обновить элемент списка.</summary>
    private void ApplyUserInfo(UserInfoResponsePayload info)
    {
        RunOnUi(() =>
        {
            if (info.Status == "Ok")
            {
                var contact = _contacts.FirstOrDefault(c => c.Id == info.UserId);
                if (contact != null) contact.RawName = info.UserName;
            }
        });
    }

    // ---------- Список контактов (результат GetContacts) ----------

    private void ApplyContactList(ContactListPayload list)
    {
        RunOnUi(() =>
        {
            _contacts.Clear();
            foreach (var user in list.Contacts)
            {
                if (!_allDialogs.ContainsKey(user.Id))
                    _allDialogs[user.Id] = new ObservableCollection<DialogMessage>();
                _contacts.Add(new ContactItem { Id = user.Id, RawName = user.Name, IsOnline = user.IsOnline });
            }
            if (_contacts.Count > 0 && _currentContactId == -1 && SelectedChat == null)
                SelectedChat = _contacts[0];
            Log.Debug("Contact list loaded count={Count}", list.Contacts.Count);
        });
    }

}
