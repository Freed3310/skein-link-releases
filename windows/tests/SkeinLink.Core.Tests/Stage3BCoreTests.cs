using SkeinLink.Core.Personal;
using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage3BCoreTests
{
    [Fact]
    public void FullThreadListSurvivesRefreshFailureAndMatchesFormattedNumber()
    {
        var store = new PersonalDataStore();
        var rows = Enumerable.Range(0, 1001).Select(i =>
            new SmsConversation(i.ToString(), "+7 (999) 123-45-67", "Test", "", 100, 0)).ToArray();
        store.BeginLoadingThreads("a");
        store.ApplyThreads("a", rows, null);
        store.MessageSearchText = "999123";
        Assert.Equal(1001, store.FilteredThreads().Count);
        store.BeginLoadingThreads("b");
        store.ApplyThreads("b", [], "timeout");
        Assert.Equal(1001, store.FilteredThreads().Count);
        store.BeginLoadingThreads("c");
        store.ApplyThreads("c", [], null);
        Assert.Empty(store.FilteredThreads());
    }

    [Fact]
    public void AllPersonalDataMessagesRoundTripAndOmitDefaults()
    {
        byte[] thumb = [0xFF, 0xD8, 0xFF, 0xE0];
        var contact = new ContactInfo("c1", "Alice", [new ContactPhone("mobile", "+79991234567")], thumb);
        var smsConv = new SmsConversation("t1", "+79991234567", "Alice", "Hi", 1_700_000_001_000, 2, thumb);
        var smsItem = new SmsItem("mms:9", "Look", 1_700_000_002_000, true, thumb, "image/jpeg", "pic.jpg");

        Message[] messages =
        [
            new Message.ContactListRequest("r1"),
            new Message.ContactListRequest("r2", "Al"),
            new Message.ContactList("r1", []),
            new Message.ContactList("r2", [contact], null),
            new Message.ContactList("r3", [], "permission_required"),
            new Message.ContactSave("r4", "", "Bob", [new ContactPhone("work", "+15550001")]),
            new Message.ContactSave("r5", "c1", "Alice B", [new ContactPhone("mobile", "+79991234567")]),
            new Message.ContactSaveResult("r4", "c2", true, contact, null),
            new Message.ContactDelete("r6", "c2"),
            new Message.ContactDeleteResult("r6", "c2", false, "entry_not_found"),
            new Message.SmsThreadsRequest("r7"),
            new Message.SmsThreads("r7", [smsConv], null),
            new Message.SmsThreadRequest("r8", "t1", "+79991234567"),
            new Message.SmsThread("r8", "t1", "+79991234567", "Alice", [smsItem], null),
            new Message.SendSms("r9", "+79991234567", "Hello"),
            new Message.SendMms("r10", "+79991234567", "Photo", "tok-1", "a.jpg", "image/jpeg", 42, 57997),
            new Message.SendSmsResult("r9", true, null),
            new Message.SmsChanged(1_700_000_003_000),
            new Message.SmsDelete("r11", "thread:t1"),
            new Message.SmsDeleteResult("r11", "thread:t1", false, "default_sms_app_required"),
            new Message.CallState("idle"),
            new Message.CallState("active", "+79991234567", "Alice", 1_700_000_004_000, true),
            new Message.CallAction("r12", "mute"),
            new Message.PlaceCall("r13", "+79991234567"),
            new Message.CallActionResult("r12", true, null),
        ];

        foreach (var m in messages)
        {
            var encoded = MessageCodec.Encode(m);
            var decoded = MessageCodec.Decode(encoded);
            Assert.Equal(m, decoded);
            Assert.Equal(encoded, MessageCodec.Encode(decoded));
        }

        var minReq = Cbor.Decode(MessageCodec.Encode(new Message.ContactListRequest("r1"))).Field("message")!.AsArray()![1];
        Assert.Null(minReq.Field("query"));

        var minList = Cbor.Decode(MessageCodec.Encode(new Message.ContactList("r1", []))).Field("message")!.AsArray()![1];
        Assert.Null(minList.Field("contacts"));
        Assert.Null(minList.Field("error"));

        var minCall = Cbor.Decode(MessageCodec.Encode(new Message.CallState("idle"))).Field("message")!.AsArray()![1];
        Assert.Null(minCall.Field("phoneNumber"));
        Assert.Null(minCall.Field("displayName"));
        Assert.Null(minCall.Field("startedAt"));
        Assert.Null(minCall.Field("isDoNotDisturbActive"));
    }

    [Fact]
    public void PhoneNumberFormattingMatchesSharedIdentityRules()
    {
        Assert.Equal("9991234567", PhoneNumberFormatting.PhoneIdentity("+7 (999) 123-45-67"));
        Assert.Equal("9991234567", PhoneNumberFormatting.PhoneIdentity("89991234567"));
        Assert.False(PhoneNumberFormatting.HasNumber(""));
        Assert.False(PhoneNumberFormatting.HasNumber("+"));
        Assert.True(PhoneNumberFormatting.HasNumber("+7999"));
        Assert.True(PhoneNumberFormatting.HasNumber("*100#"));
        Assert.Equal("+7 999 123-45-67", PhoneNumberFormatting.FormatForDisplay("+79991234567"));
        Assert.Equal("*123#", PhoneNumberFormatting.FormatForDisplay("*123#"));
        Assert.Equal("Private number", PhoneNumberFormatting.FormatForDisplay("Private number"));
        Assert.Equal("+7", PhoneNumberFormatting.NormalizeInput("++7"));
    }

    [Fact]
    public void PersonalDataStoreTracksReadMarksBaselineAndUnreadCount()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"slw_marks_{Guid.NewGuid():N}.json");
        try
        {
            var store = new PersonalDataStore(tempFile);
            var t1 = new SmsConversation("1", "+79991112233", "Anna", "Old", 1000, 3);
            var t2 = new SmsConversation("2", "+79994445566", "Bob", "Newer", 2000, 0);

            store.BeginLoadingThreads("req-1");
            store.ApplyThreads("req-1", [t1, t2], null);
            Assert.Equal(0, store.UnreadThreadCount);

            var store2 = new PersonalDataStore(tempFile);
            store2.BeginLoadingThreads("req-2");
            store2.ApplyThreads("req-2", [t1 with { Timestamp = 1500 }, t2], null);
            Assert.Equal(1, store2.UnreadThreadCount);
            Assert.True(store2.IsUnread(t1 with { Timestamp = 1500 }));
            Assert.False(store2.IsUnread(t2));

            store2.MarkAllRead();
            Assert.Equal(0, store2.UnreadThreadCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void PersonalDataStoreHandlesNewThreadOptimisticSendStaleContactsAndDeletes()
    {
        var store = new PersonalDataStore();

        store.BeginLoadingContacts("c-old");
        store.BeginLoadingContacts("c-new");
        store.ApplyContacts("c-old", [new ContactInfo("stale", "Stale", [])], null);
        Assert.Empty(store.Contacts);
        store.ApplyContacts("c-new", [new ContactInfo("fresh", "Fresh", [new ContactPhone("mobile", "+79990001122")])], null);
        Assert.Single(store.Contacts);
        Assert.Equal("fresh", store.Contacts[0].ContactId);

        var placeholder = store.BeginNewThread("+7 999 000-11-22");
        Assert.Equal("address:+7 999 000-11-22", store.SelectedThreadId);
        Assert.Equal("", placeholder.ThreadId);

        store.Draft = "Hi there";
        store.BeginSending("send-1", "+7 999 000-11-22", "Hi there");
        store.ApplySendResult("send-1", true, null);
        Assert.Equal("", store.Draft);
        Assert.Single(store.Messages);
        Assert.Equal("local:send-1", store.Messages[0].MessageId);

        store.BeginLoadingThreads("th-1");
        store.ApplyThreads("th-1", [new SmsConversation("10", "+79998887766", "Other", "Yo", 100, 0)], null);
        Assert.Equal(2, store.Threads.Count);

        store.BeginLoadingThreads("th-2");
        store.ApplyThreads("th-2", [new SmsConversation("11", "89990001122", "Fresh", "Hi there", 200, 0)], null);
        Assert.Single(store.Threads);
        Assert.Equal("11", store.SelectedThreadId);

        store.ApplySmsDelete("thread:11", true, null);
        Assert.Empty(store.Threads);
        Assert.Null(store.SelectedThreadId);
    }

    [Theory]
    [InlineData("+79991234567", "+7 999 123-45-67")]
    [InlineData("+7999", "+7 999")]
    [InlineData("*100#", "*100#")]
    [InlineData("+", "+")]
    public void CallInputPreservesDialableNumber(string input, string expected)
    {
        var formatted = PhoneNumberFormatting.FormatInput(input);
        Assert.Equal(expected, formatted);
        Assert.Equal(PhoneNumberFormatting.DialableNumber(input), PhoneNumberFormatting.DialableNumber(formatted));
    }

    [Fact]
    public void ServiceCodeReplacesAutomaticPrefix()
    {
        Assert.Equal("*100#", PhoneNumberFormatting.FormatInput("+*100#"));
        Assert.Equal("#31#", PhoneNumberFormatting.FormatInput("+#31#"));
    }

    [Fact]
    public void DisconnectStopsHistoryLoadingAndRejectsLateReply()
    {
        var store = new PersonalDataStore();
        store.CallConnectionChanged(true);
        store.BeginNewThread("123");
        store.BeginLoadingThread("r");
        Assert.True(store.IsLoadingThread);
        store.CallConnectionChanged(false);
        Assert.False(store.IsLoadingThread);
        store.ApplyThread("r", "", "123", "A", [new SmsItem("1", "late", 1, false)], null);
        Assert.Empty(store.Messages);
        Assert.Equal("Device is disconnected", store.Error);
    }

    [Fact]
    public void LateRepliesDoNotReplaceNewerData()
    {
        var store = new PersonalDataStore();
        store.BeginLoadingContacts("old");
        store.BeginLoadingContacts("new");
        store.ApplyContacts("new", [new ContactInfo("new", "New", [])], null);
        store.ApplyContacts("old", [], null);
        Assert.Equal("new", Assert.Single(store.Contacts).ContactId);
        store.BeginLoadingThreads("old");
        store.BeginLoadingThreads("new");
        store.ApplyThreads("new", [new SmsConversation("a", "123", "A", "", 0, 0)], null);
        store.ApplyThreads("old", [], null);
        Assert.Equal("a", store.SelectedThread?.ThreadId);
        store.BeginLoadingThread("old");
        store.BeginLoadingThread("new");
        store.ApplyThread("new", "a", "123", "A", [new SmsItem("1", "hi", 1, false)], null);
        store.ApplyThread("old", "a", "123", "A", [], null);
        Assert.Equal("hi", Assert.Single(store.Messages).Body);
    }

    [Fact]
    public void DraftAndAcknowledgementStayWithRecipient()
    {
        var store = new PersonalDataStore();
        var a = new SmsConversation("a", "123", "A", "", 0, 0);
        var b = new SmsConversation("b", "456", "B", "", 0, 0);
        store.BeginLoadingThreads("list");
        store.ApplyThreads("list", [a, b], null);
        store.Draft = "first";
        store.BeginSending("r", "123", "first");
        store.SelectedThreadId = "b";
        Assert.Empty(store.Draft);
        store.Draft = "second";
        store.ApplySendResult("r", true, null);
        Assert.Empty(store.Messages);
        Assert.Equal("second", store.Draft);
        store.SelectedThreadId = "a";
        Assert.Empty(store.Draft);
        store.SelectedThreadId = "b";
        store.BeginSending("s", "456", "second");
        store.Draft = "third";
        store.ApplySendResult("s", true, null);
        Assert.Equal("third", store.Draft);
        store.BeginLoadingThreads("refresh");
        store.ApplyThreads("refresh", [a], null);
        Assert.Equal("a", store.SelectedThread?.ThreadId);
        Assert.Empty(store.Messages);
    }

    [Fact]
    public void PersonalDataStoreGuardsCallStateAndCallWaiting()
    {
        var store = new PersonalDataStore();

        Assert.False(store.ApplyCall("ringing", "+79991112233", "Anna", 0, false));
        Assert.Equal("idle", store.Call.State);

        store.CallConnectionChanged(true);
        Assert.True(store.ApplyCall("ringing", "+79991112233", "Anna", 0, false));
        Assert.Equal("ringing", store.Call.State);

        Assert.False(store.ApplyCall("ringing", "+79995556677", "Bob", 0, false));
        Assert.Equal("+79991112233", store.Call.PhoneNumber);

        Assert.True(store.ApplyCall("active", "+79991112233", "Anna", 1_700_000_000_000, true));
        Assert.Equal("active", store.Call.State);
        Assert.True(store.Call.IsDoNotDisturbActive);

        Assert.True(store.CallConnectionChanged(false));
        Assert.Equal("idle", store.Call.State);
    }

    [Fact]
    public void InvalidCallStateNormalizesToIdleAndStaleActiveAfterIdleIsRejected()
    {
        var store = new SkeinLink.Core.Personal.PersonalDataStore();
        store.CallConnectionChanged(true);

        Assert.True(store.ApplyCall("active", "+79990000001", "Test", 5000L, false));
        Assert.Equal("active", store.Call.State);

        Assert.True(store.ApplyCall("ended", "+79990000001", "Test", 5000L, false));
        Assert.Equal("idle", store.Call.State);

        Assert.False(store.ApplyCall("active", "+79990000001", "Test", 5000L, false));
        Assert.Equal("idle", store.Call.State);

        Assert.True(store.ApplyCall("active", "+79990000001", "Test", 9999L, false));
        Assert.Equal("active", store.Call.State);
    }
}