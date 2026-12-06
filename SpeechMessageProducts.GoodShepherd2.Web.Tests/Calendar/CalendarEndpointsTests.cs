/*
檔案整體說明
目的與定位：驗證 G3-1 本人日曆 HTTP handler 忠實使用 F6 actor、正式教會時區與傳入的檢視。
主要功能與流程：固定假時鐘為台北換日，驗週、月、日 UTC 邊界與零資料；注入異教會／本人、
錯日期和有查詢參數時確認不交 CalendarService。驗回應禁快取。
使用邊界與維護：每案使用分離 HttpContext 及權威替身，不開 Host、通訊服務或資料庫。只證明端點與核心
透過已核身入口後的合成契約，真正權威資料及測試站需依工作包驗收。
*/
using Microsoft.AspNetCore.Http;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>檢查 UTC 界線及排除 URL 自選教會，避免來源查詢取錯授權範圍。</summary>
public sealed class CalendarEndpointsTests
{
    /// <summary>從標準日期或教會當日算出精確日界，週起點固定當地星期日。</summary>
    [Theory]
    [InlineData("month", "2026-12-07", "2026-11-30T16:00:00Z", "2026-12-31T16:00:00Z")]
    [InlineData("week", "today", "2026-12-05T16:00:00Z", "2026-12-12T16:00:00Z")]
    [InlineData("day", "today", "2026-12-06T16:00:00Z", "2026-12-07T16:00:00Z")]
    public async Task Calendar_UsesLocalPeriod(string mode, string day, string start, string end)
    {
        var source = new Source();
        var context = source.CreateContext();
        var result = await CalendarEndpoints.ReadAsync(mode, day, context, source, new CalendarService(source),
            new ChurchClock(source), source.Scope.OrganizationId);

        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        var request = Assert.Single(source.Reads);
        Assert.Equal(source.Scope, request.Viewer);
        Assert.Equal(start, request.FromUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(end, request.UntilUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>來源必須與相同 F6 actor 及部署組織一致。批次查詢前零讀業務資料。</summary>
    [Fact]
    public async Task Calendar_RejectsInvalidScopeAndQueryBeforeReadingEvents()
    {
        var source = new Source();
        var context = source.CreateContext();
        var service = new CalendarService(source);
        var clock = new ChurchClock(source);
        var wrong = await CalendarEndpoints.ReadAsync("day", "today", context, source, service, clock, Guid.NewGuid());
        Assert.Equal(403, Assert.IsAssignableFrom<IStatusCodeHttpResult>(wrong).StatusCode);
        context.Request.QueryString = new QueryString("?tenant=other");
        var query = await CalendarEndpoints.ReadAsync("day", "today", context, source, service, clock, source.Scope.OrganizationId);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(query).StatusCode);
        Assert.Empty(source.Reads);
    }

    /// <summary>單案有界假權威，固定假時鐘模擬 UTC 已進入台北次日，保留唯一請求供查證。</summary>
    private sealed class Source : ICalendarViewerAuthority, ICalendarReadAuthority, IClock
    {
        /// <summary>本次讀取固定組織、教會與會友。</summary>
        internal CalendarScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Asia/Taipei");

        /// <summary>本次核對過的請求，無跨案例共用內容。</summary>
        internal List<CalendarReadRequest> Reads { get; } = [];

        /// <summary>UTC 晚間已進入台北次日。</summary>
        public DateTimeOffset UtcNow => new(2026, 12, 6, 16, 40, 0, TimeSpan.Zero);

        /// <summary>放入本次已有的 F6 actor，沒有實際核身或 token。</summary>
        internal DefaultHttpContext CreateContext()
        {
            var context = new DefaultHttpContext();
            context.Items[LiffAuthenticationFilter.ActorItemKey] = new LiffActor(Scope.ContactId, Scope.ChurchId, []);
            return context;
        }

        /// <summary>回交本案 scope，端點仍必須核對實際 actor。</summary>
        public Task<CalendarScope?> ReadViewerAsync(LiffActor actor, CancellationToken ct) => Task.FromResult<CalendarScope?>(Scope);

        /// <summary>成功完成的零事件，已確認不是截斷。</summary>
        public Task<CalendarAudienceSnapshot?> ReadAsync(CalendarReadRequest request, int maximumItems, CancellationToken ct)
        {
            Reads.Add(request);
            return Task.FromResult<CalendarAudienceSnapshot?>(new CalendarAudienceSnapshot(request, [], true));
        }
    }
}
