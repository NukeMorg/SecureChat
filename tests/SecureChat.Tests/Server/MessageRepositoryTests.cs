using Xunit;

namespace SecureChat.Tests;

/// <summary>
/// Тесты <see cref="MessageRepository"/>: метаданные, статусы (IDOR-защита и запрет регресса),
/// идемпотентность, edit/delete, курсорная пагинация и канальные сообщения.
/// </summary>
public class MessageRepositoryTests : DatabaseTestBase
{
    private void SaveTextMessage(string messageId, int senderId, int receiverId, string status = "Sent") =>
        Messages.SaveMessage(messageId, senderId, receiverId,
            encryptedKey: "encKeyBase64", nonce: "nonceBase64", ciphertext: "ctBase64", tag: "tagBase64",
            contentType: "Text", fileName: null, fileSize: 0, fileTransferId: null, status: status);

    [Fact]
    public void GetMessageInfo_And_DuplicateId_PreserveFirstWrite()
    {
        int alice = RegisterTestUser("msg1@test.local");
        int bob = RegisterTestUser("msg2@test.local");
        SaveTextMessage("m-1", alice, bob, status: "Delivered");
        SaveTextMessage("m-1", alice, bob, status: "Sent");

        var info = Messages.GetMessageInfo("m-1");
        Assert.NotNull(info);
        Assert.Equal(alice, info!.Value.senderId);
        Assert.Equal(bob, info.Value.receiverId);
        Assert.Null(info.Value.channelId);
        Assert.Null(Messages.GetMessageInfo("no-such-message"));

        var history = Messages.GetHistoryPage(alice, bob, beforeTimestamp: null, limit: 50);
        Assert.Equal("Delivered", history.messages.Single(m => m.MessageId == "m-1").Status);
    }

    [Fact]
    public void UpdateMessageStatus_EnforcesReceiverOwnership_AndNoRegression()
    {
        int alice = RegisterTestUser("ack1@test.local");
        int bob = RegisterTestUser("ack2@test.local");
        int mallory = RegisterTestUser("ack3@test.local");
        SaveTextMessage("m-status", alice, bob);

        Messages.UpdateMessageStatus("m-status", "Delivered", receiverId: mallory);
        Assert.Equal("Sent", Messages.GetHistoryPage(alice, bob, null, 50).messages.Single().Status);

        Messages.UpdateMessageStatus("m-status", "Read", receiverId: bob);
        Messages.UpdateMessageStatus("m-status", "Delivered", receiverId: bob);
        Assert.Equal("Read", Messages.GetHistoryPage(alice, bob, null, 50).messages.Single().Status);
    }

    [Fact]
    public void EditAndSoftDelete_UpdateMessageFlags()
    {
        int alice = RegisterTestUser("ed1@test.local");
        int bob = RegisterTestUser("ed2@test.local");
        SaveTextMessage("m-edit", alice, bob);

        Messages.UpdateMessageContent("m-edit", "newNonce", "newCiphertext", "newTag");
        Messages.SoftDeleteMessage("m-edit");

        var item = Messages.GetHistoryPage(alice, bob, null, 50).messages.Single();
        Assert.True(item.IsEdited);
        Assert.True(item.IsDeleted);
        Assert.Equal("newCiphertext", item.Ciphertext);
        Assert.NotNull(Messages.GetMessageInfo("m-edit"));
    }

    [Fact]
    public void GetHistoryPage_PaginatesChronologically_AndIsolatesDialogs()
    {
        int alice = RegisterTestUser("pg1@test.local");
        int bob = RegisterTestUser("pg2@test.local");
        int carol = RegisterTestUser("pg3@test.local");

        for (int i = 1; i <= 5; i++)
        {
            SaveTextMessage($"m-page-{i}", alice, bob);
            Thread.Sleep(5);
        }
        SaveTextMessage("m-other", alice, carol);

        var (firstPage, hasMore1) = Messages.GetHistoryPage(alice, bob, null, limit: 3);
        Assert.True(hasMore1);
        Assert.Equal(["m-page-3", "m-page-4", "m-page-5"], firstPage.Select(m => m.MessageId).ToArray());

        var (secondPage, hasMore2) = Messages.GetHistoryPage(alice, bob, firstPage[0].Timestamp, limit: 3);
        Assert.False(hasMore2);
        Assert.Equal(["m-page-1", "m-page-2"], secondPage.Select(m => m.MessageId).ToArray());
    }

    [Fact]
    public void GetPendingMessages_ReturnsOnlyUnacknowledgedSentMessagesForRecipient()
    {
        int alice = RegisterTestUser("pend1@test.local");
        int bob = RegisterTestUser("pend2@test.local");

        SaveTextMessage("m-p1", alice, bob, status: "Sent");
        SaveTextMessage("m-p2", alice, bob, status: "Delivered");
        SaveTextMessage("m-p3", bob, alice, status: "Sent");

        var pending = Messages.GetPendingMessages(bob);
        Assert.Equal(["m-p1"], pending.Select(m => m.MessageId).ToArray());
    }

    [Fact]
    public void ChannelMessages_PagingIsolationReplyToAndSoftDelete()
    {
        int owner = RegisterTestUser("chm1@test.local");
        int member = RegisterTestUser("chm2@test.local");
        string channelId = Channels.CreateChannel("Канал сообщений", owner, "Group")!;
        Channels.AddChannelMemberToChannel(channelId, member);

        Messages.SaveChannelMessage("cm-1", channelId, member, "n", "c1", "t", "Text", null, 0, null, chainIteration: 0);
        Thread.Sleep(5);
        Messages.SaveChannelMessage("cm-2", channelId, member, "n", "c2", "t", "Text", null, 0, null, chainIteration: 1, replyToMessageId: "cm-1");
        Messages.SoftDeleteMessage("cm-1");

        var (messages, hasMore) = Messages.GetChannelHistoryPage(channelId, null, limit: 50);
        Assert.False(hasMore);
        Assert.True(messages.Single(m => m.MessageId == "cm-1").IsDeleted);
        Assert.Equal("cm-1", messages.Single(m => m.MessageId == "cm-2").ReplyToMessageId);
        Assert.Empty(Messages.GetHistoryPage(owner, member, null, 50).messages);
    }
}
