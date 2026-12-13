/*
檔案整體說明
目的與定位：以合成 IOrganizationService 驗證 G2-4 D365GreetingCapStore 的原子資料命令。
主要功能與流程：模擬年度意圖／日額度查詢與 ExecuteTransaction，檢查首次日槽建立、既有額度 RowVersion CAS、超額跳過及原年鍵讀回。
使用邊界與維護：測試只操作本機合成 Entity 集合，不載入 D365 manager、測試站、F4 或 LINE。替身將交易內 Create／Update 一次套用，並對每次 RetrieveMultiple 回傳副本，避免測試端和被測程式共用可變 Entity。測試 fixture 只在單一案例內持有資料列，執行結束後由測試方法釋放，不建立任何外部連線或背景工作。
驗證契約：同一筆年意圖 Create 必須和日額度 Create／CAS 同屬一個 ExecuteTransactionRequest；超額只建立 skipped 原意圖，不增加保留數。測試不代表已發布欄鍵、D365 原子行為或 LiveGS2。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Greeting;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Greeting;

/// <summary>保護祝福年意圖與日額度必須以同一個跨程序交易提交的資料契約。</summary>
public sealed class D365GreetingCapStoreTests
{
    private static readonly Guid OrganizationId = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ContactId = Guid.NewGuid();

    /// <summary>首筆有效預約在同一交易建立日槽與原年意圖，回讀原主鍵後才授予 Acquired。</summary>
    [Fact]
    public void ReserveWithService_CreatesAnnualIntentAndDailyCapInOneTransaction()
    {
        var fixture = new DataverseFixture();

        var result = D365GreetingCapStore.ReserveWithService(fixture.Service.Object, Request(maximum: 2));

        var transaction = Assert.Single(fixture.Transactions);
        Assert.Equal(2, transaction.Requests.Count);
        Assert.Contains(transaction.Requests, request => request is CreateRequest { Target.LogicalName: "new_greetinglog" });
        Assert.Contains(transaction.Requests, request => request is CreateRequest { Target.LogicalName: "new_greetingdailycap" });
        Assert.Equal(GreetingReservationState.Acquired, result.State);
        Assert.NotEqual(Guid.Empty, result.Claim.ReservationId);
        Assert.Equal(1, Assert.Single(fixture.DailyRows).GetAttributeValue<int>("new_reservedcount"));
    }

    /// <summary>既有日槽使用原 RowVersion CAS，並與新年意圖 Create 綁在同一交易。</summary>
    [Fact]
    public void ReserveWithService_UpdatesDailyCapWithCompareAndSwapInSameTransaction()
    {
        var fixture = new DataverseFixture();
        fixture.DailyRows.Add(DailyRow(reserved: 0, accepted: 0, maximum: 2, version: "0000000000000000007"));

        var result = D365GreetingCapStore.ReserveWithService(fixture.Service.Object, Request(maximum: 2));

        var transaction = Assert.Single(fixture.Transactions);
        Assert.Equal(2, transaction.Requests.Count);
        var update = Assert.IsType<UpdateRequest>(transaction.Requests.Single(request => request is UpdateRequest));
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal("5", update.Target.RowVersion);
        Assert.Equal(1, Assert.Single(fixture.DailyRows).GetAttributeValue<int>("new_reservedcount"));
        Assert.Equal(GreetingReservationState.Acquired, result.State);
    }

    /// <summary>已達同教會同日上限時保存原年意圖為 skipped，不增加或釋放任何日額度。</summary>
    [Fact]
    public void ReserveWithService_WhenFullCreatesOnlySkippedIntent()
    {
        var fixture = new DataverseFixture();
        fixture.DailyRows.Add(DailyRow(reserved: 0, accepted: 1, maximum: 1, version: "0000000000000000007"));

        var result = D365GreetingCapStore.ReserveWithService(fixture.Service.Object, Request(maximum: 1));

        var transaction = Assert.Single(fixture.Transactions);
        Assert.Single(transaction.Requests);
        var created = Assert.IsType<CreateRequest>(transaction.Requests.Single()).Target;
        Assert.Equal("new_greetinglog", created.LogicalName);
        Assert.Equal(100000004, created.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value);
        Assert.Equal(1, Assert.Single(fixture.DailyRows).GetAttributeValue<int>("new_acceptedcount"));
        Assert.Equal(0, Assert.Single(fixture.DailyRows).GetAttributeValue<int>("new_reservedcount"));
        Assert.Equal(GreetingReservationState.Skipped, result.State);
    }

    /// <summary>同一年度鍵重送只回傳原 claim，不建立第二份年意圖或增加日額度。</summary>
    [Fact]
    public void ReserveWithService_WhenAnnualIntentAlreadyExistsReturnsOriginalWithoutTransaction()
    {
        var fixture = new DataverseFixture();
        var request = Request(maximum: 2);
        var originalId = Guid.NewGuid();
        fixture.AnnualRows.Add(AnnualRow(request, originalId));
        fixture.DailyRows.Add(DailyRow(reserved: 1, accepted: 0, maximum: 2, version: "0000000000000000007"));

        var result = D365GreetingCapStore.ReserveWithService(fixture.Service.Object, request);

        Assert.Empty(fixture.Transactions);
        Assert.Equal(originalId, result.Claim.ReservationId);
        Assert.Equal(GreetingReservationState.Pending, result.State);
        Assert.Equal(1, Assert.Single(fixture.DailyRows).GetAttributeValue<int>("new_reservedcount"));
    }

    /// <summary>驗證 D365 將 UserLocal DateOnly 以 UTC 午夜偏移讀回時仍核對相同台北曆日。</summary>
    [Fact]
    public void ReserveWithService_WhenD365ReturnsTaipeiDateAsUtcAcceptsAnnualAndDailyRows()
    {
        var annualFixture = new DataverseFixture();
        var annualRequest = Request(maximum: 2);
        var annual = AnnualRow(annualRequest, Guid.NewGuid());
        annual["new_localdate"] = ToD365UtcDate(annualRequest.LocalDate);
        annualFixture.AnnualRows.Add(annual);

        var existing = D365GreetingCapStore.ReserveWithService(annualFixture.Service.Object, annualRequest);

        Assert.Equal(GreetingReservationState.Pending, existing.State);
        Assert.Empty(annualFixture.Transactions);

        var dailyFixture = new DataverseFixture();
        var dailyRequest = Request(maximum: 2);
        var daily = DailyRow(reserved: 0, accepted: 0, maximum: 2, version: "0000000000000000007");
        daily["new_localdate"] = ToD365UtcDate(dailyRequest.LocalDate);
        dailyFixture.DailyRows.Add(daily);

        var created = D365GreetingCapStore.ReserveWithService(dailyFixture.Service.Object, dailyRequest);

        Assert.Equal(GreetingReservationState.Acquired, created.State);
        Assert.Equal(1, Assert.Single(dailyFixture.DailyRows).GetAttributeValue<int>("new_reservedcount"));
        Assert.Single(dailyFixture.Transactions);
    }

    /// <summary>重複年意圖即使內容相同也拒絕，不用顯示欄或順序任選一列。</summary>
    [Fact]
    public void ReserveWithService_WhenAnnualKeyReturnsDuplicateRowsFailsClosed()
    {
        var fixture = new DataverseFixture();
        var request = Request(maximum: 2);
        fixture.AnnualRows.Add(AnnualRow(request, Guid.NewGuid()));
        fixture.AnnualRows.Add(AnnualRow(request, Guid.NewGuid()));

        var error = Assert.Throws<InvalidOperationException>(() =>
            D365GreetingCapStore.ReserveWithService(fixture.Service.Object, request));

        Assert.Contains("Active key 出現重複", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Transactions);
    }

    /// <summary>停用年度列不能冒充 Active key，避免重送沿停用資料列重新取得權威。</summary>
    [Fact]
    public void ReserveWithService_WhenAnnualRowIsInactiveFailsClosed()
    {
        var fixture = new DataverseFixture();
        var request = Request(maximum: 2);
        var inactive = AnnualRow(request, Guid.NewGuid());
        inactive["statecode"] = new OptionSetValue(1);
        fixture.AnnualRows.Add(inactive);

        var error = Assert.Throws<InvalidOperationException>(() =>
            D365GreetingCapStore.ReserveWithService(fixture.Service.Object, request));

        Assert.Contains("鍵、RowVersion 或範圍不符", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Transactions);
    }

    /// <summary>停用日額度列不能被用來計算同教會同日的保留數或上限。</summary>
    [Fact]
    public void ReserveWithService_WhenDailyRowIsInactiveFailsClosed()
    {
        var fixture = new DataverseFixture();
        var inactive = DailyRow(reserved: 0, accepted: 0, maximum: 2, version: "0000000000000000007");
        inactive["statecode"] = new OptionSetValue(1);
        fixture.DailyRows.Add(inactive);

        var error = Assert.Throws<InvalidOperationException>(() =>
            D365GreetingCapStore.ReserveWithService(fixture.Service.Object, Request(maximum: 2)));

        Assert.Contains("日額度列的教會、曆日或版本不符", error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Transactions);
    }

    /// <summary>接受回執以原年列與日額度 RowVersion CAS 同時結算，不會只更新其中一表。</summary>
    [Fact]
    public void CompleteWithService_UpdatesAnnualStateAndDailyCountsInOneCasTransaction()
    {
        var fixture = new DataverseFixture();
        var request = Request(maximum: 2);
        var claimId = Guid.NewGuid();
        fixture.AnnualRows.Add(AnnualRow(request, claimId));
        fixture.DailyRows.Add(DailyRow(reserved: 1, accepted: 0, maximum: 2, version: "0000000000000000007"));
        var claim = new GreetingClaim(request.Intent, claimId, request.LocalDate, request.CardCode);

        D365GreetingCapStore.CompleteWithService(fixture.Service.Object, claim, GreetingDeliveryOutcome.Accepted);

        var transaction = Assert.Single(fixture.Transactions);
        Assert.Equal(2, transaction.Requests.Count);
        Assert.All(transaction.Requests, command =>
        {
            var update = Assert.IsType<UpdateRequest>(command);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        });
        var annual = Assert.Single(fixture.AnnualRows);
        Assert.Equal(100000001, annual.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value);
        Assert.Equal(100000001, annual.GetAttributeValue<OptionSetValue>("new_result")?.Value);
        var daily = Assert.Single(fixture.DailyRows);
        Assert.Equal(0, daily.GetAttributeValue<int>("new_reservedcount"));
        Assert.Equal(1, daily.GetAttributeValue<int>("new_acceptedcount"));
    }

    /// <summary>Unknown 是尚未確定結果，不查詢或修改年列與額度，也不借用 SDK 租約。</summary>
    [Fact]
    public async Task CompleteAsync_WhenOutcomeIsUnknownLeavesDataUnchangedAndDoesNotReadSchema()
    {
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        var deployment = new SchedulingOptions("GoodShepherd2", OrganizationId,
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");
        var store = new D365GreetingCapStore(manager.Object, deployment);
        var request = Request(maximum: 2);
        var claim = new GreetingClaim(request.Intent, Guid.NewGuid(), request.LocalDate, request.CardCode);
        using var cancellation = new CancellationTokenSource();

        await store.CompleteAsync(claim, GreetingDeliveryOutcome.Unknown, cancellation.Token);

        manager.VerifyNoOtherCalls();
    }

    /// <summary>為每個測試建構固定組織與可重放年意圖，日期採 Unspecified 台北曆日。</summary>
    private static GreetingReserveRequest Request(int maximum) => new(
        new GreetingIntent(new GreetingScope(OrganizationId, TenantId), ContactId,
            GreetingEventKind.Birthday, 2026),
        new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Unspecified), "card-2026-a", maximum, 7);

    /// <summary>模擬 Dataverse 將台北 UserLocal 日期轉成 UTC 前一日十六時的 SDK 回傳形狀。</summary>
    private static DateTime ToD365UtcDate(DateTime taipeiDate) =>
        DateTime.SpecifyKind(taipeiDate.AddHours(-8), DateTimeKind.Utc);

    /// <summary>建立合成日額度原列，包含更新必要的穩定主鍵、原 RowVersion 與 D19 政策版次。</summary>
    private static Entity DailyRow(int reserved, int accepted, int maximum, string version) => new("new_greetingdailycap", Guid.NewGuid())
    {
        RowVersion = "5",
        ["new_tenantid"] = new EntityReference("account", TenantId),
        ["new_localdate"] = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Unspecified),
        ["new_reservedcount"] = reserved,
        ["new_acceptedcount"] = accepted,
        ["new_maximumcount"] = maximum,
        ["new_policyversion"] = version,
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>建立同年鍵與 operation id 完整吻合的 Pending 合成列。</summary>
    private static Entity AnnualRow(GreetingReserveRequest request, Guid id) => new("new_greetinglog", id)
    {
        RowVersion = "3",
        ["new_tenantid"] = new EntityReference("account", TenantId),
        ["new_contactid"] = new EntityReference("contact", ContactId),
        ["new_eventtype"] = new OptionSetValue((int)request.Intent.Kind),
        ["new_year"] = request.Intent.Year,
        ["new_cardcode"] = request.CardCode,
        ["new_deliveryoperationid"] = request.Intent.GetRetryKey().ToString("D"),
        ["new_deliverystate"] = new OptionSetValue(100000000),
        ["new_result"] = new OptionSetValue(100000000),
        ["new_localdate"] = request.LocalDate,
        ["new_policyversion"] = request.PolicyVersion.ToString("D19", System.Globalization.CultureInfo.InvariantCulture),
        ["statecode"] = new OptionSetValue(0)
    };

    /// <summary>管理合成資料表副本及交易紀錄；每個交易原子套用，只有受測方法要求時才發布回讀列。</summary>
    private sealed class DataverseFixture
    {
        internal DataverseFixture()
        {
            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            Service.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(query =>
                {
                    var name = Assert.IsType<QueryExpression>(query).EntityName;
                    var rows = name == "new_greetinglog" ? AnnualRows : name == "new_greetingdailycap" ? DailyRows : [];
                    return new EntityCollection(rows.Select(Clone).ToList());
                });
            Service.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(request =>
                {
                    var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
                    Transactions.Add(transaction);
                    foreach (var command in transaction.Requests)
                    {
                        if (command is CreateRequest create)
                        {
                            create.Target.Id = Guid.NewGuid();
                            create.Target.RowVersion = "1";
                            Rows(create.Target.LogicalName).Add(Clone(create.Target));
                        }
                        else if (command is UpdateRequest update)
                        {
                            var table = Rows(update.Target.LogicalName);
                            var current = Assert.Single(table.Where(row => row.Id == update.Target.Id));
                            Assert.Equal(current.RowVersion, update.Target.RowVersion);
                            foreach (var attribute in update.Target.Attributes)
                                current[attribute.Key] = attribute.Value;
                            current.RowVersion = "6";
                        }
                        else
                        {
                            throw new InvalidOperationException("Unexpected synthetic Greeting transaction request.");
                        }
                    }
                    return new ExecuteTransactionResponse();
                });
        }

        internal Mock<IOrganizationService> Service { get; }
        internal List<Entity> AnnualRows { get; } = [];
        internal List<Entity> DailyRows { get; } = [];
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];

        /// <summary>依固定表名回傳 fixture 擁有的合成集合，未知表直接拒絕。</summary>
        private List<Entity> Rows(string table) => table switch
        {
            "new_greetinglog" => AnnualRows,
            "new_greetingdailycap" => DailyRows,
            _ => throw new InvalidOperationException("Unexpected synthetic Greeting table.")
        };

        /// <summary>深複製 Entity 屬性集合，避免受測程式改動 fixture 的已讀快照。</summary>
        private static Entity Clone(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var pair in source.Attributes)
                copy[pair.Key] = pair.Value switch
                {
                    EntityReference reference => new EntityReference(reference.LogicalName, reference.Id),
                    OptionSetValue option => new OptionSetValue(option.Value),
                    _ => pair.Value
                };
            return copy;
        }
    }
}
