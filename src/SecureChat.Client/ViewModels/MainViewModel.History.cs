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
using SecureChat.Crypto;
using Serilog;

namespace SecureChat.Client.ViewModels;

/// <summary>Домен «История и навигация» ViewModel: пагинация, выбор чата, поиск по чату (партиал).</summary>
public partial class MainViewModel
{
    // ---------- Поиск по выбранному чату (строка поиска) ----------

    /// <summary>Ctrl+F: показать/скрыть строку поиска в текущем чате.</summary>
    [RelayCommand]
    private void ToggleChatSearch()
    {
        if (IsChatSearchVisible)
        {
            CloseChatSearch();
            return;
        }
        IsChatSearchVisible = true;
        FocusSearchRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CloseChatSearch()
    {
        IsChatSearchVisible = false;
        ChatSearchQuery = "";
        _chatSearchMatches.Clear();
        _chatSearchIndex = -1;
        SelectedMessage = null;
    }

    partial void OnChatSearchQueryChanged(string value) => RunChatSearch();

    private ObservableCollection<DialogMessage>? CurrentChatCollection()
    {
        if (SelectedChat is ChannelItem channel)
            return _allChannelMessages.TryGetValue(channel.Id, out var c) ? c : null;
        if (_currentContactId > 0)
            return _allDialogs.TryGetValue(_currentContactId, out var d) ? d : null;
        return null;
    }

    private void RunChatSearch()
    {
        _chatSearchMatches.Clear();
        _chatSearchIndex = -1;
        SelectedMessage = null;

        string query = ChatSearchQuery.Trim();
        if (query.Length < 1)
        {
            ChatSearchCount = "";
            return;
        }

        var collection = CurrentChatCollection();
        if (collection == null)
        {
            ChatSearchCount = "Выберите чат";
            return;
        }

        _chatSearchMatches = collection
            .Where(m => m.ContentType == "Text" && m.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        ChatSearchCount = _chatSearchMatches.Count == 0 ? "Нет совпадений" : $"1/{_chatSearchMatches.Count}";
        if (_chatSearchMatches.Count > 0) ShowChatSearchMatch(0);
    }

    [RelayCommand]
    private void NextChatSearchMatch()
    {
        if (_chatSearchMatches.Count == 0) return;
        ShowChatSearchMatch((_chatSearchIndex + 1) % _chatSearchMatches.Count);
    }

    private void ShowChatSearchMatch(int index)
    {
        _chatSearchIndex = index;
        var msg = _chatSearchMatches[index];
        SelectedMessage = msg;
        ScrollToMessageRequested?.Invoke(this, msg);
        ChatSearchCount = $"{index + 1}/{_chatSearchMatches.Count}";
    }

    // ---------- Direct-история (курсорная пагинация) ----------

    /// <summary>
    /// Загрузка страницы Direct-истории (курсорная пагинация).
    /// loadMore=false — первая страница при открытии диалога; true — «Загрузить ещё» (prepend).
    /// </summary>
    private async Task LoadDirectHistoryAsync(int contactId, bool loadMore)
    {
        string? before = loadMore && _oldestDirectTimestamp.TryGetValue(contactId, out var t) ? t : null;
        var resp = await _network.GetHistoryAsync(new GetHistoryRequestPayload
        { ContactId = contactId, BeforeTimestamp = before, Limit = 50 });
        if (resp == null) return;

        _directHasMore[contactId] = resp.HasMore;
        if (resp.Messages.Count > 0)
            _oldestDirectTimestamp[contactId] = resp.Messages[0].Timestamp;

        RunOnUi(() =>
        {
            if (!_allDialogs.ContainsKey(contactId))
                _allDialogs[contactId] = new ObservableCollection<DialogMessage>();
            var dialog = _allDialogs[contactId];
            var existingIds = new HashSet<string>(dialog.Select(m => m.Id));

            foreach (var hm in resp.Messages)
            {
                if (existingIds.Contains(hm.MessageId)) continue;

                // сессионный ключ: из записи истории (EncryptedKey/Self) или кэша диалога
                byte[]? sessionKey = _direct.ResolveHistoryKey(contactId, _clientId, hm.SenderId,
                    hm.EncryptedKey, hm.EncryptedKeySelf);
                if (sessionKey == null) continue;

                DialogMessage dm;
                if (hm.ContentType == "Text" && hm.Ciphertext != null && hm.Nonce != null && hm.Tag != null)
                {
                    string plainText = _direct.DecryptText(sessionKey, hm.Nonce, hm.Ciphertext, hm.Tag);
                    dm = new DialogMessage
                    {
                        Id = hm.MessageId,
                        SenderId = hm.SenderId,
                        ReceiverId = hm.ReceiverId,
                        Text = plainText,
                        ContentType = "Text",
                        Status = ChatTexts.MapStatusGlyph(hm.Status),
                        RawStatus = hm.Status,
                        IsOutgoing = hm.SenderId == _clientId,
                        Timestamp = DateTime.Parse(hm.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime()
                    };
                }
                else if (hm.ContentType == "File")
                {
                    dm = new DialogMessage
                    {
                        Id = hm.MessageId,
                        SenderId = hm.SenderId,
                        ReceiverId = hm.ReceiverId,
                        FilePath = hm.FileName ?? "file",
                        FileSizeText = ChatTexts.FormatFileSize(hm.FileSize),
                        ContentType = "File",
                        Status = ChatTexts.MapStatusGlyph(hm.Status),
                        RawStatus = hm.Status,
                        IsOutgoing = hm.SenderId == _clientId,
                        Timestamp = DateTime.Parse(hm.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime()
                    };
                }
                else continue;

                if (hm.IsDeleted)
                {
                    dm.Text = "Сообщение удалено";
                    dm.ContentType = "Text";
                }
                dm.IsEdited = hm.IsEdited;
                dm.ReplyToMessageId = hm.ReplyToMessageId;
                ApplyReplyPreview(dm, dialog);

                if (loadMore) dialog.Insert(0, dm); // «ещё» — старые сообщения сверху
                else dialog.Add(dm);
                existingIds.Add(hm.MessageId);
            }

            if (_currentContactId == contactId)
            {
                CurrentMessages = dialog;
                UpdateLoadMoreVisibility();
            }
        });
    }

    private void UpdateLoadMoreVisibility()
    {
        bool hasMore = SelectedChat is ChannelItem channel
            ? _channelHasMore.TryGetValue(channel.Id, out var ch) && ch
            : _currentContactId > 0 && _directHasMore.TryGetValue(_currentContactId, out var dh) && dh;
        IsLoadMoreVisible = hasMore;
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (SelectedChat is ChannelItem channel)
        {
            await LoadChannelHistoryPageAsync(channel.Id, loadMore: true);
        }
        else if (_currentContactId > 0)
        {
            await LoadDirectHistoryAsync(_currentContactId, loadMore: true);
        }
        UpdateLoadMoreVisibility();
    }

    // ---------- Выбор чата (вместо ContactsListBox_SelectionChanged) ----------

    partial void OnSelectedChatChanged(object? value) => _ = HandleSelectedChatChangedAsync(value);

    private async Task HandleSelectedChatChangedAsync(object? value)
    {
        try
        {
            // единый список: выбор канала
            if (value is ChannelItem channel)
            {
                _currentContactId = -1;
                channel.UnreadCount = 0;

                if (!_allChannelMessages.ContainsKey(channel.Id))
                    _allChannelMessages[channel.Id] = new ObservableCollection<DialogMessage>();
                CurrentMessages = _allChannelMessages[channel.Id];

                if (!_channelCrypto.HasGroupKey(channel.Id))
                {
                    var joinResp = await _network.JoinChannelAsync(new JoinChannelPayload { ChannelId = channel.Id });
                    if (joinResp?.Status == "Ok" && !_channelCrypto.HasGroupKey(channel.Id) && channel.IsOwner)
                    {
                        // Восстановление для каналов, созданных до сохранения ключа владельца на сервере
                        await _channelKeys.RotateAsync(channel.Id);
                    }
                }

                await CacheChannelMemberNamesAsync(channel.Id);
                await EnsureChannelHistoryAsync(channel.Id);
                UpdateChannelPermissions();
                UpdateLoadMoreVisibility();
                return;
            }

            // выбор контакта
            if (value is ContactItem contact)
            {
                _currentContactId = contact.Id;
                contact.UnreadCount = 0;
                if (!_allDialogs.ContainsKey(_currentContactId))
                    _allDialogs[_currentContactId] = new ObservableCollection<DialogMessage>();
                CurrentMessages = _allDialogs[_currentContactId];

                if (_allDialogs[_currentContactId].Count == 0)
                    await LoadDirectHistoryAsync(contact.Id, loadMore: false);

                // Read-статусы: диалог открыт — все непрочитанные входящие сообщения помечаются Read
                foreach (var m in _allDialogs[_currentContactId].Where(m => !m.IsOutgoing && m.RawStatus != "Read"))
                {
                    m.ApplyStatus("Read", ChatTexts.MapStatusGlyph("Read"));
                    await _network.AckAsync(new AckPayload { MessageId = m.Id, Status = "Read" });
                }

                UpdateChannelPermissions();
                UpdateLoadMoreVisibility();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to handle selected chat");
        }
    }

}
