/*
檔案整體說明
目的與定位：驗證 G2-4 祝福規劃器的本地日期、教會分頁與一次性候選鍵契約。
主要功能與流程：使用共用 ChurchClock 轉換固定 UTC 觸發時間，測試台北跨日、年末、閏日與兩種事件。
比較同一意圖跨次規劃仍有同鍵、原日期改變只影響該事件，以及跨教會、重複識別或無效頁面不發佈。
使用邊界與維護：合成日期及 GUID 皆由單案擁有，無 D365、F4、LINE、計時器或背景工作。取消只由測試
擁有的 token 直接觸發。這是純規則驗證，保護待送工作候選，不代表權益驗證或實際送出。
*/
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.Care;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Greeting;

/// <summary>保護雙目標的 F4 前純候選，全部案例使用本地時區純值與獨立合成頁面。</summary>
public sealed class GreetingPlannerTests
{
    private static readonly DateTimeOffset DecemberRun = new(2026, 12, 28, 19, 0, 0, TimeSpan.Zero); // 12/29 03:00 Asia/Taipei。
    private static readonly TimeSpan SendAt = TimeSpan.FromHours(8);

    /// <summary>03:00 的本日為七日窗口第一天，跨年兩種事件皆按其當地應發年及設定時間產生 UTC 候選。</summary>
    [Fact]
    public void UsesSevenTaipeiCivilDaysAcrossNewYear()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var first = Contact(scope, new DateTime(1990, 12, 29), new DateTime(2020, 1, 4));
        var past = Contact(scope, new DateTime(1990, 12, 28), new DateTime(2020, 1, 5));

        var candidates = planner.PlanPage(scope, DecemberRun, SendAt, [first, past], default);

        Assert.Collection(candidates, birthday =>
        {
            Assert.Equal(scope, birthday.Scope);
            Assert.Equal(first.ContactId, birthday.ContactId);
            Assert.Equal(GreetingEventKind.Birthday, birthday.Kind);
            Assert.Equal(new DateTime(2026, 12, 29), birthday.OccurrenceDate);
            Assert.Equal(DateTimeKind.Unspecified, birthday.OccurrenceDate.Kind);
            Assert.Equal(new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero), birthday.RunAtUtc);
            Assert.Equal(TimeSpan.Zero, birthday.RunAtUtc.Offset);
        }, anniversary =>
        {
            Assert.Equal(first.ContactId, anniversary.ContactId);
            Assert.Equal(GreetingEventKind.WeddingAnniversary, anniversary.Kind);
            Assert.Equal(new DateTime(2027, 1, 4), anniversary.OccurrenceDate);
            Assert.Equal(new DateTimeOffset(2027, 1, 4, 0, 0, 0, TimeSpan.Zero), anniversary.RunAtUtc);
        });
    }

    /// <summary>兩種原 2/29 日期在非閏年取 2/28，在閏年保留 2/29，原日期和版本保持一致。</summary>
    [Theory]
    [InlineData(2027, 28)]
    [InlineData(2028, 29)]
    public void SchedulesFebruary29UsingTheOccurrenceYear(int year, int day)
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contact = Contact(scope, new DateTime(2000, 2, 29), new DateTime(2020, 2, 29));

        var candidates = planner.PlanPage(scope, new DateTimeOffset(year, 2, 26, 19, 0, 0, TimeSpan.Zero),
            TimeSpan.FromHours(7.5), [contact], default);

        Assert.Equal(2, candidates.Count);
        Assert.All(candidates, candidate =>
        {
            Assert.Equal(new DateTime(year, 2, day), candidate.OccurrenceDate);
            Assert.Equal(new DateTimeOffset(year, 2, day - 1, 23, 30, 0, TimeSpan.Zero), candidate.RunAtUtc);
            Assert.NotEqual(Guid.Empty, candidate.DateVersion);
        });
        Assert.NotEqual(candidates[0].DateVersion, candidates[1].DateVersion);
    }

    /// <summary>同原日期與目的日跨規劃批次共用 F4 業務鍵，換生日即使只修正年份也不沿用舊版本。</summary>
    [Fact]
    public void StableJobKeyChangesOnlyForTheAffectedDateAndScope()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contact = Contact(scope, new DateTime(1990, 1, 2), new DateTime(2020, 1, 2));
        var first = planner.PlanPage(scope, DecemberRun, SendAt, [contact], default);
        var same = planner.PlanPage(scope, DecemberRun.AddDays(1), TimeSpan.FromHours(9), [contact], default);
        var changed = planner.PlanPage(scope, DecemberRun, SendAt,
            [contact with { Birthday = new DateTime(1991, 1, 2) }], default);
        var otherScope = new GreetingScope(scope.OrganizationId, Guid.NewGuid());
        var other = planner.PlanPage(otherScope, DecemberRun, SendAt, [contact with { Scope = otherScope }], default);
        var otherContact = planner.PlanPage(scope, DecemberRun, SendAt, [contact with { ContactId = Guid.NewGuid() }], default);

        Assert.Equal(first[0].BusinessKey, same[0].BusinessKey);
        Assert.Equal(first[0].DateVersion, same[0].DateVersion);
        Assert.NotEqual(first[0].RunAtUtc, same[0].RunAtUtc);
        Assert.NotEqual(first[0].BusinessKey, changed[0].BusinessKey);
        Assert.NotEqual(first[0].DateVersion, changed[0].DateVersion);
        Assert.Equal(first[0].OccurrenceDate, changed[0].OccurrenceDate);
        Assert.Equal(first[1].BusinessKey, changed[1].BusinessKey);
        Assert.NotEqual(first[0].BusinessKey, first[1].BusinessKey);
        Assert.NotEqual(first[0].BusinessKey, other[0].BusinessKey);
        Assert.NotEqual(first[0].BusinessKey, otherContact[0].BusinessKey);
    }

    /// <summary>空值和既有未知 sentinel 永不排入工作，同人可保有另外一種有效的事件。</summary>
    [Fact]
    public void InvalidDateSentinelsNeverProduceJobs()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var unknown = Contact(scope, new DateTime(ContactAnniversaryRule.UnknownYear, 1, 1), null);
        var known = Contact(scope, null, new DateTime(2020, 1, 1));

        var candidate = Assert.Single(planner.PlanPage(scope, DecemberRun, SendAt, [unknown, known], default));

        Assert.Equal(known.ContactId, candidate.ContactId);
        Assert.Equal(GreetingEventKind.WeddingAnniversary, candidate.Kind);
    }

    /// <summary>每頁最多 500 人，同頁無正式識別、重複或跨教會時拒絕整頁而不以名稱或順序代替。</summary>
    [Fact]
    public void RejectsOversizedDuplicateOrForeignPages()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contacts = Enumerable.Range(0, 500)
            .Select(_ => Contact(scope, new DateTime(1987, 1, 4), null)).ToArray();
        var single = contacts[0];
        var other = new GreetingScope(scope.OrganizationId, Guid.NewGuid());

        var published = planner.PlanPage(scope, DecemberRun, SendAt, contacts, default);
        Assert.Equal(500, published.Count);
        Assert.Equal(500, published.Select(candidate => candidate.BusinessKey).Distinct(StringComparer.Ordinal).Count());
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, SendAt,
            [.. contacts, Contact(scope, null, null)], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, SendAt, [single, single], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, SendAt,
            [single, Contact(other, null, null)], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, SendAt,
            [single with { ContactId = Guid.Empty }], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(default, DecemberRun, SendAt, [single], default));
    }

    /// <summary>日期含伺服器時區、執行時間不在 03:00 或設定非整分鐘，皆不能默默猜測後繼續規劃。</summary>
    [Fact]
    public void RejectsUnverifiedClockAndCalendarInputs()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contact = Contact(scope, new DateTime(1990, 1, 2, 0, 0, 0, DateTimeKind.Utc), null);

        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, SendAt, [contact], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun.AddHours(1), SendAt, [], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun.ToOffset(TimeSpan.FromHours(8)),
            SendAt, [], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, TimeSpan.FromDays(1), [], default));
        Assert.Throws<ArgumentException>(() => planner.PlanPage(scope, DecemberRun, TimeSpan.FromSeconds(1), [], default));
    }

    /// <summary>取消不交付部分候選，回拋原 token。呼叫者變更輸入陣列也不能污染已發佈候選。</summary>
    [Fact]
    public void PreservesCancellationAndDetachesPublishedCandidates()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contacts = new[] { Contact(scope, new DateTime(1987, 1, 4), null) };
        var id = contacts[0].ContactId;

        var result = planner.PlanPage(scope, DecemberRun, SendAt, contacts, default);
        contacts[0] = Contact(scope, null, null);
        Assert.Equal(id, Assert.Single(result).ContactId);

        using var interrupt = new CancellationTokenSource();
        interrupt.Cancel();
        var canceled = Assert.Throws<OperationCanceledException>(() => planner.PlanPage(scope,
            DecemberRun, SendAt, contacts, interrupt.Token));
        Assert.Equal(interrupt.Token, canceled.CancellationToken);
    }

    /// <summary>如果上游例外直接格式化純值，原生日、正式識別及版次也不能從預設文字輸出重建。</summary>
    [Fact]
    public void DiagnosticFormattingDoesNotExposeSourceDatesOrIdentifiers()
    {
        var planner = new GreetingPlanner(new ChurchClock());
        var scope = Scope();
        var contact = Contact(scope, new DateTime(1990, 1, 2), null);
        var candidate = Assert.Single(planner.PlanPage(scope, DecemberRun, SendAt, [contact], default));

        Assert.Equal(nameof(GreetingContact), contact.ToString());
        Assert.Equal(nameof(GreetingScheduleCandidate), candidate.ToString());
    }

    /// <summary>各案有獨立正式教會及組織，不重用其他案例的存取範圍。</summary>
    private static GreetingScope Scope() => new(Guid.NewGuid(), Guid.NewGuid());

    /// <summary>建立完全合成的查詢投影，日期已是教會曆日，無個資或綁定資料。</summary>
    private static GreetingContact Contact(GreetingScope scope, DateTime? birthday, DateTime? anniversary) =>
        new(scope, Guid.NewGuid(), birthday, anniversary);
}
