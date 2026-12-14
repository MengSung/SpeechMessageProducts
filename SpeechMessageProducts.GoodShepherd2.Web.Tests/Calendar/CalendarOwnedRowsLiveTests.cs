/*
檔案整體說明
目的與定位：驗證 G3-1 正式 Calendar event 與 blocked-date adapters 能在 goodshepherd20／F12 g201 寫入、讀回及精確清理自有列。
主要流程：先確認安全入口鎖、G1-7 清冊及 g201，再建立帶隨機標記的合成 Contact。測試專用 fence 僅讀回該本輪 Contact，
並以 RowVersion 條件更新同一列，讓正式 writer 將其與本包投影放進同一 ExecuteTransactionRequest；接著用正式 adapter 建立事件及封鎖日、
沿正式原鍵重送並核對 AlreadyApplied，最後只刪除來源 ID、教會、Contact 與隨機主鍵全部吻合的本輪列，讀回零殘留。
使用邊界與維護：測試 fence 是本檔私有、僅 LiveGS2 測試可建立的合成原來源；產品 Host 不註冊它，不能作為正式授權替代。
正式來源／受眾撤權及 F4/F5 同交易權威仍由產品介面 fail closed，跨包流程依第二輪驗收。Contact 僅保存本輪隨機姓氏與 g201 父教會，
沒有真人資料、LINE 傳送或跨請求快取。三分鐘取消期限涵蓋測試，D365 lease 由共用 helper 擁有並在每次同步呼叫返回時 Dispose。
未知或失敗結果保留不含秘密的 intent 及隨機原鍵供對帳；finally 只按已核對的主鍵與本輪標記刪除，清理失敗會使測試失敗並留下證據。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Localization;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Calendar;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Calendar;

/// <summary>
/// 驗證 G3-1 的正式事件與封鎖日 adapter 在 goodshepherd20／F12 g201 範圍內建立本包資料列、沿原鍵讀回與重播，並精確清理。
/// 測試不呼叫 LINE、F4 或 F5，且產品 Host 不會註冊本類別使用的合成來源 fence，因此本案例不能替代正式來源授權或跨包派送驗收。
/// </summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G3-1")]
public sealed class CalendarOwnedRowsLiveTests(ITestOutputHelper output)
{
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly JsonSerializerOptions EvidenceJsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// 以真正 D365 adapters 驗證事件及封鎖日的建立、完整範圍讀回、同鍵冪等重播與本輪資料清理。
    /// </summary>
    /// <remarks>
    /// 測試先核對安全入口持有的組織鎖與 F12 g201 清冊，再以隨機 Contact、來源 GUID 及投影主鍵隔離本輪資料。
    /// 私有 fence 只把已驗證的本輪 Contact RowVersion CAS 與正式投影放入同一 ExecuteTransaction，不授權產品 Host 或其他使用者。
    /// 每次 CRM lease 由共用 helper 在同步委派返回時釋放，整體操作限時三分鐘；finally 依主鍵及所有權欄位逐筆清理並讀回零殘留。
    /// 若業務操作與清理都失敗，保留原始 intent 路徑並同時回報兩個錯誤，供人工對帳，不能將未知結果當成成功。
    /// </remarks>
    [Fact]
    public async Task EventAndBlockedDate_OfficialAdaptersWriteReadReplayAndCleanupOwnRows()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var lockPath = Path.Combine(common, "lanes", "gs2", "test-env-d365.lock");
        var lockOwner = File.ReadAllText(lockPath);
        Assert.Equal("G3-1", Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        Assert.StartsWith("lane=B wp=G3-1 start=", lockOwner, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", lockOwner, StringComparison.Ordinal);

        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(common, "evidence", "gs2", "G1-7",
            "cx008-g201-handoff", "g201.json")));
        var root = manifest.RootElement;
        Assert.Equal("goodshepherd20", root.GetProperty("organization").GetString());
        Assert.Equal("GoodShepherd2", root.GetProperty("product").GetString());
        Assert.Equal("g201", root.GetProperty("code").GetString());
        Assert.Equal("confirmed", root.GetProperty("creationOutcome").GetString());
        var church = root.GetProperty("records").EnumerateArray().Single(item =>
            item.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, church);

        var runId = Guid.NewGuid();
        var marker = "GS2B-G31-" + runId.ToString("N", CultureInfo.InvariantCulture);
        var contactId = Guid.NewGuid();
        var eventSourceId = Guid.NewGuid();
        var blockedSourceId = Guid.NewGuid();
        var contact = new Entity("contact", contactId)
        {
            ["lastname"] = marker,
            ["parentcustomerid"] = new EntityReference("account", church)
        };
        var scope = new CalendarScope(Organization, church, contactId, "Asia/Taipei");
        var eventChange = CreateEventChange(scope, eventSourceId, marker);
        var blockedChange = new BlockedDateChange(scope, new CalendarSource(CalendarSourceKind.Manual, blockedSourceId),
            new ChurchDate(2026, 12, 16), new ChurchDate(2026, 12, 17), 1, true);
        var eventRowId = eventChange.GetEventId();
        var blockedRowId = blockedChange.GetBlockedDateId();
        var evidenceDirectory = Path.Combine(common, "evidence", "gs2", "G3-1",
            $"owned-rows-live-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{runId:N}");
        Directory.CreateDirectory(evidenceDirectory);
        var intentPath = Path.Combine(evidenceDirectory, "intent.json");
        var receiptPath = Path.Combine(evidenceDirectory, "readback.json");
        var cleanupPath = Path.Combine(evidenceDirectory, "cleanup-readback.json");
        File.WriteAllText(intentPath, JsonSerializer.Serialize(new
        {
            recordedAtUtc = DateTimeOffset.UtcNow,
            organization = Organization,
            church,
            runId,
            marker,
            contactId,
            eventSourceId,
            eventRowId,
            blockedSourceId,
            blockedRowId
        }, EvidenceJsonOptions));

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var settings = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, "GoodShepherd2")
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions("GoodShepherd2", Organization,
            "Server=live-gs2.invalid;Database=unused;Encrypt=True;TrustServerCertificate=False;");
        var clock = new ChurchClock();
        var fence = new TestOnlyContactFence(marker, church);
        var eventWriter = new D365CalendarEventWriter(manager, deployment, clock, fence);
        var blockedWriter = new D365BlockedDateWriter(manager, deployment, fence);
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        CalendarWriteReceipt? eventReceipt = null;
        CalendarWriteReceipt? blockedReceipt = null;
        CalendarWriteReceipt? eventReplay = null;
        CalendarWriteReceipt? blockedReplay = null;

        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
            {
                VerifyChurch(sdk, church, deadline.Token);
                Assert.Empty(sdk.RetrieveMultiple(OwnedQuery("contact", "contactid", contactId,
                    new ColumnSet("lastname"))).Entities);
                sdk.Create(contact);
                var created = sdk.Retrieve("contact", contactId, new ColumnSet("lastname", "parentcustomerid"));
                Assert.Equal(marker, created.GetAttributeValue<string>("lastname"));
                AssertLink(created, "parentcustomerid", "account", church);
                return true;
            }, deadline.Token);

            eventReceipt = await eventWriter.ApplyAsync(eventChange, deadline.Token);
            Assert.Equal(CalendarWriteOutcome.Applied, eventReceipt.Value.Outcome);
            eventReplay = await eventWriter.ApplyAsync(eventChange, deadline.Token);
            Assert.Equal(CalendarWriteOutcome.AlreadyApplied, eventReplay.Value.Outcome);
            Assert.Equal(eventReceipt.Value.Id, eventReplay.Value.Id);

            blockedReceipt = await blockedWriter.ApplyAsync(blockedChange, deadline.Token);
            Assert.Equal(CalendarWriteOutcome.Applied, blockedReceipt.Value.Outcome);
            blockedReplay = await blockedWriter.ApplyAsync(blockedChange, deadline.Token);
            Assert.Equal(CalendarWriteOutcome.AlreadyApplied, blockedReplay.Value.Outcome);
            Assert.Equal(blockedReceipt.Value.Id, blockedReplay.Value.Id);

            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
            {
                var eventRow = ReadExactlyOne(sdk, "new_calendarevent", eventRowId);
                AssertOwnedEvent(eventRow, scope, eventSourceId, marker);
                var blockedRow = ReadExactlyOne(sdk, "new_blockeddate", blockedRowId);
                AssertOwnedBlockedDate(blockedRow, scope, blockedSourceId);
                File.WriteAllText(receiptPath, JsonSerializer.Serialize(new
                {
                    recordedAtUtc = DateTimeOffset.UtcNow,
                    organization = Organization,
                    church,
                    contactId,
                    calendarEvent = new { id = eventRow.Id, sourceId = eventSourceId, outcome = eventReceipt.Value.Outcome.ToString(), replay = eventReplay.Value.Outcome.ToString() },
                    blockedDate = new { id = blockedRow.Id, sourceId = blockedSourceId, outcome = blockedReceipt.Value.Outcome.ToString(), replay = blockedReplay.Value.Outcome.ToString() }
                }, EvidenceJsonOptions));
                return true;
            }, deadline.Token);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }
        finally
        {
            try
            {
                GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, sdk =>
                {
                    VerifyChurch(sdk, church, CancellationToken.None);
                    CleanupIfOwned(sdk, "new_calendarevent", "new_calendareventid",
                        eventRowId,
                        row => IsOwnedEvent(row, scope, eventSourceId, marker));
                    CleanupIfOwned(sdk, "new_blockeddate", "new_blockeddateid",
                        blockedRowId,
                        row => IsOwnedBlockedDate(row, scope, blockedSourceId));
                    var existingContact = ReadOptional(sdk, "contact", "contactid", contactId);
                    if (existingContact is not null)
                    {
                        Assert.Equal(marker, existingContact.GetAttributeValue<string>("lastname"));
                        AssertLink(existingContact, "parentcustomerid", "account", church);
                        sdk.Execute(new DeleteRequest { Target = existingContact.ToEntityReference() });
                    }
                    Assert.Empty(ReadRows(sdk, "new_calendarevent", "new_calendareventid",
                        eventRowId));
                    Assert.Empty(ReadRows(sdk, "new_blockeddate", "new_blockeddateid",
                        blockedRowId));
                    Assert.Empty(ReadRows(sdk, "contact", "contactid", contactId));
                    File.WriteAllText(cleanupPath, JsonSerializer.Serialize(new
                    {
                        recordedAtUtc = DateTimeOffset.UtcNow,
                        organization = Organization,
                        church,
                        runId,
                        deletedExactIds = new[] { contactId, eventReceipt?.Id ?? Guid.Empty, blockedReceipt?.Id ?? Guid.Empty },
                        remaining = 0
                    }, EvidenceJsonOptions));
                    return true;
                }, CancellationToken.None);
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
            }
        }

        if (operationFailure is not null && cleanupFailure is not null)
            throw new AggregateException("G3-1 LiveGS2 操作與本輪精確清理皆失敗，需依 intent.json 對帳。", operationFailure, cleanupFailure);
        if (cleanupFailure is not null)
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        if (operationFailure is not null)
            ExceptionDispatchInfo.Capture(operationFailure).Throw();

        output.WriteLine("G3-1 自有正式 adapters：事件與封鎖日皆寫入、原鍵重送不增列、精確清理後零殘留。");
        output.WriteLine("Intent: " + intentPath);
        output.WriteLine("Readback: " + receiptPath);
        output.WriteLine("Cleanup: " + cleanupPath);
    }

    /// <summary>建立只含本輪標記的個人事件，不帶真人資料、Channel 或通知資料。</summary>
    private static CalendarEventChange CreateEventChange(CalendarScope scope, Guid sourceId, string marker) =>
        new(scope, new CalendarSource(CalendarSourceKind.Manual, sourceId), CalendarEventType.Personal,
            CalendarAudience.Self, marker,
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 16, 10, 0, 0), scope.IanaTimeZoneId),
            new LocalDateTimeOfChurch(new DateTime(2026, 12, 16, 10, 30, 0), scope.IanaTimeZoneId),
            1, CalendarEventStatus.Scheduled);

    /// <summary>驗證核定 g201 身分與教會代碼，不以 caller 提供的名稱替代 F12 清冊。</summary>
    private static void VerifyChurch(IOrganizationService sdk, Guid church, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var organization = sdk.Execute(new WhoAmIRequest()) as WhoAmIResponse;
        Assert.Equal(Organization, organization?.Results["OrganizationId"]);
        var row = sdk.Retrieve("account", church, new ColumnSet("new_tenantcode"));
        Assert.Equal("g201", row.GetAttributeValue<string>("new_tenantcode"));
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>只允許讀回原主鍵所指的一列，重複或不存在皆不會被轉成寬鬆的成功結果。</summary>
    private static Entity ReadExactlyOne(IOrganizationService sdk, string table, Guid id)
    {
        var rows = ReadRows(sdk, table, table + "id", id);
        return Assert.Single(rows);
    }

    /// <summary>以最多兩列查詢精確主鍵，讓重複 ID 明確失敗。</summary>
    private static List<Entity> ReadRows(IOrganizationService sdk, string table, string idField, Guid id)
    {
        var query = OwnedQuery(table, idField, id, new ColumnSet(true));
        var result = sdk.RetrieveMultiple(query);
        Assert.False(result.MoreRecords);
        Assert.InRange(result.Entities.Count, 0, 1);
        return result.Entities.ToList();
    }

    /// <summary>只以已知的本輪實體主鍵尋找清理目標。</summary>
    private static QueryExpression OwnedQuery(string table, string idField, Guid id, ColumnSet columns)
    {
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = columns };
        query.Criteria.AddCondition(idField, ConditionOperator.Equal, id);
        return query;
    }

    /// <summary>先核對來源、租戶、Contact 與本輪標記，再刪除精確主鍵。</summary>
    private static void CleanupIfOwned(IOrganizationService sdk, string table, string idField, Guid id,
        Func<Entity, bool> owns)
    {
        var row = ReadOptional(sdk, table, idField, id);
        if (row is null)
            return;
        if (!owns(row))
            throw new InvalidOperationException("G3-1 清理主鍵讀回不屬於本輪，拒絕刪除。" + table);
        sdk.Execute(new DeleteRequest { Target = row.ToEntityReference() });
    }

    /// <summary>讀取 0 或 1 筆精確主鍵，不做替代鍵掃描或名稱比對。</summary>
    private static Entity? ReadOptional(IOrganizationService sdk, string table, string idField, Guid id)
    {
        var rows = ReadRows(sdk, table, idField, id);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>確認 D365 Lookup 的邏輯表與主鍵均相符，顯示名稱不參與資料身分判定。</summary>
    private static void AssertLink(Entity row, string field, string table, Guid id)
    {
        var reference = Assert.IsType<EntityReference>(row[field]);
        Assert.Equal(table, reference.LogicalName);
        Assert.Equal(id, reference.Id);
    }

    /// <summary>事件列只有同組織、同教會、同 Contact、來源 GUID 和隨機名稱都相符才是本輪資料。</summary>
    private static bool IsOwnedEvent(Entity row, CalendarScope scope, Guid sourceId, string marker) =>
        row.LogicalName == "new_calendarevent" && row.GetAttributeValue<string>("new_sourceid") == sourceId.ToString("D") &&
        row.GetAttributeValue<string>("new_name") == marker && IsLink(row, "new_tenantid", "account", scope.ChurchId) &&
        IsLink(row, "new_contactid", "contact", scope.ContactId);

    /// <summary>封鎖日列只有同組織、同教會、同 Contact 與來源 GUID 都相符才是本輪資料。</summary>
    private static bool IsOwnedBlockedDate(Entity row, CalendarScope scope, Guid sourceId) =>
        row.LogicalName == "new_blockeddate" && row.GetAttributeValue<string>("new_sourceid") == sourceId.ToString("D") &&
        IsLink(row, "new_tenantid", "account", scope.ChurchId) && IsLink(row, "new_contactid", "contact", scope.ContactId);

    /// <summary>讀回事件後以穩定資料庫 ID 及完整範圍作決定性斷言。</summary>
    private static void AssertOwnedEvent(Entity row, CalendarScope scope, Guid sourceId, string marker) =>
        Assert.True(IsOwnedEvent(row, scope, sourceId, marker), "事件列來源、租戶、Contact 或標記不符。");

    /// <summary>讀回封鎖日後以穩定資料庫 ID 及完整範圍作決定性斷言。</summary>
    private static void AssertOwnedBlockedDate(Entity row, CalendarScope scope, Guid sourceId) =>
        Assert.True(IsOwnedBlockedDate(row, scope, sourceId), "封鎖日列來源、租戶或 Contact 不符。");

    /// <summary>依 Lookup 表名與 GUID 比對，不採用 Contact 或教會顯示名稱。</summary>
    private static bool IsLink(Entity row, string field, string table, Guid id) =>
        row.GetAttributeValue<EntityReference>(field) is { } reference && reference.LogicalName == table && reference.Id == id;

    /// <summary>LiveGS2 專用合成來源 fence，只將本輪 Contact 同值更新與正式投影放進同一原子交易。</summary>
    private sealed class TestOnlyContactFence(string marker, Guid church) : ICalendarProjectionCommitFence
    {
        /// <summary>在 writer 已核對的單一 SDK lease 中重驗 Contact 標記與教會並準備 RowVersion CAS。</summary>
        public IReadOnlyList<OrganizationRequest>? PrepareEvent(IOrganizationService sdk, CalendarEventChange change,
            CancellationToken ct) => Prepare(sdk, change.Scope, ct);

        /// <summary>封鎖日同樣只能使用同一個本輪 Contact 的 RowVersion 條件。</summary>
        public IReadOnlyList<OrganizationRequest>? PrepareBlockedDate(IOrganizationService sdk, BlockedDateChange change,
            CancellationToken ct) => Prepare(sdk, change.Scope, ct);

        /// <summary>拒絕任何非本輪 Contact 或非 g201 範圍，並以原生版本把測試授權綁入交易。</summary>
        private IReadOnlyList<OrganizationRequest>? Prepare(IOrganizationService sdk, CalendarScope scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (scope.OrganizationId != Organization || scope.ChurchId != church || scope.ContactId == Guid.Empty)
                return null;
            var source = sdk.Retrieve("contact", scope.ContactId, new ColumnSet("lastname", "parentcustomerid", "versionnumber"));
            ct.ThrowIfCancellationRequested();
            if (source.GetAttributeValue<string>("lastname") != marker ||
                !IsLink(source, "parentcustomerid", "account", church))
                return null;
            var version = source.RowVersion;
            if (version is null && source.GetAttributeValue<long>("versionnumber") > 0)
                version = source.GetAttributeValue<long>("versionnumber").ToString(CultureInfo.InvariantCulture);
            if (!long.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
                return null;
            var guard = new Entity("contact", source.Id) { ["lastname"] = marker, RowVersion = version };
            return [new UpdateRequest { Target = guard, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }];
        }
    }
}
