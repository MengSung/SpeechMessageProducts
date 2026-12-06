/*
檔案整體說明
目的與定位：測試好牧人 G3-3 從原 LINE 會友卡片到原名額的單次狀態決定。
主要功能與流程：用真正 Core 邀請流程與合成持久交易，將 Flex 兩個按鈕轉成簽章後事件，
測正確身分、跨教會／Channel／邀請、重送、未知及惡形輸入，斷言沒有額外寫入或 Reply。
使用邊界與維護：JsonDocument 由個案 Dispose，替身只保存短期純值及結果，沒有 SDK、憑證、外連
或並行工作。信任 WebhookEnvelope 的上游渠道驗簽，這裡使用合成路由格式，手機和 D365 另驗。
*/
using System.Text.Json;
using Line.Messaging;
using LineMessagingProcessor.AspNetCore.Webhooks;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>保護原卡片有限動作、事件權威回讀及不重送的對話邊界。</summary>
public sealed class ServicePostbackTests
{
    private const string Channel = "1234";
    private const string Subject = "U0123456789abcdef0123456789abcdef";

    /// <summary>兩個會友按鈕只回原邀請與動作，追蹤及畫面沒有順位或其他會友。</summary>
    [Fact]
    public void Service_RankNeverShownToVolunteer()
    {
        var rig = new Rig();
        var flex = ServiceInviteFlexBuilder.Build(rig.Invitation);
        var bubble = Assert.IsType<BubbleContainer>(flex.Contents);
        var buttons = Assert.IsType<BoxComponent>(bubble.Footer).Contents;
        Assert.Collection(buttons,
            button => AssertAction(button, "接受", $"gs2-svc=accept:{rig.Invitation.Id:D}"),
            button => AssertAction(button, "婉拒", $"gs2-svc=decline:{rig.Invitation.Id:D}"));
        Assert.DoesNotContain("順位", flex.AltText, StringComparison.Ordinal);
        Assert.DoesNotContain("順位", Assert.IsType<TextComponent>(
            Assert.IsType<BoxComponent>(bubble.Body).Contents[0]).Text, StringComparison.Ordinal);
    }

    /// <summary>原卡接受或婉拒皆走真實 Core；重送沿同一事件且沒有第二次寫入或回覆。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Service_OriginalCardAndRedeliveryUsesOneIntent(bool accept)
    {
        var button = accept ? "accept" : "decline";
        var status = accept ? ServiceSlotStatus.Accepted : ServiceSlotStatus.AwaitingReply;
        var reply = accept ? "已接受服事邀請。" : "已婉拒服事邀請。";
        var rig = new Rig();
        var original = Event($"gs2-svc={button}:{rig.Invitation.Id:D}", "evt-original");
        Assert.True(rig.Handler.CanHandle(original));
        await rig.Handler.HandleAsync(original, default);
        await rig.Handler.HandleAsync(Event($"gs2-svc={button}:{rig.Invitation.Id:D}", "evt-original", redelivery: true), default);

        Assert.Equal(status, rig.Slot.Status);
        Assert.Equal(1, rig.Mutations);
        var notice = Assert.Single(rig.Replies);
        Assert.Equal(reply, notice.Reply);
        Assert.Equal("evt-original", notice.EventId);
        Assert.Equal(2, rig.Requests.Count);
        Assert.Equal(rig.Requests[0], rig.Requests[1]);
        Assert.Equal(rig.Requests[0].OperationId, rig.Receipt?.Command.EventId);
    }

    /// <summary>拒絕 F9、字尾注入、非人聊天室、錯型別按鈕及重複資料，不觸及權威。</summary>
    [Theory]
    [InlineData("f9")]
    [InlineData("extra")]
    [InlineData("group")]
    [InlineData("duplicate")]
    [InlineData("wrong-type")]
    public async Task MalformedOrUnrelatedActionDoesNotReadAuthority(string fault)
    {
        var rig = new Rig();
        var data = $"gs2-svc=accept:{rig.Invitation.Id:D}";
        var envelope = fault switch
        {
            "f9" => Event("ap=accept", "evt-f9"),
            "extra" => Event(data + "&rank=1", "evt-extra"),
            "group" => Event(data, "evt-group", sourceType: "group"),
            "wrong-type" => Event(data, "evt-text", type: "message"),
            _ => DuplicatePostback(data)
        };

        Assert.False(rig.Handler.CanHandle(envelope));
        await rig.Handler.HandleAsync(envelope, default);

        Assert.Empty(rig.Requests);
        Assert.Empty(rig.Replies);
        Assert.Equal(0, rig.Mutations);
    }

    /// <summary>輸入通過語法後仍拒絕權威讀回不符。任何替換都不能進入持久 Core。</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("channel")]
    [InlineData("channel-lookup")]
    [InlineData("subject")]
    [InlineData("contact")]
    [InlineData("invitation")]
    [InlineData("church")]
    [InlineData("event")]
    public async Task MismatchedAuthorityFailsClosed(string fault)
    {
        var rig = new Rig { AuthorityFault = fault };
        await rig.Handler.HandleAsync(Event($"gs2-svc=accept:{rig.Invitation.Id:D}", "evt-scope"), default);

        Assert.Single(rig.Requests);
        Assert.Empty(rig.Replies);
        Assert.Equal(0, rig.Mutations);
        var reads = fault is "church" or "channel-lookup" or "contact" ? 1 : 0;
        Assert.Equal(reads, rig.SlotReads);
    }

    /// <summary>提交回覆遺失且沒有權威回執時不送成功文字，重送維持原事件及唯一異動。</summary>
    [Fact]
    public async Task UnknownCommitAndLaterReadBackCannotSendReplacementReply()
    {
        var rig = new Rig { HideReceipt = true, UnknownCommit = true };
        var button = $"gs2-svc=decline:{rig.Invitation.Id:D}";
        await rig.Handler.HandleAsync(Event(button, "evt-lost"), default);
        rig.HideReceipt = false;
        await rig.Handler.HandleAsync(Event(button, "evt-lost", redelivery: true), default);

        Assert.Equal(1, rig.Mutations);
        Assert.Equal(rig.Requests[0].OperationId, rig.Requests[1].OperationId);
        Assert.Empty(rig.Replies);
    }

    /// <summary>沒有本事件 Reply token 仍可完成決定，不能用其他事件或推播替補。</summary>
    [Fact]
    public async Task DecisionWithNoReplyTokenDoesNotUseAnotherTransport()
    {
        var rig = new Rig();
        await rig.Handler.HandleAsync(Event($"gs2-svc=accept:{rig.Invitation.Id:D}", "evt-no-reply", reply: false), default);

        Assert.Equal(ServiceSlotStatus.Accepted, rig.Slot.Status);
        Assert.Equal(1, rig.Mutations);
        Assert.Empty(rig.Replies);
    }

    /// <summary>檢查面向同工的最小動作，而非模板的實作欄位數。</summary>
    private static void AssertAction(IFlexComponent component, string label, string postback)
    {
        var action = Assert.IsType<PostbackTemplateAction>(Assert.IsType<ButtonComponent>(component).Action);
        Assert.Equal(label, action.Label);
        Assert.Equal(postback, action.Data);
        Assert.Null(action.DisplayText);
        Assert.Null(action.Text);
    }

    /// <summary>合成已驗的本 Channel 事件，原 JSON 文件在複製後立即釋放。</summary>
    private static WebhookEnvelope Event(string data, string eventId, bool redelivery = false, bool reply = true,
        string sourceType = "user", string type = "postback")
    {
        var body = new Dictionary<string, object>
        {
            ["type"] = type, ["webhookEventId"] = eventId, ["source"] = new { type = sourceType, userId = Subject },
            ["postback"] = new { data }, ["deliveryContext"] = new { isRedelivery = redelivery }
        };
        if (reply) body.Add("replyToken", "test-reply");
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(body));
        return new WebhookEnvelope(Channel, doc.RootElement);
    }

    /// <summary>注入 LINE 回呼中重複的 postback data，確定完整子物件歧義不能被最後欄位覆蓋。</summary>
    private static WebhookEnvelope DuplicatePostback(string data)
    {
        using var doc = JsonDocument.Parse($$$"""
            {"type":"postback","webhookEventId":"evt-duplicate","source":{"type":"user","userId":"{{{Subject}}}"},
             "postback":{"data":"ignored","data":"{{{data}}}"}}
            """);
        return new WebhookEnvelope(Channel, doc.RootElement);
    }

    /// <summary>每案自行擁有固定原名額及回執，模擬同一交易並去重，不使用外部資料或聊天。</summary>
    private sealed class Rig : IServiceInvitationReplyAuthority, IServiceInvitationReplySender, IServiceSlotStore, IClock
    {
        private readonly ServiceSlotKey key = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        private readonly Guid contact = Guid.NewGuid();

        /// <summary>事先交付給本案會友的固定邀請。</summary>
        internal VolunteerServiceInvitation Invitation { get; }
        /// <summary>當前合成持久快照，資料層以同版替換。</summary>
        internal ServiceSlotSnapshot Slot { get; private set; }
        /// <summary>當次真實 Web 路由。</summary>
        internal ServicePostbackHandler Handler { get; }
        /// <summary>已授權處理前要求權威讀回的純值。</summary>
        internal List<ServiceSignedReplyRequest> Requests { get; } = [];
        /// <summary>已送出原事件的純結果，不保存 reply token 或操作內容。</summary>
        internal List<(string EventId, string Reply)> Replies { get; } = [];
        /// <summary>可辨識確定提交的原決定。</summary>
        internal ServiceInvitationReceipt? Receipt { get; private set; }
        /// <summary>指示哪個權威欄位應注入錯值。</summary>
        internal string? AuthorityFault { get; init; }
        /// <summary>故障注入時不讓目前的原提交回執可見。</summary>
        internal bool HideReceipt { get; set; }
        /// <summary>模擬交易已提交但回覆遺失。</summary>
        internal bool UnknownCommit { get; init; }
        /// <summary>追蹤持久變更，兩次相同事件不應加一。</summary>
        internal int Mutations { get; private set; }
        /// <summary>追蹤正式名額讀取，權威回執不符應在讀取前拒絕。</summary>
        internal int SlotReads { get; private set; }
        /// <summary>固定 UTC 查核原邀請仍在可處理窗口。</summary>
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);

        /// <summary>建立可正常接受及依原名單遞補的兩位候選，測試開始已有第一張卡。</summary>
        internal Rig()
        {
            Invitation = new VolunteerServiceInvitation(Guid.NewGuid(), UtcNow.AddDays(2));
            Slot = new ServiceSlotSnapshot(key, [contact, Guid.NewGuid()], 10, UtcNow.AddDays(5), TimeSpan.FromDays(2),
                ServiceSlotStatus.AwaitingReply, new ActiveServiceInvitation(1, contact, Invitation));
            Handler = new ServicePostbackHandler(this, new InvitationFlow(this, new ChurchClock(this)), this);
        }

        /// <summary>合成正式 scope 對應原事件，依個案注入偽造或不存在的值。</summary>
        public ValueTask<ServiceOriginalReplyAuthority?> ReadAsync(ServiceSignedReplyRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            ServiceOriginalReplyAuthority? result = new(key, Channel, Subject, Invitation.Id, contact, Slot.RowVersion,
                request.OperationId);
            result = AuthorityFault switch
            {
                "none" => null,
                "channel" => result with { ProviderChannelId = "4321" },
                "channel-lookup" => result with { Slot = key with { ChannelId = Guid.NewGuid() } },
                "subject" => result with { SourceLineUserId = "U1123456789abcdef0123456789abcdef" },
                "contact" => result with { ContactId = Guid.NewGuid() },
                "invitation" => result with { InvitationId = Guid.NewGuid() },
                "church" => result with { Slot = key with { ChurchId = Guid.NewGuid() } },
                "event" => result with { OperationId = Guid.NewGuid() },
                _ => result
            };
            return ValueTask.FromResult(result);
        }

        /// <summary>只收合格原事件，不將整個 envelope 或 token 留在測試狀態。</summary>
        public ValueTask SendAsync(WebhookEnvelope envelope, ServiceOriginalReplyAuthority authority,
            TextMessage reply, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(Subject, authority.SourceLineUserId);
            Assert.Equal("test-reply", envelope.ReplyToken);
            Replies.Add((envelope.WebhookEventId, reply.Text));
            return ValueTask.CompletedTask;
        }

        /// <summary>依同一原事件查回，不因目前名額已換人就將原決定套給新對象。</summary>
        public Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(!HideReceipt && command.Key == key && Receipt?.Command.EventId == command.EventId
                ? Receipt : null);
        }

        /// <summary>只返回已知的本教會原名額。</summary>
        public Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            SlotReads++;
            return Task.FromResult(command.Key == key ? Slot : null);
        }

        /// <summary>以同版一次更新狀態與原事件，再模擬持久端回覆已知或未知。</summary>
        public Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (mutation.Command.Key != key || mutation.Command.ExpectedRowVersion != Slot.RowVersion)
                return Task.FromResult(ServiceSlotCommitOutcome.Conflict);
            var next = mutation.Next;
            Slot = new ServiceSlotSnapshot(next.Key, next.OrderedCandidates, Slot.RowVersion + 1, next.ServiceStartsAtUtc,
                next.ResponseWindow, next.Status, next.ActiveInvitation, next.AcceptedContactId, next.SkippedCount);
            Receipt = new ServiceInvitationReceipt(mutation.Command, Slot.RowVersion, Slot.Status);
            Mutations++;
            return Task.FromResult(UnknownCommit ? ServiceSlotCommitOutcome.Unknown : ServiceSlotCommitOutcome.Applied);
        }
    }
}
