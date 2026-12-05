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
            string normQuery = Validators.NormalizeUsername(query);
            _contactsView.Filter = item =>
            {
                if (item is ContactItem contact)
                {
                    // Поиск по отображаемому имени (DisplayName) и уникальному Username (с '@' или без)
                    return contact.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(normQuery) && !string.IsNullOrEmpty(contact.Username) &&
                            contact.Username.Contains(normQuery, StringComparison.OrdinalIgnoreCase));
                }
                return false;
            };
        }
        _contactsView.Refresh();
    }

    [RelayCommand]
    private async Task AddContactFromSearchAsync()
    {
        string rawInput = SearchQuery.Trim();
        if (string.IsNullOrEmpty(rawInput)) return;

        string normUsername = Validators.NormalizeUsername(rawInput);

        var existingByUsername = _contacts.FirstOrDefault(
            c => !string.IsNullOrEmpty(c.Username) &&
                 string.Equals(c.Username, normUsername, StringComparison.OrdinalIgnoreCase));
        if (existingByUsername != null)
        {
            SearchQuery = "";
            SelectedChat = existingByUsername;
            return;
        }

        if (!string.IsNullOrEmpty(_username) &&
            string.Equals(normUsername, _username, StringComparison.OrdinalIgnoreCase))
        {
            _dialogs.ShowWarning("Нельзя начать диалог с самим собой.", "Ошибка");
            return;
        }

        if (Validators.ValidateUsername(normUsername))
        {
            var addResp = await _network.AddContactAsync(new AddContactPayload { Username = normUsername });
            if (addResp == null)
            {
                _dialogs.ShowError("Сервер не ответил. Попробуйте ещё раз.", "Ошибка");
                return;
            }
            if (addResp.Status == "CannotAddSelf")
            {
                _dialogs.ShowWarning("Нельзя начать диалог с самим собой.", "Ошибка");
                return;
            }
            if (addResp.Status != "Ok")
            {
                _dialogs.ShowError($"Пользователь @{normUsername} не найден на сервере.", "Ошибка");
                return;
            }

            if (!string.IsNullOrEmpty(addResp.PublicKey))
                _publicKeys.Set(addResp.ContactId, addResp.PublicKey);

            var contact = _contacts.FirstOrDefault(c => c.Id == addResp.ContactId);
            if (contact == null)
            {
                contact = new ContactItem
                {
                    Id = addResp.ContactId,
                    Username = addResp.Username,
                    RawName = addResp.DisplayName,
                    IsOnline = addResp.IsOnline
                };
                _contacts.Add(contact);
            }
            else
            {
                contact.Username = addResp.Username;
                contact.RawName = addResp.DisplayName;
                contact.IsOnline = addResp.IsOnline;
            }

            if (!_allDialogs.ContainsKey(contact.Id))
                _allDialogs[contact.Id] = new ObservableCollection<DialogMessage>();

            SearchQuery = "";
            SelectedChat = contact;
        }
        else
        {
            var matchingContacts = _contactsView.Cast<ContactItem>().ToList();
            if (matchingContacts.Count == 1) SelectedChat = matchingContacts[0];
            else if (rawInput.StartsWith('@'))
                _dialogs.ShowWarning("Некорректный Username: 3–32 символа (латиница a-z, цифры 0-9, _).", "Ошибка");
        }
    }

    // Публичные ключи собеседников — в IContactPublicKeyService (кэш + typed-запрос).

    // ---------- События профиля контактов ----------

    private void OnUserProfileUpdated(UserProfileUpdatedPayload update)
    {
        RunOnUi(() =>
        {
            var contact = _contacts.FirstOrDefault(c => c.Id == update.UserId);
            if (contact != null)
            {
                if (!string.IsNullOrEmpty(update.Username)) contact.Username = update.Username;
                contact.RawName = update.DisplayName;
            }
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
                if (contact != null)
                {
                    contact.Username = info.Username;
                    contact.RawName = info.DisplayName;
                }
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
                _contacts.Add(new ContactItem
                {
                    Id = user.Id,
                    Username = user.Username,
                    RawName = user.DisplayName,
                    IsOnline = user.IsOnline
                });
            }
            if (_contacts.Count > 0 && _currentContactId == -1 && SelectedChat == null)
                SelectedChat = _contacts[0];
            Log.Debug("Contact list loaded count={Count}", list.Contacts.Count);
        });
    }

}
