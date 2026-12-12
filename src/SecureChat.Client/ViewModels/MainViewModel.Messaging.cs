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

/// <summary>Домен «Переписка» ViewModel: отправка/приём, reply/edit/delete, канальные сообщения (партиал).</summary>
public partial class MainViewModel
{
    // ---------- Каналы: переписка и история ----------

    private async Task CacheChannelMemberNamesAsync(string channelId)
    {
        if (_channelMemberNames.ContainsKey(channelId)) return;
        var resp = await _network.GetChannelMembersAsync(new JoinChannelPayload { ChannelId = channelId });
        if (resp == null) return;
        _channelMemberNames[channelId] = resp.Members.ToDictionary(
            m => m.UserId,
            m => string.IsNullOrWhiteSpace(m.DisplayName) ? $"@{m.Username}" : m.DisplayName);
    }

    private string GetChannelMemberName(string channelId, int userId) =>
        _channelMemberNames.TryGetValue(channelId, out var names) && names.TryGetValue(userId, out var name)
            ? name
            : $"User {userId}";

    private async Task EnsureChannelHistoryAsync(string channelId)
    {
        if (_loadedChannelIds.Contains(channelId)) return;
        if (await LoadChannelHistoryPageAsync(channelId, loadMore: false))
            _loadedChannelIds.Add(channelId);
    }

    /// <summary>Страница истории канала; loadMore — «Загрузить ещё» (prepend старых сообщений).</summary>
    private async Task<bool> LoadChannelHistoryPageAsync(string channelId, bool loadMore)
    {
        string? before = loadMore && _oldestChannelTimestamp.TryGetValue(channelId, out var t) ? t : null;
        var resp = await _network.GetChannelHistoryAsync(new GetChannelHistoryPayload
        { ChannelId = channelId, BeforeTimestamp = before, Limit = 50 });
        if (resp == null) return false;

        var messages = resp.Messages;
        messages.Reverse(); // сервер отдаёт по убыванию времени; расшифровка и вставка — по возрастанию

        _channelHasMore[channelId] = resp.HasMore;
        if (messages.Count > 0)
            _oldestChannelTimestamp[channelId] = messages[0].Timestamp;

        bool missingKey = !_channelCrypto.HasGroupKey(channelId);
        int insertIndex = 0;

        foreach (var m in messages)
        {
            var msg = BuildHistoryDialogMessage(channelId, m);
            if (msg == null) continue;
            if (AddChannelMessage(channelId, msg, loadMore ? insertIndex : null))
                insertIndex++;
        }

        bool hasUndecryptedText = missingKey && messages.Any(m => m.ContentType == "Text" && !string.IsNullOrEmpty(m.Ciphertext));
        return !hasUndecryptedText;
    }

    private DialogMessage? BuildHistoryDialogMessage(string channelId, ChannelMessageDto m)
    {
        DateTime localTime = DateTime.Parse(m.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime();
        bool isOutgoing = m.SenderId == _clientId;
        string senderName = isOutgoing ? "" : GetChannelMemberName(channelId, m.SenderId);

        string? plainText = null;
        if (m.ContentType == "Text" && !string.IsNullOrEmpty(m.Ciphertext))
        {
            plainText = _channelKeys.DecryptHistoryText(channelId, m.SenderId, m.ChainIteration,
                m.Nonce ?? "", m.Ciphertext, m.Tag ?? "");
            if (plainText != null)
            {
                // Сдвигаем курсор ratchet, чтобы после перезапуска следующие сообщения не повторяли ChainIteration
                _channelCrypto.AdvanceCursorPast(channelId, m.SenderId, m.ChainIteration);
            }
            else if (!m.IsDeleted)
            {
                Log.Warning("History skipped: no GroupKey or bad tag channelId={ChannelId} messageId={MessageId}",
                    channelId, m.MessageId);
                return null;
            }
        }

        if (m.IsDeleted)
        {
            return new DialogMessage
            {
                Id = m.MessageId,
                SenderId = m.SenderId,
                Text = "Сообщение удалено",
                ContentType = "Text",
                Status = isOutgoing ? "✓" : "",
                RawStatus = isOutgoing ? "Sent" : "",
                IsOutgoing = isOutgoing,
                SenderName = senderName,
                Timestamp = localTime
            };
        }

        if (m.ContentType == "File")
        {
            return new DialogMessage
            {
                Id = m.MessageId,
                SenderId = m.SenderId,
                FilePath = m.FileName ?? "file",
                FileSizeText = ChatTexts.FormatFileSize(m.FileSize),
                ContentType = "File",
                Status = isOutgoing ? "✓" : "",
                RawStatus = isOutgoing ? "Sent" : "",
                IsOutgoing = isOutgoing,
                SenderName = senderName,
                Timestamp = localTime,
                ReplyToMessageId = m.ReplyToMessageId
            };
        }

        if (plainText == null) return null;

        return new DialogMessage
        {
            Id = m.MessageId,
            SenderId = m.SenderId,
            Text = plainText,
            ContentType = "Text",
            Status = isOutgoing ? "✓" : "",
            RawStatus = isOutgoing ? "Sent" : "",
            IsOutgoing = isOutgoing,
            SenderName = senderName,
            Timestamp = localTime,
            ReplyToMessageId = m.ReplyToMessageId
        };
    }

    private bool AddChannelMessage(string channelId, DialogMessage msg, int? insertAt = null)
    {
        if (!_allChannelMessages.ContainsKey(channelId))
            _allChannelMessages[channelId] = new ObservableCollection<DialogMessage>();
        var col = _allChannelMessages[channelId];
        if (col.Any(m => m.Id == msg.Id)) return false;

        if (string.IsNullOrEmpty(msg.ReplyPreview))
            ApplyReplyPreview(msg, col);
        if (insertAt.HasValue) col.Insert(Math.Clamp(insertAt.Value, 0, col.Count), msg);
        else col.Add(msg);
        if (SelectedChat is ChannelItem ch && ch.Id == channelId)
            CurrentMessages = col;
        return true;
    }

    private void OnIncomingChannelMessage(IncomingChannelMessagePayload msg)
    {
        RunOnUi(() =>
        {
            if (msg.ContentType == "File")
            {
                // ключ живого сообщения (с replay-защитой) для файла нужен в отдельном потоке
                byte[]? fileKey = _channelCrypto.GetMessageKey(msg.ChannelId, msg.SenderId, msg.ChainIteration);
                if (fileKey == null)
                {
                    Log.Warning("Channel file dropped (no key or replay) channelId={ChannelId} senderId={SenderId} iteration={Iteration}",
                        msg.ChannelId, msg.SenderId, msg.ChainIteration);
                    return;
                }
                ReceiveChannelFile(msg, fileKey);
                return;
            }
            if (msg.ContentType != "Text" || msg.EncryptedData == null) return;

            string? plainText = _channelKeys.DecryptLiveText(msg.ChannelId, msg.SenderId, msg.ChainIteration,
                msg.EncryptedData.Nonce, msg.EncryptedData.Ciphertext, msg.EncryptedData.Tag);
            if (plainText == null) return; // детали — в логе сервиса (нет ключа/replay/неверный тег)

            var dm = new DialogMessage
            {
                Id = msg.MessageId,
                SenderId = msg.SenderId,
                Text = plainText,
                ContentType = "Text",
                Status = "",
                IsOutgoing = msg.SenderId == _clientId,
                SenderName = msg.SenderId == _clientId ? "" : GetChannelMemberName(msg.ChannelId, msg.SenderId),
                Timestamp = DateTime.Parse(msg.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime(),
                ReplyToMessageId = msg.ReplyToMessageId
            };
            if (_allChannelMessages.TryGetValue(msg.ChannelId, out var chanCol))
                ApplyReplyPreview(dm, chanCol);

            // упоминание @ник: подсветка в имени отправителя
            if (dm.Text.Contains("@" + _userName, StringComparison.OrdinalIgnoreCase))
                dm.SenderName = "🔔 " + (dm.SenderName == "" ? _userName : dm.SenderName);

            AddChannelMessage(msg.ChannelId, dm);

            // счётчик непрочитанных канала
            if (SelectedChat is not ChannelItem current || current.Id != msg.ChannelId)
            {
                var channelItem = _channels.FirstOrDefault(c => c.Id == msg.ChannelId);
                if (channelItem != null) channelItem.UnreadCount++;
            }
        });
    }

    /// <summary>Отправка сообщения в канал: MessageKey из ratchet, AES-GCM, ChainIteration.</summary>
    private async Task SendChannelMessageTextAsync(string channelId, string text)
    {
        // защита от рассинхрона UI: в канале-трансляции публикуют только владелец и админы
        var channel = _channels.FirstOrDefault(c => c.Id == channelId);
        if (channel is { CanPost: false })
        {
            _dialogs.ShowInfo(LocalizationSource.Get("ChannelReadOnlyHint"), LocalizationSource.Get("MenuChannels"));
            return;
        }

        var next = _channelCrypto.GetNextMessageKey(channelId, _clientId);
        if (next == null)
        {
            _dialogs.ShowInfo("Ключ канала ещё не получен — дождитесь доставки от владельца.", "Каналы");
            return;
        }
        var (messageKey, iteration) = next.Value;

        byte[] plain = Encoding.UTF8.GetBytes(text);
        var (ct, nonce, tag) = _crypto.AesGcmEncrypt(messageKey, plain);
        string msgId = Guid.NewGuid().ToString();

        var outgoing = new DialogMessage
        {
            Id = msgId,
            SenderId = _clientId,
            Text = text,
            ContentType = "Text",
            Status = "◷",
            RawStatus = "Sending",
            IsOutgoing = true,
            Timestamp = DateTime.Now,
            ReplyToMessageId = _replyToMessageId
        };
        if (_allChannelMessages.TryGetValue(channelId, out var replyCol))
            ApplyReplyPreview(outgoing, replyCol);
        AddChannelMessage(channelId, outgoing);

        await _network.SendChannelMessageAsync(new SendChannelMessagePayload
        {
            ChannelId = channelId,
            MessageId = msgId,
            ChainIteration = iteration,
            EncryptedData = new EncryptedData
            {
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(ct),
                Tag = Convert.ToBase64String(tag)
            },
            ContentType = "Text",
            ReplyToMessageId = _replyToMessageId
        });

        outgoing.ApplyStatus("Sent", ChatTexts.MapStatusGlyph("Sent"));
        RefreshCurrentView();

        Log.Information("Channel message sent channelId={ChannelId} length={Length} iteration={Iteration} messageId={MessageId}",
            channelId, text.Length, iteration, msgId);

        MessageText = "";
        ClearReply();
    }

    /// <summary>Отправка файла в канал: ≤MaxFileBytes, шифрование MessageKey из ratchet.</summary>
    private async Task SendChannelFileAsync()
    {
        if (SelectedChat is not ChannelItem channel)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectChannel"), LocalizationSource.Get("Info"));
            return;
        }
        if (channel is { CanPost: false })
        {
            _dialogs.ShowInfo(LocalizationSource.Get("ChannelReadOnlyHint"), LocalizationSource.Get("MenuChannels"));
            return;
        }
        if (!_channelCrypto.HasGroupKey(channel.Id))
        {
            _dialogs.ShowInfo("Ключ канала ещё не получен — дождитесь доставки от владельца.", "Каналы");
            return;
        }

        string? path = _dialogs.PickFile("Выберите файл", "Все файлы|*.*");
        if (path == null) return;

        var file = new FileInfo(path);
        if (file.Length > ProtocolLimits.MaxFileBytes)
        {
            _dialogs.ShowError($"Файл больше {ProtocolLimits.MaxFileBytes / (1024 * 1024)} МБ.", "Ошибка");
            return;
        }

        var next = _channelCrypto.GetNextMessageKey(channel.Id, _clientId);
        if (next == null)
        {
            _dialogs.ShowInfo("Ключ канала ещё не получен — дождитесь доставки от владельца.", "Каналы");
            return;
        }

        try
        {
            var (messageKey, iteration) = next.Value;
            byte[] fileData = await File.ReadAllBytesAsync(path);
            var (ctB64, nonceB64, tagB64) = await Task.Run(() =>
            {
                var (ct, nonce, tag) = _crypto.AesGcmEncrypt(messageKey, fileData);
                return (Convert.ToBase64String(ct), Convert.ToBase64String(nonce), Convert.ToBase64String(tag));
            });
            string msgId = Guid.NewGuid().ToString();
            string fileName = Path.GetFileName(path);

            var outgoingFile = new DialogMessage
            {
                Id = msgId,
                SenderId = _clientId,
                FilePath = fileName,
                FileSizeText = ChatTexts.FormatFileSize(fileData.Length),
                ContentType = "File",
                Status = "◷",
                RawStatus = "Sending",
                IsOutgoing = true,
                Timestamp = DateTime.Now
            };
            AddChannelMessage(channel.Id, outgoingFile);

            await _network.SendChannelMessageAsync(new SendChannelMessagePayload
            {
                ChannelId = channel.Id,
                MessageId = msgId,
                ChainIteration = iteration,
                EncryptedData = new EncryptedData
                {
                    Nonce = nonceB64,
                    Ciphertext = ctB64,
                    Tag = tagB64
                },
                ContentType = "File",
                FileName = fileName,
                FileSize = fileData.Length,
                FileTransferId = Guid.NewGuid().ToString()
            });

            outgoingFile.ApplyStatus("Sent", ChatTexts.MapStatusGlyph("Sent"));
            RefreshCurrentView();

            Log.Information("Channel file sent channelId={ChannelId} {FileName} ({Size}B) iteration={Iteration} messageId={MessageId}",
                channel.Id, fileName, fileData.Length, iteration, msgId);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to send channel file channelId={ChannelId}", channel.Id);
            _dialogs.ShowError($"Не удалось отправить файл: {ex.Message}", "Ошибка");
        }
    }

    /// <summary>Приём файла из канала: расшифровка и безопасное сохранение в Downloads.</summary>
    private void ReceiveChannelFile(IncomingChannelMessagePayload msg, byte[] messageKey)
    {
        try
        {
            byte[] plain = _crypto.AesGcmDecrypt(messageKey,
                Convert.FromBase64String(msg.EncryptedData!.Nonce),
                Convert.FromBase64String(msg.EncryptedData.Ciphertext),
                Convert.FromBase64String(msg.EncryptedData.Tag));

            // имя файла — от отправителя (недоверенный источник): санитизация внутри SaveToDownloads
            string path = FileTransferManager.SaveToDownloads(plain, msg.FileName);

            AddChannelMessage(msg.ChannelId, new DialogMessage
            {
                Id = msg.MessageId,
                SenderId = msg.SenderId,
                FilePath = path,
                FileSizeText = ChatTexts.FormatFileSize(plain.Length),
                ContentType = "File",
                Status = "",
                IsOutgoing = false,
                SenderName = GetChannelMemberName(msg.ChannelId, msg.SenderId),
                Timestamp = DateTime.Parse(msg.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToLocalTime()
            });

            Log.Information("Channel file received {FileName} ({Size}B) from userId={SenderId} channelId={ChannelId}",
                msg.FileName, plain.Length, msg.SenderId, msg.ChannelId);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Channel file decrypt failed channelId={ChannelId} messageId={MessageId}",
                msg.ChannelId, msg.MessageId);
        }
    }

    // ---------- Reply ----------

    /// <summary>Цитата строится локально: сервер не видит plaintext (E2E).</summary>
    private void ApplyReplyPreview(DialogMessage dm, IEnumerable<DialogMessage> collection)
    {
        if (string.IsNullOrEmpty(dm.ReplyToMessageId)) return;
        var original = collection.FirstOrDefault(m => m.Id == dm.ReplyToMessageId);
        if (original == null)
        {
            dm.ReplyPreview = "↩ ответ на сообщение";
            return;
        }
        string author = original.IsOutgoing ? _userName : ResolveSenderName(original);
        string text = original.ContentType == "Text" ? original.Text : (original.FilePath ?? "файл");
        if (text.Length > 100) text = text[..100] + "…";
        dm.ReplyPreview = $"↩ {author}: {text}";
    }

    private string ResolveSenderName(DialogMessage msg)
    {
        if (SelectedChat is ChannelItem channel)
            return GetChannelMemberName(channel.Id, msg.SenderId);
        var contact = _contacts.FirstOrDefault(c => c.Id == msg.SenderId);
        return contact != null ? contact.RawName : $"User {msg.SenderId}";
    }

    private void StartReply(DialogMessage msg)
    {
        _replyToMessageId = msg.Id;
        string author = msg.IsOutgoing ? _userName : ResolveSenderName(msg);
        string preview = msg.ContentType == "Text" ? msg.Text : (msg.FilePath ?? "файл");
        if (preview.Length > 100) preview = preview[..100] + "…";
        ReplyBarText = $"Ответ на: {author}: {preview}";
        IsReplyBarVisible = true;
        FocusMessageRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ReplyToMessage()
    {
        if (SelectedMessage is DialogMessage msg)
            StartReply(msg);
    }

    [RelayCommand]
    private void CancelReply()
    {
        if (_editingMessageId != null)
        {
            _editingMessageId = null;
            MessageText = "";
        }
        ClearReply();
    }

    private void ClearReply()
    {
        _replyToMessageId = null;
        IsReplyBarVisible = false;
    }

    /// <summary>Редактирование: новый шифртекст тем же сессионным ключом (сервер проверяет окно 15 минут).</summary>
    private async Task EditCurrentMessageAsync(string newText)
    {
        if (_currentContactId <= 0 || _editingMessageId == null) return;

        byte[]? sessionKey = _dialogManager.GetSessionKey(_currentContactId);
        if (sessionKey == null)
        {
            _dialogs.ShowError("Сессионный ключ диалога недоступен.", "Ошибка");
            _editingMessageId = null;
            ClearReply();
            return;
        }

        var (ct, nonce, tag) = _crypto.AesGcmEncrypt(sessionKey, Encoding.UTF8.GetBytes(newText));
        var resp = await _network.EditMessageAsync(new EditMessagePayload
        {
            MessageId = _editingMessageId,
            Nonce = Convert.ToBase64String(nonce),
            Ciphertext = Convert.ToBase64String(ct),
            Tag = Convert.ToBase64String(tag)
        });

        if (resp?.Status == "Ok")
        {
            if (_allDialogs.TryGetValue(_currentContactId, out var dialog))
            {
                var msg = dialog.FirstOrDefault(m => m.Id == _editingMessageId);
                if (msg != null)
                {
                    msg.Text = newText;
                    msg.IsEdited = true;
                }
            }
            RefreshCurrentView();
            Log.Information("Message edited messageId={MessageId}", _editingMessageId);
        }
        else
        {
            _dialogs.ShowError($"Не удалось изменить сообщение: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
        }

        _editingMessageId = null;
        ClearReply();
    }

    // ---------- Edit / Delete ----------

    [RelayCommand]
    private void EditMessage()
    {
        if (SelectedMessage is DialogMessage msg)
        {
            // редактирование — только свои текстовые сообщения Direct-чатов
            if (!msg.IsOutgoing || msg.ContentType != "Text" || SelectedChat is ChannelItem)
            {
                _dialogs.ShowInfo("Изменять можно только свои текстовые сообщения в личных чатах.",
                    LocalizationSource.Get("Info"));
                return;
            }
            if (DateTime.Now - msg.Timestamp > TimeSpan.FromMinutes(ProtocolLimits.EditWindowMinutes))
            {
                _dialogs.ShowInfo("Срок редактирования истёк (15 минут).",
                    LocalizationSource.Get("Info"));
                return;
            }

            _editingMessageId = msg.Id;
            _replyToMessageId = null;
            ReplyBarText = "Изменение сообщения";
            IsReplyBarVisible = true;
            MessageText = msg.Text;
            FocusMessageRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private async Task DeleteMessageAsync()
    {
        if (SelectedMessage is DialogMessage msg)
        {
            // свои сообщения, серверный Admin; в каналах — также менеджер канала (владелец/админ)
            bool isChannelManager = GetSelectedChannel()?.IsChannelManager == true;
            if (msg.IsOutgoing || _role == "Admin" || isChannelManager)
            {
                var resp = await _network.DeleteMessageAsync(new DeleteMessagePayload { MessageId = msg.Id });
                if (resp?.Status == "Ok") MarkMessageDeletedLocally(msg.Id);
                else _dialogs.ShowError($"Не удалось удалить: {ChatTexts.MapAdminError(resp?.Status)}", "Ошибка");
            }
            else
            {
                _dialogs.ShowInfo("Удалять можно свои сообщения (в каналах — владельцу и админам).",
                    LocalizationSource.Get("Info"));
            }
        }
    }

    /// <summary>Локальная пометка об удалении (у второй стороны — по событию).</summary>
    private void MarkMessageDeletedLocally(string messageId)
    {
        foreach (var dialog in _allDialogs.Values)
        {
            var msg = dialog.FirstOrDefault(m => m.Id == messageId);
            if (msg != null)
            {
                msg.Text = "Сообщение удалено";
                msg.ContentType = "Text";
            }
        }
        foreach (var dialog in _allChannelMessages.Values)
        {
            var msg = dialog.FirstOrDefault(m => m.Id == messageId);
            if (msg != null)
            {
                msg.Text = "Сообщение удалено";
                msg.ContentType = "Text";
            }
        }
        RefreshCurrentView();
    }

    private void OnMessageDeleted(MessageDeletedPayload payload)
    {
        RunOnUi(() => MarkMessageDeletedLocally(payload.MessageId));
    }

    private void OnMessageEdited(MessageEditedPayload payload)
    {
        RunOnUi(() =>
        {
            foreach (var pair in _allDialogs)
            {
                var msg = pair.Value.FirstOrDefault(m => m.Id == payload.MessageId);
                if (msg == null) continue;

                byte[]? sessionKey = _direct.ResolveIncomingKey(pair.Key, null);
                if (sessionKey == null) return;
                try
                {
                    msg.Text = _direct.DecryptText(sessionKey,
                        payload.Nonce, payload.Ciphertext, payload.Tag);
                    msg.IsEdited = true;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Edited message decrypt failed messageId={MessageId}", payload.MessageId);
                }
            }
            RefreshCurrentView();
        });
    }

    /// <summary>Обновление видимых свойств сообщений (модель без INPC).</summary>
    private void RefreshCurrentView()
    {
        if (CurrentMessages != null)
            CollectionViewSource.GetDefaultView(CurrentMessages).Refresh();
    }

    // ---------- Статусы доставки и входящие сообщения ----------

    private void OnDeliveryStatus(DeliveryStatusPayload status)
    {
        RunOnUi(() =>
        {
            Log.Debug("DeliveryStatus messageId={MessageId} status={Status}", status.MessageId, status.Status);
            var msg = _allDialogs.Values.SelectMany(c => c).FirstOrDefault(m => m.Id == status.MessageId);
            if (msg != null)
            {
                msg.ApplyStatus(status.Status, ChatTexts.MapStatusGlyph(status.Status));
                RefreshCurrentView();
            }
        });
    }

    private void OnIncomingMessage(IncomingMessagePayload msg)
    {
        RunOnUi(() =>
        {
            Log.Information("Message received from userId={SenderId} type={ContentType} size={Size}B messageId={MessageId}",
                msg.SenderId, msg.ContentType, msg.FileSize, msg.MessageId);

            byte[]? sessionKey = _direct.ResolveIncomingKey(msg.SenderId, msg.EncryptedKey);
            if (sessionKey == null) return;

            if (msg.ContentType == "Text" && msg.EncryptedData != null)
            {
                string plainText = _direct.DecryptText(sessionKey,
                    msg.EncryptedData.Nonce, msg.EncryptedData.Ciphertext, msg.EncryptedData.Tag);

                var incoming = new DialogMessage
                {
                    Id = msg.MessageId,
                    SenderId = msg.SenderId,
                    ReceiverId = _clientId,
                    Text = plainText,
                    ContentType = "Text",
                    Status = "✓✓",
                    IsOutgoing = false,
                    Timestamp = DateTime.Now,
                    ReplyToMessageId = msg.ReplyToMessageId
                };
                if (_allDialogs.TryGetValue(msg.SenderId, out var col))
                    ApplyReplyPreview(incoming, col);
                AddMessage(msg.SenderId, incoming);

                // счётчик непрочитанных и Ack: если этот диалог сейчас открыт — сразу помечаем Read
                bool isChatOpen = SelectedChat is not ChannelItem && _currentContactId == msg.SenderId;
                if (!isChatOpen)
                {
                    var contact = _contacts.FirstOrDefault(c => c.Id == msg.SenderId);
                    if (contact != null) contact.UnreadCount++;
                    _ = _network.AckAsync(new AckPayload { MessageId = msg.MessageId, Status = "Delivered" });
                }
                else
                {
                    _ = _network.AckAsync(new AckPayload { MessageId = msg.MessageId, Status = "Read" });
                }
            }
            else if (msg.ContentType == "File")
            {
                var senderId = msg.SenderId;
                var messageId = msg.MessageId;
                var fileMsg = msg;
                var key = sessionKey;

                _ = Task.Run(() =>
                {
                    try
                    {
                        _fileTransfer.HandleIncomingFile(fileMsg, key, path =>
                        {
                            RunOnUi(() =>
                            {
                                AddMessage(senderId, new DialogMessage
                                {
                                    Id = messageId,
                                    SenderId = senderId,
                                    ReceiverId = _clientId,
                                    FilePath = path,
                                    FileSizeText = ChatTexts.FormatFileSize(new FileInfo(path).Length),
                                    ContentType = "File",
                                    Status = "✓✓",
                                    RawStatus = "Delivered",
                                    IsOutgoing = false,
                                    Timestamp = DateTime.Now
                                });
                                bool isChatOpen = SelectedChat is not ChannelItem && _currentContactId == senderId;
                                if (!isChatOpen)
                                {
                                    var contact = _contacts.FirstOrDefault(c => c.Id == senderId);
                                    if (contact != null) contact.UnreadCount++;
                                    _ = _network.AckAsync(new AckPayload { MessageId = messageId, Status = "Delivered" });
                                }
                                else
                                {
                                    _ = _network.AckAsync(new AckPayload { MessageId = messageId, Status = "Read" });
                                }
                            });
                        });
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "File receive error messageId={MessageId}", messageId);
                        RunOnUi(() => _dialogs.ShowError($"Ошибка приёма файла: {ex.Message}", "Ошибка"));
                    }
                });
            }
        });
    }

    private void AddMessage(int contactId, DialogMessage msg)
    {
        if (!_allDialogs.ContainsKey(contactId))
        {
            _allDialogs[contactId] = new ObservableCollection<DialogMessage>();
            if (_contacts.All(c => c.Id != contactId))
            {
                _contacts.Add(new ContactItem { Id = contactId, RawName = $"User {contactId}", IsOnline = true });
                // имя из профиля подставится по результату typed-запроса
                _ = Task.Run(async () =>
                {
                    var info = await _network.GetUserInfoAsync(new GetUserInfoPayload { TargetId = contactId });
                    if (info != null) ApplyUserInfo(info);
                });
            }
        }
        if (_allDialogs[contactId].Any(m => m.Id == msg.Id)) return;
        _allDialogs[contactId].Add(msg);
        if (_currentContactId == contactId)
            CurrentMessages = _allDialogs[contactId];
    }

    // ---------- Отправка ----------

    [RelayCommand]
    private async Task SendTextAsync()
    {
        // режим редактирования: перешифровка текста тем же сессионным ключом
        if (_editingMessageId != null && SelectedChat is not ChannelItem)
        {
            string editText = MessageText.Trim();
            if (string.IsNullOrEmpty(editText)) return;
            await EditCurrentMessageAsync(editText);
            MessageText = "";
            return;
        }

        // режим «Каналы»: сообщение уходит в канал через групповой ключ
        if (SelectedChat is ChannelItem channel)
        {
            string channelText = MessageText.Trim();
            if (string.IsNullOrEmpty(channelText)) return;
            if (channelText.Length > ProtocolLimits.MaxMessageTextLength)
            {
                _dialogs.ShowInfo(LocalizationSource.Get("MessageTooLong"),
                    LocalizationSource.Get("Info"));
                return;
            }
            await SendChannelMessageTextAsync(channel.Id, channelText);
            MessageText = "";
            return;
        }

        if (_currentContactId <= 0)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectRecipient"), LocalizationSource.Get("Info"));
            return;
        }
        // NFC-нормализация до шифрования
        string text = TextNormalizer.NormalizeToNfc(MessageText.Trim());
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > ProtocolLimits.MaxMessageTextLength)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("MessageTooLong"),
                LocalizationSource.Get("Info"));
            return;
        }

        try
        {
            var msgId = Guid.NewGuid().ToString();
            var payload = await _direct.ComposeTextAsync(_currentContactId, text, _replyToMessageId, msgId);
            if (payload == null)
            {
                _dialogs.ShowError("Не удалось получить открытый ключ собеседника.", "Ошибка");
                return;
            }

            var outgoing = new DialogMessage
            {
                Id = msgId,
                SenderId = _clientId,
                ReceiverId = _currentContactId,
                Text = text,
                ContentType = "Text",
                Status = "◷",
                RawStatus = "Sending",
                IsOutgoing = true,
                Timestamp = DateTime.Now,
                ReplyToMessageId = _replyToMessageId
            };
            if (_allDialogs.TryGetValue(_currentContactId, out var replyCol))
                ApplyReplyPreview(outgoing, replyCol);
            AddMessage(_currentContactId, outgoing);

            await _network.SendMessageAsync(payload);

            Log.Information("Message sent to userId={ReceiverId} length={Length} messageId={MessageId}",
                _currentContactId, text.Length, msgId);

            MessageText = "";
            ClearReply();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to send message contactId={ContactId}", _currentContactId);
            _dialogs.ShowError($"Не удалось отправить сообщение: {ex.Message}", "Ошибка");
        }
    }

    [RelayCommand]
    private async Task AttachFileAsync()
    {
        // режим «Каналы»: файл шифруется MessageKey из ratchet и уходит в канал
        if (SelectedChat is ChannelItem)
        {
            await SendChannelFileAsync();
            return;
        }

        if (_currentContactId <= 0)
        {
            _dialogs.ShowInfo(LocalizationSource.Get("SelectRecipient"), LocalizationSource.Get("Info"));
            return;
        }
        try
        {
            string? path = _dialogs.PickFile("Выберите файл", "Все файлы|*.*");
            if (path == null) return;

            var file = new FileInfo(path);
            if (file.Length > ProtocolLimits.MaxFileBytes)
            {
                _dialogs.ShowError($"Файл больше {ProtocolLimits.MaxFileBytes / (1024 * 1024)} МБ.", "Ошибка");
                return;
            }

            var prepared = await _direct.PrepareFileAsync(_currentContactId);
            if (prepared == null)
            {
                _dialogs.ShowError("Таймаут получения открытого ключа.", "Ошибка");
                return;
            }

            string msgId = Guid.NewGuid().ToString();
            AddMessage(_currentContactId, new DialogMessage
            {
                Id = msgId,
                SenderId = _clientId,
                ReceiverId = _currentContactId,
                FilePath = Path.GetFileName(path),
                FileSizeText = ChatTexts.FormatFileSize(file.Length),
                ContentType = "File",
                Status = "◷",
                RawStatus = "Sending",
                IsOutgoing = true,
                Timestamp = DateTime.Now
            });

            await _fileTransfer.SendFileAsync(
                _currentContactId, path, prepared.Value.SessionKey,
                prepared.Value.EncryptedKey, prepared.Value.EncryptedKeySelf, msgId);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to send file contactId={ContactId}", _currentContactId);
            _dialogs.ShowError($"Не удалось отправить файл: {ex.Message}", "Ошибка");
        }
    }

}
