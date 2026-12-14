/*
檔案整體說明
目的與定位：守護 G3-3 原事件 Reply 的組合條件及原始動作核對，避免原卡片被挪到其他會友或教會。
主要功能與流程：以固定合成事件與脫離資料端的純值模擬正式讀回，替換事件、Channel、邀請、主體或決定文字，
逐一確認送達前即拒絕。另以空白 Host 模擬欠缺原事件來源，斷言組合入口未公開任何傳送能力。
使用邊界與維護：每案獨立建立 JSON 文件，事件複製後由測試 Dispose。沒有外部連線、共用租約或使用者狀態，
離線檢查僅保障欄位對應與拒絕邏輯，實際權限、同交易與 LINE 送達仍須另驗。
*/
using System.Text.Json;
using LineMessagingProcessor.AspNetCore.Webhooks;
using Microsoft.AspNetCore.Builder;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>隔離檢查服事邀請來源及送出前條件，毋須解析正式 SDK 或建立傳輸。</summary>
public sealed class ServiceInvitationReplyTests
{
    /// <summary>以固定組織但缺少原交易來源的部署呼叫註冊，避免空權威意外開啟分派。</summary>
    [Fact]
    public void MissingOriginKeepsRepliesClosed()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["Channels:OrganizationId"] = D365ServiceSlotStore.GoodsShepherd20Organization.ToString("D");
        builder.AddServiceInvitationReplies();
        Assert.DoesNotContain(builder.Services, service =>
            service.ServiceType == typeof(IServiceInvitationReplyAuthority) ||
            service.ServiceType == typeof(IServiceInvitationReplySender));
    }

    /// <summary>逐項替換已驗欄位與原卡確認文字，只有未變動事件可繼續進入當下配發與會友重驗。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("event")]
    [InlineData("channel")]
    [InlineData("subject")]
    [InlineData("invite")]
    [InlineData("decision")]
    [InlineData("organization")]
    public void OnlyOriginalReplyCanReachMemberCheck(string fault)
    {
        const string subject = "U0123456789abcdef0123456789abcdef";
        var invite = Guid.NewGuid();
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            type = "postback", webhookEventId = "evt-original", replyToken = "test-reply",
            source = new { type = "user", userId = subject },
            postback = new { data = $"gs2-svc=accept:{invite:D}" }
        }));
        var envelope = new WebhookEnvelope("1234", document.RootElement);
        var slot = new ServiceSlotKey(fault == "organization" ? Guid.NewGuid() : D365ServiceSlotStore.GoodsShepherd20Organization,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var original = new ServiceOriginalReplyAuthority(slot, fault == "channel" ? "4567" : "1234",
            fault == "subject" ? "U1123456789abcdef0123456789abcdef" : subject,
            fault == "invite" ? Guid.NewGuid() : invite, Guid.NewGuid(), 1,
            fault == "event" ? Guid.NewGuid() : DeterministicGuid.Create("Gs2.Service.Webhook.v1", "1234", "evt-original"));
        var reply = ServiceInviteFlexBuilder.BuildReply(fault == "decision" ?
            ServiceInvitationAction.Decline : ServiceInvitationAction.Accept);
        Assert.Equal(fault == "valid", ServiceInvitationReplySender.Confirm(envelope, original, reply) is not null);
    }
}
