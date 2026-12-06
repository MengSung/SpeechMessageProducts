/*
檔案整體說明
目的與定位：驗證 G2-2 週報原案定位在固定部署組織、教會及歷史 List 下執行。
主要功能與流程：以已發布欄位形狀合成 SDK 與權威歷史對照。比對單次查詢的精確鍵及舊日期
聯集，分辨舊列與新鍵，並注入錯範圍、重複列、斷線和取消。未知寫入後唯讀查原鍵與原 ID。
使用邊界與維護：合成列只屬本案例，替身拒絕未安排的 SDK 呼叫。每次租約在操作結束前返回，
故障時先淘汰。沒有資料寫入、真實身份、連線或背景工作，不代替歷史來源與實機驗收。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Localization;
using SpeechMessageProducts.GoodShepherd.Core.WeeklyRollup;
using SpeechMessageProducts.GoodShepherd2.Web.Weekly;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Weekly;

/// <summary>原列查回必須使用已驗歷史 List，任何未知狀態不得當成提交完成。</summary>
public sealed class D365WeeklyReportIdentityReaderTests
{
    /// <summary>使用原教會及正式節點鍵，並以同 List 和臺北日期查舊列，零額外 SDK 寫入。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindAsync_UsesExactKeyAndHistoricalListAndKeepsOriginalId(bool legacy)
    {
        var f = new Fixture();
        var row = f.Row(legacy);
        f.Rows = new EntityCollection([row]);
        var identity = Assert.IsType<D365WeeklyReportIdentity>(await f.Reader.FindAsync(f.Period, f.Node, default));

        Assert.Equal(row.Id, identity.Id);
        Assert.Equal(f.Period, identity.Period);
        Assert.Equal(f.Node, identity.NodeId);
        Assert.Equal(f.List, identity.ListId);
        Assert.Equal(legacy, identity.IsLegacy);
        Assert.Equal(legacy ? null : f.Submitted, identity.SubmittedAtUtc);
        var query = Assert.IsType<QueryExpression>(f.Query);
        Assert.Equal("new_group_present_weekly_report", query.EntityName);
        Assert.Equal(2, query.TopCount);
        Assert.DoesNotContain("new_nodepath", query.ColumnSet.Columns);
        Assert.DoesNotContain("new_weekly_report_status", query.ColumnSet.Columns);
        Assert.Equal(LogicalOperator.Or, query.Criteria.FilterOperator);
        var key = Assert.Single(query.Criteria.Conditions);
        Assert.Equal("new_dedupekey", key.AttributeName);
        Assert.Equal(ConditionOperator.Equal, key.Operator);
        Assert.Equal(f.Key, Assert.Single(key.Values));
        var listAndDate = Assert.Single(query.Criteria.Filters);
        Assert.Equal(LogicalOperator.And, listAndDate.FilterOperator);
        var list = Assert.Single(listAndDate.Conditions);
        Assert.Equal("new_list_group_present_weekly_report", list.AttributeName);
        Assert.Equal(ConditionOperator.Equal, list.Operator);
        Assert.Equal(f.List, Assert.Single(list.Values));
        var weekOrDay = Assert.Single(listAndDate.Filters);
        Assert.Equal(LogicalOperator.Or, weekOrDay.FilterOperator);
        Assert.Equal(f.Period.WeekKey, Assert.Single(Assert.Single(weekOrDay.Conditions).Values));
        var date = Assert.Single(weekOrDay.Filters);
        Assert.Equal(LogicalOperator.And, date.FilterOperator);
        Assert.Collection(date.Conditions,
            start => Assert.Equal(f.DayStart, Assert.Single(start.Values)),
            end => Assert.Equal(f.DayStart.AddDays(1), Assert.Single(end.Values)));
        f.VerifyReadLease(faulted: false);
    }

    /// <summary>未知寫入只讀原業務鍵，精確命中可交原案識別，零列保留未知，其他身分拒絕。</summary>
    [Theory]
    [InlineData("exact")]
    [InlineData("none")]
    [InlineData("different-id")]
    [InlineData("legacy")]
    public async Task FindAttemptAsync_NeverInfersCompletionFromLegacyOrOtherId(string mode)
    {
        var f = new Fixture();
        var row = f.Row(mode == "legacy");
        f.Rows = mode == "none" ? new EntityCollection() : new EntityCollection([row]);
        var expectedId = mode == "different-id" ? Guid.NewGuid() : row.Id;

        if (mode is "legacy" or "different-id")
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                f.Reader.FindAttemptAsync(f.Period, f.Node, expectedId, default).AsTask());
        else
        {
            var identity = await f.Reader.FindAttemptAsync(f.Period, f.Node, expectedId, default);
            Assert.Equal(mode == "exact" ? expectedId : null, identity?.Id);
        }

        f.VerifyReadLease(faulted: false);
    }

    /// <summary>歷史來源錯教會或非唯一則在借租約前拒絕，錯 SDK 組織或教會則在週報前拒絕。</summary>
    [Theory]
    [InlineData("asked-organization")]
    [InlineData("mapping-church")]
    [InlineData("mapping-node")]
    [InlineData("mapping-duplicate")]
    [InlineData("sdk-organization")]
    [InlineData("account")]
    public async Task FindAsync_InvalidAuthorityDoesNotReadReports(string mode)
    {
        var f = new Fixture();
        var period = f.Period;
        if (mode == "asked-organization")
            period = period with { Scope = period.Scope with { OrganizationId = Guid.NewGuid() } };
        if (mode == "mapping-church")
            f.Mapping = f.Mapping with { Period = f.Period with { Scope = f.Period.Scope with { ChurchId = Guid.NewGuid() } } };
        if (mode == "mapping-node")
            f.Mapping = f.Mapping with { Rows = [new(f.Period, f.List, Guid.NewGuid())] };
        if (mode == "mapping-duplicate")
            f.Mapping = f.Mapping with { Rows = [f.Mapping.Rows[0], f.Mapping.Rows[0]] };
        if (mode == "sdk-organization")
            f.Identity.Results["OrganizationId"] = Guid.NewGuid();
        if (mode == "account")
            f.Account["new_istesttenant"] = new OptionSetValue(100000000);

        if (mode == "asked-organization")
            await Assert.ThrowsAsync<ArgumentException>(() => f.Reader.FindAsync(period, f.Node, default).AsTask());
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Reader.FindAsync(period, f.Node, default).AsTask());

        Assert.Null(f.Query);
        if (mode is "sdk-organization" or "account")
        {
            f.Lease.Verify(lease => lease.MarkFaulted(), Times.Once);
            f.Lease.Verify(lease => lease.Dispose(), Times.Once);
        }
        else
            f.Manager.VerifyNoOtherCalls();
    }

    /// <summary>就算 SDK 回傳篩選範圍外的資料或重複候選，也不允許以其他鍵或半批結果當成功。</summary>
    [Theory]
    [InlineData("list")]
    [InlineData("week")]
    [InlineData("day")]
    [InlineData("key")]
    [InlineData("legacy-key")]
    [InlineData("missing-submitted")]
    [InlineData("submitted-week")]
    [InlineData("duplicate")]
    [InlineData("more")]
    public async Task FindAsync_InvalidSdkRowsFailClosed(string mode)
    {
        var f = new Fixture();
        var row = f.Row();
        f.Rows = new EntityCollection([row]);
        switch (mode)
        {
            case "list": row["new_list_group_present_weekly_report"] = new EntityReference("list", Guid.NewGuid()); break;
            case "day": row["new_sunday_date"] = f.DayStart.AddDays(1); break;
            case "week": row["new_weekkey"] = "20261213"; break;
            case "key": row["new_dedupekey"] = f.Key.ToUpperInvariant(); break;
            case "legacy-key": row["new_dedupekey"] = $"legacy:{Guid.NewGuid():N}"; break;
            case "missing-submitted": row.Attributes.Remove("new_submittedon"); break;
            case "submitted-week": row["new_submittedon"] = f.Submitted.AddDays(7).UtcDateTime; break;
            case "duplicate": f.Rows.Entities.Add(f.Row(true)); break;
            case "more": f.Rows.MoreRecords = true; break;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Reader.FindAsync(f.Period, f.Node, default).AsTask());
        f.VerifyReadLease(faulted: true);
    }

    /// <summary>查詢逾時保留同一例外，查詢返回時若已取消則淘汰租約，兩者皆不另送第二次。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindAsync_PropagatesTransportFaultOrCancellationAndReleasesLease(bool cancel)
    {
        var f = new Fixture();
        using var caller = new CancellationTokenSource();
        var fault = new TimeoutException("合成回讀逾時");
        f.AfterQuery = () =>
        {
            if (cancel) caller.Cancel();
            else throw fault;
        };
        var operation = f.Reader.FindAsync(f.Period, f.Node, caller.Token).AsTask();
        if (cancel)
        {
            var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
            Assert.Equal(caller.Token, stopped.CancellationToken);
        }
        else
            Assert.Same(fault, await Assert.ThrowsAsync<TimeoutException>(() => operation));
        f.VerifyReadLease(faulted: true, caller.Token);
    }

    /// <summary>每案獨占的 SDK、編號及歷史對照替身，只有測試中捕捉的查詢與標記留到斷言。</summary>
    private sealed class Fixture
    {
        private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
        private readonly Mock<IWeeklyAttendanceListMappingSource> maps = new(MockBehavior.Strict);

        internal WeeklyPeriod Period { get; } = new(new WeeklyScope(Guid.NewGuid(), Guid.NewGuid()), new DateTime(2026, 12, 6));
        internal Guid List { get; } = Guid.NewGuid();
        internal Guid Node { get; } = Guid.NewGuid();
        internal DateTime DayStart { get; } = new(2026, 12, 5, 16, 0, 0, DateTimeKind.Utc);
        internal DateTimeOffset Submitted { get; } = new(2026, 12, 6, 3, 0, 0, TimeSpan.Zero);
        internal string Key => $"{Period.Scope.ChurchId:N}_{Node:N}_{Period.WeekKey}";
        internal WeeklyAttendanceListMappingSnapshot Mapping { get; set; }
        internal QueryBase? Query { get; private set; }
        internal EntityCollection Rows { get; set; } = new();
        internal Action? AfterQuery { get; set; }
        internal Entity Account { get; }
        internal WhoAmIResponse Identity { get; }
        internal Mock<IClientLease> Lease { get; } = new(MockBehavior.Strict);
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        internal D365WeeklyReportIdentityReader Reader { get; }

        /// <summary>只允許組織核對、教會與單次報表讀取。接線與租約的次數由外層逐案驗證。</summary>
        internal Fixture()
        {
            Mapping = new WeeklyAttendanceListMappingSnapshot(Period, Node, [new(Period, List, Node)]);
            Account = new Entity("account", Period.Scope.ChurchId)
            {
                ["new_product"] = "GoodShepherd2",
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            };
            Identity = new WhoAmIResponse
            {
                Results = new ParameterCollection
                {
                    ["OrganizationId"] = Period.Scope.OrganizationId,
                    ["UserId"] = Guid.NewGuid(),
                    ["BusinessUnitId"] = Guid.NewGuid()
                }
            };
            maps.Setup(source => source.ReadAsync(Period, Node, It.IsAny<CancellationToken>())).ReturnsAsync(() => Mapping);
            sdk.Setup(service => service.Execute(It.IsAny<WhoAmIRequest>())).Returns(Identity);
            sdk.Setup(service => service.Retrieve("account", Period.Scope.ChurchId, It.IsAny<ColumnSet>())).Returns(Account);
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
            {
                Query = query;
                AfterQuery?.Invoke();
                return Rows;
            });
            Lease.SetupGet(lease => lease.Service).Returns(sdk.Object);
            Lease.Setup(lease => lease.Dispose());
            Lease.Setup(lease => lease.MarkFaulted());
            Manager.Setup(manager => manager.Acquire(It.IsAny<CancellationToken>())).Returns(Lease.Object);
            Reader = new D365WeeklyReportIdentityReader(Manager.Object, new WeeklyDeployment(Period.Scope.OrganizationId),
                new ChurchClock(), maps.Object);
        }

        /// <summary>製作同一 List 週內的測試新鍵或 legacy 原列，兩者仍各自有獨立資料庫主鍵。</summary>
        internal Entity Row(bool legacy = false)
        {
            var id = Guid.NewGuid();
            var row = new Entity("new_group_present_weekly_report", id)
            {
                ["new_list_group_present_weekly_report"] = new EntityReference("list", List),
                ["new_sunday_date"] = DateTime.SpecifyKind(DayStart, DateTimeKind.Unspecified),
                ["new_dedupekey"] = legacy ? $"legacy:{id:N}" : Key,
                ["statecode"] = new OptionSetValue(0)
            };
            if (!legacy)
            {
                row["new_weekkey"] = Period.WeekKey;
                row["new_submittedon"] = DateTime.SpecifyKind(Submitted.UtcDateTime, DateTimeKind.Unspecified);
            }
            return row;
        }

        /// <summary>命中或失敗都只借單次 SDK，代理保持零寫入且離開前確定釋放。</summary>
        internal void VerifyReadLease(bool faulted, CancellationToken ct = default)
        {
            maps.Verify(source => source.ReadAsync(Period, Node, ct), Times.Once);
            Manager.Verify(manager => manager.Acquire(ct), Times.Once);
            Lease.Verify(lease => lease.MarkFaulted(), faulted ? Times.Once() : Times.Never());
            Lease.Verify(lease => lease.Dispose(), Times.Once);
            sdk.Verify(service => service.Execute(It.IsAny<WhoAmIRequest>()), Times.Once);
            sdk.Verify(service => service.Retrieve("account", Period.Scope.ChurchId, It.IsAny<ColumnSet>()), Times.Once);
            sdk.Verify(service => service.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
            sdk.VerifyNoOtherCalls();
        }
    }
}
