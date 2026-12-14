/*
檔案整體說明
D365 協作鎖由安全入口建立及回收，本案例僅唯讀借用線 A 當包的把手。
目的與定位：驗收 G4-3 正式 D365 quota ledger adapter 在 goodshepherd20 測試教會的自有資料端寫入、原鍵讀回與精確清理。
主要流程：先讀取核定 g201 F12 清冊並持有 G4-3 測試環境鎖，再驗證固定組織、測試教會唯一有效 Channel 配發及本月已發布月額度；
以正式 D365QuotaLedgerFactory 建立一筆單點數預扣，同一事件重播並核對仍是原列，最後以原事件鍵讀回列、RowVersion CAS 刪除並驗證零殘留。
適用範圍與不變條件：只連 goodshepherd20，只寫本輪建立的 new_quotamonth 或既有列的單調 fence 與本案例自有 new_quotaledger 預扣列；不呼叫 F4、F5、LINE 或銀行，
不建立或清理其他工作包資料。月額度不存在時先以本輪 GUID 建立並讀回，清理帳本後核對標記、版本與無其他預扣才清除此列。缺少 Channel 配發或已發布 schema 時，正式 adapter 在建立列之前拒絕或回傳未就緒。
使用邊界與維護：測試使用 D365 部署憑據的啟動快照與短期 SDK lease，不輸出憑據或教會識別；測試列以新產生的事件雜湊和 retry GUID 限定。
失敗處理與清理：即使 Reserve 回覆遺失，finally 仍以本次唯一事件鍵讀取最多兩列，只有欄位、教會、事件、retry、類型及版本全部吻合才按 RowVersion 刪除，並再次讀回零列；
既有月額度 fence 僅單調前進，不回退，以免破壞其他程序的併發控制。資源順序為釋放 SDK lease、Host provider、組態及測試鎖。
驗證方式：必須透過安全測試入口以 Category=LiveGS2、WP=G4-3 執行；離線 D365QuotaLedgerTests 不替代本實機回執。
*/
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using SpeechMessageProducts.GoodShepherd2.Web.Quota;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;

/// <summary>以正式 quota adapter 實際寫讀一筆自有預扣列，並限制清理只作用於本案例唯一事件。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G4-3")]
public sealed class QuotaLedgerLiveTests(ITestOutputHelper output)
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string Product = "GoodShepherd2";
    private const int ReserveEntryType = 100000000;
    private const int OperationalCategory = 100000000;

    /// <summary>寫入一筆隨機預扣、驗原事件重播仍指向同列，並以 RowVersion CAS 精確清理。</summary>
    [Fact]
    public async Task QuotaLedger_D365ReserveReadbackAndExactCleanup()
    {
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        using var resourceLock = G1ApplicationLiveLock.OpenD365("G4-3");
        Guid tenantId = ReadTenant(common);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        using var services = new ServiceCollection().AddToolUtility(configuration, Product).BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        string eventKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        string operationHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Guid retryId = Guid.NewGuid();
        Guid channelId = Guid.Empty;
        string? channelKey = null;
        QuotaDebit? debit = null;
        bool writeAttempted = false;
        Guid reservationId = Guid.Empty;
        Guid ownedMonth = Guid.Empty;
        string monthKey = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        try
        {
            using (IClientLease lease = manager.Acquire(timeout.Token))
            {
                try
                {
                    VerifyOrganization(lease.Service);
                    VerifyTestTenant(lease.Service, tenantId);
                    (channelId, channelKey) = ResolveUniqueChannel(lease.Service, tenantId);
                    var schema = D365QuotaSchemaCapability.Read(lease.Service, OrganizationId);
                    Assert.True(schema.LedgerReady, string.Join(",", schema.LedgerBlockers));
                    EnsureMonth(lease.Service, tenantId, monthKey, ref ownedMonth);
                    output.WriteLine($"monthCreated={ownedMonth != Guid.Empty} marker={ownedMonth:D}");

                    debit = new QuotaDebit(OrganizationId, Product, tenantId, channelKey, retryId,
                        eventKey, operationHash, MessageCategory.Operational, 1);
                    var ledger = new D365QuotaLedgerFactory(OrganizationId).Create(lease.Service);
                    writeAttempted = true;
                    var first = await ledger.ReserveAsync(debit, timeout.Token);
                    Assert.Equal(QuotaReservationStatus.Reserved, first.Status);
                    Assert.NotEqual(Guid.Empty, first.EntryId);
                    reservationId = first.EntryId;

                    var replay = await ledger.ReserveAsync(debit, timeout.Token);
                    Assert.Equal(QuotaReservationStatus.Reserved, replay.Status);
                    Assert.Equal(first.EntryId, replay.EntryId);
                    Assert.Equal(first.Month, replay.Month);

                    var row = lease.Service.Retrieve("new_quotaledger", first.EntryId,
                        new ColumnSet("new_tenantid", "new_monthkey", "new_entrytype", "new_points", "new_retrykey",
                            "new_eventkey", "new_operationhash", "new_channelid", "new_category", "versionnumber"));
                    AssertReadback(row, debit, channelId, first.Month);
                    output.WriteLine("G4-3 goodshepherd20: reserve=1 replay=original-row readback=matched");
                }
                catch
                {
                    lease.MarkFaulted();
                    throw;
                }
            }
        }
        finally
        {
            if (writeAttempted && debit is not null)
                CleanupOwnedReservation(manager, debit, channelId, reservationId);
            if (ownedMonth != Guid.Empty)
            {
                CleanupMonth(manager, tenantId, monthKey, ownedMonth);
                output.WriteLine("ownedMonthRemaining=0");
            }
            output.WriteLine("ownedReservationRemaining=0");
        }
    }

    /// <summary>從固定交接讀取唯一測試教會主鍵，呼叫者仍須以當次組織與測試旗標確認。</summary>
    internal static Guid ReadTenant(string common)
    {
        using var handoff = File.OpenRead(Path.Combine(common, "evidence", "gs2", "G1-7", "cx008-g201-handoff", "g201.json"));
        Assert.InRange(handoff.Length, 1, 16384);
        using var document = JsonDocument.Parse(handoff);
        var manifest = document.RootElement;
        Assert.True(manifest.GetProperty("organization").GetString() == "goodshepherd20" &&
            manifest.GetProperty("product").GetString() == Product &&
            manifest.GetProperty("code").GetString() == "g201" &&
            manifest.GetProperty("creationOutcome").GetString() == "confirmed");
        return Assert.Single(manifest.GetProperty("records").EnumerateArray(),
            record => record.GetProperty("entity").GetString() == "account").GetProperty("id").GetGuid();
    }

    /// <summary>確認每次 SDK 呼叫都連到核定 goodshepherd20 唯一組織。</summary>
    internal static void VerifyOrganization(IOrganizationService service)
    {
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse response ||
            response.Detail is not { UniqueName: "goodshepherd20" } detail || detail.OrganizationId != OrganizationId)
            throw new InvalidOperationException("G4-3 LiveGS2 organization identity mismatch.");
    }

    /// <summary>用 g201 清冊原主鍵讀回並確認有效測試教會旗標。</summary>
    internal static void VerifyTestTenant(IOrganizationService service, Guid tenantId)
    {
        var tenant = service.Retrieve("account", tenantId,
            new ColumnSet("new_product", "new_istenant", "new_istesttenant", "statecode"));
        if (tenant.Id != tenantId || tenant.GetAttributeValue<string>("new_product") != Product ||
            tenant.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            tenant.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            tenant.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            throw new InvalidOperationException("G4-3 LiveGS2 test church is not active and verified.");
    }

    /// <summary>只接受 g201 唯一有效配發的正式數字 Channel，拒絕分頁或多重候選。</summary>
    private static (Guid ChannelId, string ChannelKey) ResolveUniqueChannel(IOrganizationService service, Guid tenantId)
    {
        var slots = new QueryExpression("new_channelslot")
        {
            ColumnSet = new ColumnSet("new_channel", "new_tenant", "new_slotstatus"),
            TopCount = 101
        };
        slots.Criteria.AddCondition("new_tenant", ConditionOperator.Equal, tenantId);
        slots.Criteria.AddCondition("new_slotstatus", ConditionOperator.Equal, 100000001);
        var rows = service.RetrieveMultiple(slots);
        if (rows.MoreRecords || rows.Entities.Count == 0)
            throw new InvalidOperationException("G4-3 LiveGS2 requires a complete active test-channel assignment readback.");

        var candidates = new List<(Guid Id, string Key)>();
        foreach (var slot in rows.Entities)
        {
            if (slot.GetAttributeValue<EntityReference>("new_tenant")?.Id != tenantId ||
                slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != 100000001 ||
                slot.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: "new_linechannel" } channelRef ||
                channelRef.Id == Guid.Empty)
                continue;
            var channel = service.Retrieve("new_linechannel", channelRef.Id,
                new ColumnSet("new_product", "new_channelid", "new_channelstatus", "statecode"));
            string? key = channel.GetAttributeValue<string>("new_channelid");
            if (channel.Id == channelRef.Id && channel.GetAttributeValue<string>("new_product") == Product &&
                channel.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 &&
                channel.GetAttributeValue<OptionSetValue>("new_channelstatus")?.Value is 100000001 or 100000002 &&
                key is { Length: >= 1 and <= 20 } && key.All(character => character is >= '0' and <= '9'))
                candidates.Add((channel.Id, key));
        }
        var selected = Assert.Single(candidates);
        return selected;
    }

    /// <summary>僅在月鍵查無資料時建立最低測試額度。先保存主鍵，讓回覆遺失仍能依原鍵清理。</summary>
    private static void EnsureMonth(IOrganizationService service, Guid tenantId, string monthKey, ref Guid owned)
    {
        var query = new QueryExpression("new_quotamonth")
        {
            ColumnSet = new ColumnSet("new_quotamonthid", "new_tenantid", "new_monthkey", "new_allowance", "new_quotastatus", "new_fence", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_monthkey", ConditionOperator.Equal, monthKey);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count == 0)
        {
            owned = Guid.NewGuid();
            var row = new Entity("new_quotamonth", owned)
            {
                ["new_name"] = $"GS2-A-{owned:N}", ["new_tenantid"] = new EntityReference("account", tenantId),
                ["new_monthkey"] = monthKey, ["new_allowance"] = 1,
                ["new_quotastatus"] = new OptionSetValue(100000000), ["new_fence"] = "0000000000000000001"
            };
            Assert.Equal(owned, service.Create(row));
            rows = service.RetrieveMultiple(query).Entities;
            Assert.Equal(owned, Assert.Single(rows).Id);
        }
        if (rows.Count != 1 || rows[0].Id == Guid.Empty ||
            rows[0].GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenantId ||
            rows[0].GetAttributeValue<string>("new_monthkey") != monthKey ||
            rows[0].GetAttributeValue<int?>("new_allowance") is null ||
            string.IsNullOrWhiteSpace(rows[0].RowVersion))
            throw new InvalidOperationException("G4-3 LiveGS2 requires one current-month quota row with a RowVersion.");
    }

    /// <summary>獨立租約處理不確定結果。若月列已被其他工作推進或仍有帳本，拒絕刪除以保留外部資料。</summary>
    private static void CleanupMonth(IDataverseConnectionManager manager, Guid tenant, string month, Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var lease = manager.Acquire(timeout.Token);
        try
        {
            var service = lease.Service;
            VerifyOrganization(service);
            VerifyTestTenant(service, tenant);
            var query = new QueryExpression("new_quotamonth")
            {
                ColumnSet = new ColumnSet("new_name", "new_tenantid", "new_monthkey", "new_allowance", "new_quotastatus", "new_fence", "versionnumber"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_quotamonthid", ConditionOperator.Equal, id);
            var row = service.RetrieveMultiple(query).Entities.SingleOrDefault();
            if (row is null) return;
            Assert.Equal(id, row.Id);
            Assert.Equal($"GS2-A-{id:N}", row.GetAttributeValue<string>("new_name"));
            Assert.Equal(tenant, row.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Equal(month, row.GetAttributeValue<string>("new_monthkey"));
            Assert.Equal(1, row.GetAttributeValue<int>("new_allowance"));
            Assert.Equal(100000000, row.GetAttributeValue<OptionSetValue>("new_quotastatus").Value);
            Assert.True(row.GetAttributeValue<string>("new_fence") is "0000000000000000001" or "0000000000000000002");
            Assert.False(string.IsNullOrEmpty(row.RowVersion));
            var ledger = new QueryExpression("new_quotaledger") { TopCount = 1 };
            ledger.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
            ledger.Criteria.AddCondition("new_monthkey", ConditionOperator.Equal, month);
            Assert.Empty(service.RetrieveMultiple(ledger).Entities);
            service.Execute(new DeleteRequest
            {
                Target = new EntityReference(row.LogicalName, id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
            Assert.Empty(service.RetrieveMultiple(query).Entities);
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    /// <summary>只有本案例全部固定識別均相符時，才依原列 RowVersion 刪除並驗證事件鍵歸零。</summary>
    private static void CleanupOwnedReservation(IDataverseConnectionManager manager, QuotaDebit debit,
        Guid channelId, Guid expectedId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using IClientLease lease = manager.Acquire(timeout.Token);
        try
        {
            VerifyOrganization(lease.Service);
            var query = new QueryExpression("new_quotaledger")
            {
                ColumnSet = new ColumnSet("new_tenantid", "new_monthkey", "new_entrytype", "new_points", "new_retrykey",
                    "new_eventkey", "new_operationhash", "new_channelid", "new_category", "versionnumber"),
                TopCount = 2
            };
            query.Criteria.AddCondition("new_eventkey", ConditionOperator.Equal, debit.EventKey);
            query.Criteria.AddCondition("new_entrytype", ConditionOperator.Equal, ReserveEntryType);
            var rows = lease.Service.RetrieveMultiple(query).Entities;
            if (rows.Count > 1) throw new InvalidOperationException("G4-3 cleanup found an ambiguous event key.");
            if (rows.Count == 1)
            {
                var row = rows[0];
                AssertReadback(row, debit, channelId, ReadMonthNumber(row.GetAttributeValue<string>("new_monthkey")));
                if (expectedId != Guid.Empty && row.Id != expectedId)
                    throw new InvalidOperationException("G4-3 cleanup primary key changed after readback.");
                if (string.IsNullOrWhiteSpace(row.RowVersion))
                    throw new InvalidOperationException("G4-3 cleanup row has no RowVersion.");
                lease.Service.Execute(new DeleteRequest
                {
                    Target = new EntityReference("new_quotaledger", row.Id) { RowVersion = row.RowVersion },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
            }
            var remaining = lease.Service.RetrieveMultiple(query).Entities;
            if (remaining.Count != 0) throw new InvalidOperationException("G4-3 cleanup left an owned reservation row.");
            Console.WriteLine($"G4-3 CAS cleanup={(rows.Count == 1 ? 1 : 0)} remaining=0; month fence remains monotonic.");
        }
        catch
        {
            lease.MarkFaulted();
            throw;
        }
    }

    /// <summary>完整比對事件、retry、教會、月份、Channel、類型、點數與操作摘要。</summary>
    private static void AssertReadback(Entity row, QuotaDebit debit, Guid channelId, int month)
    {
        if (row.LogicalName != "new_quotaledger" || row.Id == Guid.Empty ||
            row.GetAttributeValue<EntityReference>("new_tenantid")?.Id != debit.ChurchId ||
            row.GetAttributeValue<string>("new_monthkey") != MonthKey(month) ||
            row.GetAttributeValue<OptionSetValue>("new_entrytype")?.Value != ReserveEntryType ||
            row.GetAttributeValue<int?>("new_points") != debit.Units ||
            row.GetAttributeValue<string>("new_retrykey") != debit.RetryKey.ToString("D", CultureInfo.InvariantCulture) ||
            row.GetAttributeValue<string>("new_eventkey") != debit.EventKey ||
            row.GetAttributeValue<string>("new_operationhash") != debit.OperationHash ||
            row.GetAttributeValue<EntityReference>("new_channelid")?.Id != channelId ||
            row.GetAttributeValue<OptionSetValue>("new_category")?.Value != OperationalCategory ||
            row.Attributes.ContainsKey("new_reservationid"))
            throw new InvalidOperationException("G4-3 LiveGS2 reservation readback did not match its original event.");
    }

    /// <summary>只解析標準台北月份鍵，供清理前再次核對唯一原列。</summary>
    private static int ReadMonthNumber(string? value)
    {
        if (value is not { Length: 7 } || !DateTime.TryParseExact(value + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new InvalidOperationException("G4-3 cleanup month key is invalid.");
        return date.Year * 100 + date.Month;
    }

    /// <summary>將 Core 的 YYYYMM 月份轉成帳本固定 YYYY-MM 主鍵文字。</summary>
    private static string MonthKey(int value) =>
        value is >= 101 and <= 999912 && value % 100 is >= 1 and <= 12
            ? $"{value / 100:D4}-{value % 100:D2}"
            : throw new InvalidOperationException("G4-3 cleanup month number is invalid.");
}
