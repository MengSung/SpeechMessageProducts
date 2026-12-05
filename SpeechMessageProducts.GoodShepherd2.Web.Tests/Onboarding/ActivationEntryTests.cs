/*
 * 檔案整體說明
 * 目的與定位：以正式 Kestrel 管線驗證 C-044 入口先核身，再從本人名下解析唯一可啟用案件。
 * 主要功能與流程：兩組合成 LINE 身分各自持有一案，模擬查詢層回覆、交換通知識別與零筆結果，核對 HTTP 狀態及最小回應。
 * 使用邊界與維護：Host-local 替身不存取測試組織或 LINE。無效登入須在讀資料前被拒，即使查詢回錯列也不能發布他人的正式識別。
 * 資源與驗證：每個 HTTP 回應及測試 Host 由測試確定釋放，原 Host owner 在停止時排空網路與服務。這些斷言為離線契約。
 */
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>覆蓋固定 3a 入口的 HTTP 身分邊界與只回傳案件主鍵的投影。</summary>
[Collection("F2Host")]
public sealed class ActivationEntryTests
{
    /// <summary>以真正的 HTTP 請求驗證匿名與教會身分零查詢、兩個人互換案件提示皆拒絕，以及後端回錯人的候選仍拒絕。</summary>
    [Fact]
    public async Task Resolve_RequiresApplicantAndNeverFallsBackFromForeignHint()
    {
        var caseA = Approved("synthetic-a");
        var caseB = Approved("synthetic-b");
        var lookup = new CaseLookup((applicant, hint) => (applicant, hint) switch
        {
            ("synthetic-a", null) => caseA,
            ("synthetic-b", null) => caseB,
            ("synthetic-a", var id) when id == caseA.Id => caseA,
            ("synthetic-a", var id) when id == caseB.Id => caseB,
            ("synthetic-b", var id) when id == caseA.Id => null,
            _ => throw new InvalidOperationException("Unexpected activation lookup.")
        });
        await using var host = new GoodShepherd2TestHost(
            services => services.AddSingleton<IActivationApplicationLookup>(lookup),
            new Dictionary<string, string?>
            {
                ["ThreeProducts:Line:SpeechMessageLogin:ChannelId"] = "2012805181"
            });
        await host.InitializeAsync();
        const string entry = "/api/onboarding/activate/entry";
        using var anonymous = await host.GetAsync(entry);
        using var church = await host.GetAsync(entry, bearer: true, token: "synthetic-church-token");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, church.StatusCode);
        Assert.Equal(0, lookup.Calls);

        using var fromMenuA = await host.GetAsync(entry, bearer: true, token: "synthetic-apply-token-a");
        using var fromMenuB = await host.GetAsync(entry, bearer: true, token: "synthetic-apply-token-b");
        using var fromNotice = await host.GetAsync($"{entry}?applicationId={caseA.Id:D}", bearer: true,
            token: "synthetic-apply-token-a");
        await AssertCaseAsync(fromMenuA, caseA.Id);
        await AssertCaseAsync(fromMenuB, caseB.Id);
        await AssertCaseAsync(fromNotice, caseA.Id);

        using var swappedA = await host.GetAsync($"{entry}?applicationId={caseB.Id:D}", bearer: true,
            token: "synthetic-apply-token-a");
        using var swappedB = await host.GetAsync($"{entry}?applicationId={caseA.Id:D}", bearer: true,
            token: "synthetic-apply-token-b");
        using var duplicate = await host.GetAsync($"{entry}?applicationId={caseA.Id:D}&applicationId={caseB.Id:D}",
            bearer: true, token: "synthetic-apply-token-a");
        Assert.Equal(HttpStatusCode.NotFound, swappedA.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, swappedB.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(5, lookup.Calls);
    }

    /// <summary>直接以 LINE 二次導向的 3a 路徑取頁與腳本，檢查同源資產及隱私標頭，且任意子路徑禁止。</summary>
    [Fact]
    public async Task Landing_UsesFixedStaticPageAndScript()
    {
        await using var host = new GoodShepherd2TestHost();
        await host.InitializeAsync();

        using var page = await host.GetAsync("/liff/speechmessage/activate/?applicationId=" + Guid.NewGuid().ToString("D"));
        using var script = await host.GetAsync("/liff/speechmessage/activate/entry.js");
        using var unknown = await host.GetAsync("/liff/speechmessage/activate/other.js");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("src=\"/liff/speechmessage/activate/entry.js\"", await page.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.All(new[] { page, script }, response =>
        {
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        });
    }

    /// <summary>核對入口只交付當次核准案件的 ID，且禁止保存身分相依的回應。</summary>
    private static async Task AssertCaseAsync(HttpResponseMessage response, Guid expected)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var field = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("applicationId", field.Name);
        Assert.Equal(expected, field.Value.GetGuid());
    }

    /// <summary>建立測試自行持有的核准快照，既有案件、名單或組織皆不會被讀取。</summary>
    private static TenantApplication Approved(string applicant)
    {
        var now = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        const string number = "GS2-ENTRY-TEST";
        const string taxId = "12345678";
        return new TenantApplication(Guid.NewGuid(), "GoodShepherd2", Guid.NewGuid(), number, "合成教會", null, null,
            taxId, null, "合成申請人", "0000000000", null, applicant, ApplicationStatus.Approved,
            new VerificationChecklist(true, true, true), new ApplicationConsent("v1", now),
            OpenGuard.Create(ApplicationStatus.Approved, number, taxId, null), "1", Guid.NewGuid(),
            new DateTimeOffset(now), reviewVersion: 1);
    }

    /// <summary>Host-local 查詢替身只保留此案例的合成快照；測試結束後隨 Host 釋放參照。</summary>
    private sealed class CaseLookup(Func<string, Guid?, TenantApplication?> find) : IActivationApplicationLookup
    {
        private int calls;

        /// <summary>記錄受保護查詢次數，以辨識匿名與格式拒絕是否提前讀取資料。</summary>
        internal int Calls => Volatile.Read(ref calls);

        /// <summary>以當次身分及提示呼叫替身，故障由測試指定且不建立網路或背景作業。</summary>
        public Task<TenantApplication?> FindApprovedAsync(string applicantId, Guid? applicationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref calls);
            return Task.FromResult(find(applicantId, applicationId));
        }
    }
}
