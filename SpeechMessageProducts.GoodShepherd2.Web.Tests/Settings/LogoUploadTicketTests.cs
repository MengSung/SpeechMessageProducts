/*
檔案整體說明
目的與定位：驗證 G1-6 Logo 上傳票證可以透過原表單恢復，且不可跨主體或伺服器用途重播。
主要功能與流程：以隔離的記憶體金鑰建立原作業票證，再注入異教會、異聯絡人、異組織及竄改本文。
決定性斷言為同票證讀到相同正式作業和版號，所有不一致均拒絕。
HTTP 拒絕案例直接進入路由處理器，用無效資料服務證明前置檢查會先返回且不借讀本文。
使用邊界與維護：測試不使用 Host 金鑰、資料庫或網路。金鑰產生器與各項測試資料僅存在本次測試。
*/
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessageProducts.GoodShepherd2.Web.Settings;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Settings;

/// <summary>鎖定伺服器作業票證的重送、作用範圍及完整性。</summary>
public sealed class LogoUploadTicketTests
{
    /// <summary>未核身、未配置、異教會票證、錯誤媒體型別及過大本文皆在資料存取前拒絕。</summary>
    [Theory]
    [InlineData("anonymous", 403)]
    [InlineData("disabled", 503)]
    [InlineData("other-tenant", 412)]
    [InlineData("wrong-type", 415)]
    [InlineData("too-large", 413)]
    public async Task Upload_RejectionDoesNotReadBodyOrOpenData(string scenario, int status)
    {
        var organization = Guid.NewGuid();
        var actor = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var tickets = new LogoUploadTickets(new EphemeralDataProtectionProvider(), organization);
        var settings = new TenantSettingsHostService(null!, null!, TimeProvider.System, organization);
        var services = new LogoUploadServices(tickets, null!, null!, null!, null!, null!);
        var context = new DefaultHttpContext();
        context.Request.ContentType = scenario == "wrong-type" ? "image/jpeg" : "image/png";
        context.Request.ContentLength = 1024 * 1024 + 1;
        using var body = new MemoryStream([1, 2, 3]);
        context.Request.Body = body;
        if (scenario != "anonymous")
            context.Items[LiffAuthenticationFilter.ActorItemKey] = actor;
        var owner = scenario == "other-tenant" ? new LiffActor(actor.ContactId, Guid.NewGuid(), []) : actor;
        context.Request.Headers["X-Logo-Upload-Ticket"] = tickets.Issue(owner, 1);
        var result = await LogoUploadEndpoints.UploadAsync(context, settings, scenario == "disabled" ? null : services);
        Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal(0, body.Position);
        Assert.Equal("no-store", context.Response.Headers.CacheControl);
    }

    /// <summary>同主體可續用原作業。跨主體、組織和竄改不能取出任何作業值。</summary>
    [Fact]
    public void TicketIsBoundToTenantContactOrganizationAndVersion()
    {
        var protector = new EphemeralDataProtectionProvider();
        var organization = Guid.NewGuid();
        var owner = new LiffActor(Guid.NewGuid(), Guid.NewGuid(), []);
        var tickets = new LogoUploadTickets(protector, organization);
        var ticket = tickets.Issue(owner, 12);
        var original = Assert.IsType<LogoUploadOperation>(tickets.Read(owner, ticket));
        Assert.NotEqual(Guid.Empty, original.Id);
        Assert.Equal(12, original.ExpectedVersion);
        Assert.Equal(original, tickets.Read(owner, ticket));
        Assert.Null(tickets.Read(new LiffActor(owner.ContactId, Guid.NewGuid(), []), ticket));
        Assert.Null(tickets.Read(new LiffActor(Guid.NewGuid(), owner.TenantId, []), ticket));
        Assert.Null(new LogoUploadTickets(protector, Guid.NewGuid()).Read(owner, ticket));
        Assert.Null(tickets.Read(owner, "A" + ticket));
        Assert.Null(tickets.Read(owner, new string('A', 2049)));
    }
}
