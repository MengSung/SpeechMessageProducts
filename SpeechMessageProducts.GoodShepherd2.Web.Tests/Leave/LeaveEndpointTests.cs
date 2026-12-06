/*
 * 檔案整體說明
 * 目的與定位：保護 G3-4 差勤、停班及醫療附件的 HTTP 邊界，以完整 Program 與 Kestrel 驗證。
 * 主要功能與流程：同個測試 Host 以已核身會友及匿名請求比對，並檢查無權威服務不會建立測試資料。
 * 使用邊界與維護：合成 F6 憑證、短期 loopback 及各段假資料均只留本案例。無 D365、真實附件或真人發訊。
 * 合成 F9 向量涵蓋不符用途、非正規案件版本及不同教會，驗證權威資料端完全未觸及。
 * 失敗與排空：HTTP 回應由呼叫端 Dispose，Host 停止後無暫用連線。確認未登入回 401、缺依賴回 503。
 */
using System.Net;
using System.Net.Http.Headers;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Moq;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessageProducts.GoodShepherd.Core.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>由真實驗證 Filter 與 MapLaneA 封鎖匿名及未接權威服務的業務入口。</summary>
[Collection("F2Host")]
public sealed class LeaveEndpointTests
{
    /// <summary>全球同源 API 仍須驗身分，無資料端時讀取本人請假也回固定服務未就緒。</summary>
    [Fact]
    public async Task Leave_RoutesRequireIdentityAndAuthority()
    {
        var id = Guid.NewGuid();
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();

        string path = $"/api/leave/requests/{id:D}";
        using var anonymous = await host.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var member = await host.GetAsync(path, true, "synthetic-token-a");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, member.StatusCode);
        Assert.True(member.Headers.CacheControl?.NoStore);

        using var typhoon = new HttpRequestMessage(HttpMethod.Post, "/api/leave/typhoon");
        typhoon.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-token-b");
        using var denied = await host.SendAsync(typhoon);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    /// <summary>同一權威 F9 掛勾拒絕錯實體、格式不符版本與異教會操作者，所有拒絕皆發生於資料端存取之前。</summary>
    [Fact]
    public async Task Leave_F9WrongScopeAndMalformedVersion_NeverReadRequest()
    {
        var authority = new Mock<ILeaveAuthority>(MockBehavior.Strict);
        var processor = new LeaveApprovalHandler(new LeaveRequestService(authority.Object, new LeaveCalculator()));
        var sender = new Actor(Guid.NewGuid(), Guid.NewGuid(), "GoodShepherd2");
        var record = new ApprovalTypedEvent(Guid.NewGuid(), Guid.NewGuid(), "gs2_leave_v1",
            "new_leaverequest", Guid.NewGuid(), "leave_approve");
        Assert.False(processor.CanHandle(record with { SubjectEntity = "new_tenantapplication" }));
        Assert.False(processor.CanHandle(record with { Type = "gs2_leave_v01" }));
        Assert.True(processor.CanHandle(record));

        var result = await processor.HandleAsync(record, sender, ApprovalDecision.Approve, null, CancellationToken.None);

        Assert.Equal(ApprovalTypedDispatchStatus.Forbidden, result);
        authority.VerifyNoOtherCalls();
    }
}
