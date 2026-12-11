using System;
using System.Linq;
using System.Threading;
using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="MessageRepository"/>: сохранение (idempotent по MessageId),
/// статусы (только получатель), edit/delete, курсорная пагинация Direct и каналов,
/// pending-сообщения, изоляция диалогов.
/// </summary>
public class MessageRepositoryTests : DatabaseTestBase
{
    private void SaveTextMessage(string messageId, int senderId, int receiverId, string status = "Sent") =>
        Messages.SaveMessage(messageId, senderId, receiverId,
            encryptedKey: "encKeyBase64", nonce: "nonceBase64", ciphertext: "ctBase64", tag: "tagBase64",
            contentType: "Text", fileName: null, fileSize: 0, fileTransferId: null, status: status);

    [Fact]
    public void GetMessageInfo_ReturnsRoutingMetadata()
    {
        int alice = RegisterTestUser("msgmeta@test.local");
        int bob = RegisterTestUser("msgmeta2@test.local");
        SaveTextMessage("m-meta-1", alice, bob);

        var info = Messages.GetMessageInfo("m-meta-1");

        Assert.NotNull(info);
        Assert.Equal(alice, info!.Value.senderId);
        Assert.Equal(bob, info.Value.receiverId);
        Assert.Null(info.Value.channelId);
        Assert.False(string.IsNullOrEmpty(info.Value.timestamp));
    }

    [Fact]
    public void GetMessageInfo_UnknownMessage_ReturnsNull() =>
        Assert.Null(Messages.GetMessageInfo("no-such-message"));

    [Fact]
    public void UpdateMessageStatus_ChangesStatus()
    {
        int alice = RegisterTestUser("msgstatus@test.local");
        int bob = RegisterTestUser("msgstatus2@test.local");
        SaveTextMessage("m-status-1", alice, bob);

        Messages.UpdateMessageStatus("m-status-1", "Delivered", receiverId: bob);

        var history = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        // Single, а не Assert.All по Where: пустая выборка не должна проходить «вакуумно»
        Assert.Equal("Delivered", history.messages.Single(m => m.MessageId == "m-status-1").Status);
    }

    [Fact]
    public void UpdateMessageStatus_WrongReceiver_DoesNotChange()
    {
        int alice = RegisterTestUser("ackguard@test.local");
        int bob = RegisterTestUser("ackguard2@test.local");
        int mallory = RegisterTestUser("ackguard3@test.local");
        SaveTextMessage("m-ackguard-1", alice, bob);

        // чужой Ack не может пометить сообщение Delivered (IDOR-защита)
        Messages.UpdateMessageStatus("m-ackguard-1", "Delivered", receiverId: mallory);

        var history = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        Assert.Equal("Sent", history.messages.Single(m => m.MessageId == "m-ackguard-1").Status);
    }

    [Fact]
    public void UpdateMessageStatus_ReadCannotRegressToDelivered()
    {
        int alice = RegisterTestUser("noregress@test.local");
        int bob = RegisterTestUser("noregress2@test.local");
        SaveTextMessage("m-noregress-1", alice, bob);

        Messages.UpdateMessageStatus("m-noregress-1", "Read", receiverId: bob);
        Messages.UpdateMessageStatus("m-noregress-1", "Delivered", receiverId: bob);

        var history = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        Assert.Equal("Read", history.messages.Single(m => m.MessageId == "m-noregress-1").Status);
    }

    [Fact]
    public void SaveMessage_DuplicateId_DoesNotOverwrite()
    {
        int alice = RegisterTestUser("dupmsg@test.local");
        int bob = RegisterTestUser("dupmsg2@test.local");
        SaveTextMessage("m-dup-1", alice, bob, status: "Delivered");

        // повторный Send с тем же MessageId (или подделка) не затирает существующее сообщение
        SaveTextMessage("m-dup-1", alice, bob, status: "Sent");

        var history = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        var message = history.messages.Single(m => m.MessageId == "m-dup-1");
        Assert.Equal("Delivered", message.Status);
    }

    [Fact]
    public void UpdateMessageContent_MarksMessageEdited()
    {
        int alice = RegisterTestUser("msgedit@test.local");
        int bob = RegisterTestUser("msgedit2@test.local");
        SaveTextMessage("m-edit-1", alice, bob);

        Messages.UpdateMessageContent("m-edit-1", "newNonce", "newCiphertext", "newTag");

        var (messages, _) = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        var edited = messages.Single(m => m.MessageId == "m-edit-1");
        Assert.True(edited.IsEdited);
        Assert.Equal("newCiphertext", edited.Ciphertext);
        Assert.Equal("newNonce", edited.Nonce);
        Assert.Equal("newTag", edited.Tag);
    }

    [Fact]
    public void SoftDeleteMessage_MarksDeletedButKeepsRow()
    {
        int alice = RegisterTestUser("msgdel@test.local");
        int bob = RegisterTestUser("msgdel2@test.local");
        SaveTextMessage("m-del-1", alice, bob);

        Messages.SoftDeleteMessage("m-del-1");

        var (messages, _) = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        var deleted = messages.Single(m => m.MessageId == "m-del-1");
        Assert.True(deleted.IsDeleted);
        Assert.NotNull(Messages.GetMessageInfo("m-del-1")); // строка сохранена (soft-delete)
    }

    [Fact]
    public void GetHistoryPage_ReturnsMessagesInChronologicalOrder()
    {
        int alice = RegisterTestUser("hist@test.local");
        int bob = RegisterTestUser("hist2@test.local");

        for (int i = 1; i <= 5; i++)
        {
            SaveTextMessage($"m-hist-{i}", alice, bob);
            Thread.Sleep(5); // гарантированно различные Timestamp для порядка
        }

        var (messages, hasMore) = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);

        Assert.False(hasMore);
        Assert.Equal(5, messages.Count);
        Assert.Equal(new[] { "m-hist-1", "m-hist-2", "m-hist-3", "m-hist-4", "m-hist-5" },
            messages.Select(m => m.MessageId).ToArray());
    }

    [Fact]
    public void GetHistoryPage_PagingWithBeforeCursorAndHasMore()
    {
        int alice = RegisterTestUser("page@test.local");
        int bob = RegisterTestUser("page2@test.local");

        for (int i = 1; i <= 5; i++)
        {
            SaveTextMessage($"m-page-{i}", alice, bob);
            Thread.Sleep(5);
        }

        var (firstPage, hasMore1) = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 3);
        Assert.True(hasMore1);
        Assert.Equal(3, firstPage.Count);
        Assert.Equal(new[] { "m-page-3", "m-page-4", "m-page-5" }, firstPage.Select(m => m.MessageId).ToArray());

        var (secondPage, hasMore2) = Messages.GetHistoryPage(alice, bob, firstPage[0].Timestamp, limit: 3);
        Assert.False(hasMore2);
        Assert.Equal(new[] { "m-page-1", "m-page-2" }, secondPage.Select(m => m.MessageId).ToArray());
    }

    [Fact]
    public void GetHistoryPage_DoesNotLeakOtherDialogs()
    {
        int alice = RegisterTestUser("leak@test.local");
        int bob = RegisterTestUser("leak2@test.local");
        int carol = RegisterTestUser("leak3@test.local");

        SaveTextMessage("m-leak-ab", alice, bob);
        SaveTextMessage("m-leak-ac", alice, carol);

        var (messages, _) = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        Assert.Equal(["m-leak-ab"], messages.Select(m => m.MessageId).ToArray());
    }

    [Fact]
    public void GetPendingMessages_ReturnsOnlyUnacknowledgedSentMessages()
    {
        int alice = RegisterTestUser("pending@test.local");
        int bob = RegisterTestUser("pending2@test.local");

        SaveTextMessage("m-pending-1", alice, bob, status: "Sent");
        SaveTextMessage("m-pending-2", alice, bob, status: "Delivered"); // уже доставлено — не должно попасть
        SaveTextMessage("m-pending-3", bob, alice, status: "Sent");      // чужое для bob — не должно попасть

        var pending = Messages.GetPendingMessages(bob);

        Assert.Equal(["m-pending-1"], pending.Select(m => m.MessageId).ToArray());
        Assert.Equal(alice, pending[0].SenderId);
    }

    // ---------- Канальные сообщения ----------

    [Fact]
    public void ChannelMessages_HistoryPagingAndIsolation()
    {
        int owner = RegisterTestUser("chmsg-owner@test.local");
        int member = RegisterTestUser("chmsg-member@test.local");
        string channelId = Channels.CreateChannel("Канал сообщений", owner, "Group")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        for (int i = 1; i <= 3; i++)
        {
            Messages.SaveChannelMessage($"cm-{i}", channelId, senderId: member,
                nonce: "n", ciphertext: $"c{i}", tag: "t",
                contentType: "Text", fileName: null, fileSize: 0, fileTransferId: null,
                chainIteration: i - 1);
            Thread.Sleep(5);
        }

        var (messages, hasMore) = Messages.GetChannelHistoryPage(channelId, beforeTimestamp: null, limit: 50);
        Assert.False(hasMore);
        Assert.Equal(3, messages.Count);
        Assert.All(messages, m => Assert.Equal(member, m.SenderId));
        Assert.Equal([2L, 1L, 0L], messages.Select(m => m.ChainIteration).ToArray());

        // постранично
        var (page, hasMore2) = Messages.GetChannelHistoryPage(channelId, beforeTimestamp: null, limit: 2);
        Assert.True(hasMore2);
        Assert.Equal(2, page.Count);

        // сообщения канала не попадают в Direct-историю
        var (direct, _) = Messages.GetHistoryPage(owner, member, beforeTimestamp: null, limit: 50);
        Assert.Empty(direct);
    }

    [Fact]
    public void ChannelMessages_PreservesReplyToAndSoftDelete()
    {
        int owner = RegisterTestUser("chrep-owner@test.local");
        string channelId = Channels.CreateChannel("Канал ответов", owner, "Channel")!;

        Messages.SaveChannelMessage("cm-orig", channelId, owner, "n", "c1", "t",
            "Text", null, 0, null, chainIteration: 0);
        Thread.Sleep(5);
        Messages.SaveChannelMessage("cm-reply", channelId, owner, "n", "c2", "t",
            "Text", null, 0, null, chainIteration: 1, replyToMessageId: "cm-orig");
        Messages.SoftDeleteMessage("cm-orig");

        var (messages, _) = Messages.GetChannelHistoryPage(channelId, beforeTimestamp: null, limit: 50);
        var orig = messages.Single(m => m.MessageId == "cm-orig");
        var reply = messages.Single(m => m.MessageId == "cm-reply");

        Assert.True(orig.IsDeleted);
        Assert.Equal("cm-orig", reply.ReplyToMessageId);
    }
}
