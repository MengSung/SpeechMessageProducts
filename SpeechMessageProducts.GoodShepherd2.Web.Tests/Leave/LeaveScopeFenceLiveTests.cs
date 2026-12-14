/*
 * 檔案整體說明
 * 目的與定位：CR-A-016 的 goodshepherd20／g201 範圍鎖實機測試，只測新表的十四列同交易版本保護。
 * 主要流程：獨立唯讀案例列出複合鍵 SDK 欄序，不將快照排序視為原始欄序。寫入案例檢查已發布鍵、Lookup 稽核、教會及版本能力，使用隔離測試前綴避免取得實際月份或額度。
 * 由正式受限交易入口建立十四列並做條件更新，再於末筆放入舊版本，核對前十三筆也未改變。
 * 離線以 SDK 原序與逆序分別檢查正式鍵閘門，確保只有原序通過。
 * 使用邊界與維護：不呼叫其他投影、付款、簽核或訊息服務。只證明範圍鎖，不代表 366 日業務交易。
 * 寫入前落地清冊，獨立短租約負責每一階段，故障連線不重用。最後按原鍵、租戶、標記及版本同交易
 * 刪除並讀回零筆，容器及設定在共用鎖釋放前排空。未知回覆不重送，交由清冊精確核對。
 */
using System.ServiceModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Leave;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Quota;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.TestSupport;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Leave;

/// <summary>以合成隔離鍵驗證一筆過期版本足以回滾整批，不能更動其他教會或原有範圍鎖。</summary>
public sealed class LeaveScopeFenceLiveTests
{
    /// <summary>以實機八鍵回執中的三個修正項驗證正式守門。反轉同一組欄位也須拒絕，不以集合相同放行。</summary>
    [Theory]
    [InlineData("new_leavef9receipt", "new_ak_leavef9receipt_approval", "new_f9approvalid,new_tenantid")]
    [InlineData("new_leaveoutbox", "new_ak_leaveoutbox_operation", "new_eventkind,new_operationid,new_target,new_tenantid")]
    [InlineData("new_leavescopefence", "new_ak_leavescopefence_scope", "new_scopekey,new_tenantid")]
    public void DeliveryKey_RequiresExactSdkOrder(string table, string name, string fields)
    {
        var metadata = new EntityMetadata { LogicalName = table };
        var key = new EntityKeyMetadata { LogicalName = name, KeyAttributes = fields.Split(',') };
        typeof(EntityKeyMetadata).GetProperty(nameof(key.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, new[] { key });
        D365LeaveSchema.RequireDeliveryKey(metadata);
        Array.Reverse(key.KeyAttributes);
        Assert.Throws<LeavePersistenceContractException>(() => D365LeaveSchema.RequireDeliveryKey(metadata));
    }

    /// <summary>獨立讀取差勤各複合鍵實際欄序，只保留結構名稱與狀態，不讀業務列也不重跑交易案例。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G3-4-KeyOrder")]
    public void PublishedKeys_RecordSdkOrder()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G3-4-KeyOrder");
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        using var services = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Guid org = new("ec4d281b-bbe7-f111-8cce-00155d007916");
        var keys = GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
        {
            QuotaLedgerLiveTests.VerifyOrganization(sdk);
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            string[] tables = ["new_staffprofile", "new_workschedule", "new_leavetype", "new_leavedetail",
                "new_calendarday", "new_leavef9receipt", "new_leaveoutbox", "new_leavescopefence"];
            foreach (var name in tables)
            {
                limit.Token.ThrowIfCancellationRequested();
                var table = ((RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
                {
                    LogicalName = name, EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                    RetrieveAsIfPublished = false
                })).EntityMetadata;
                Assert.Equal(name, table.LogicalName);
                Assert.NotEmpty(table.Keys);
                foreach (var key in table.Keys)
                {
                    Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
                    Assert.NotEmpty(key.KeyAttributes);
                    result.Add(key.LogicalName, key.KeyAttributes.ToArray());
                }
            }
            return result;
        }, limit.Token);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "evidence", "gs2", "G3-4", "key-order-" + Guid.NewGuid().ToString("N") + ".json");
        T01WebhookProbe.RequireOrdinaryPath(path);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        System.Text.Json.JsonSerializer.Serialize(stream, keys);
        stream.Flush(true);
    }

    /// <summary>末筆故障限平台版本衝突，讀回必須逐一保留原 token 與 RowVersion，清理限本輪原主鍵。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    [Trait("WP", "G3-4-Fence")]
    public void Fence_StaleFinalVersionRollsBackAllFourteen()
    {
        using var handle = G1ApplicationLiveLock.OpenD365("G3-4-Fence");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var tenant = QuotaLedgerLiveTests.ReadTenant(root);
        var config = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var owner = (IDisposable)config;
        using var services = new ServiceCollection().AddToolUtility(config, "GoodShepherd2").BuildServiceProvider();
        var manager = services.GetRequiredService<IDataverseConnectionManager>();
        Guid org = new("ec4d281b-bbe7-f111-8cce-00155d007916");
        const string table = "new_leavescopefence";
        var marker = "GS2A-" + Guid.NewGuid().ToString("N");
        var keys = Enumerable.Range(0, 14).Select(i => FormattableString.Invariant($"{marker}-{i:D2}")).ToArray();
        var ids = keys.Select(k => DeterministicGuid.Create("gs2.leave.scopefence", tenant, k)).ToArray();
        var tokens = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        var folder = Path.Combine(root, "evidence", "gs2", "G3-4", marker);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(4));

        T Use<T>(Func<IOrganizationService, T> action, CancellationToken ct) =>
            GoodShepherd2SchedulingCrmLease.Execute(manager, org, sdk =>
            {
                QuotaLedgerLiveTests.VerifyOrganization(sdk);
                QuotaLedgerLiveTests.VerifyTestTenant(sdk, tenant);
                ct.ThrowIfCancellationRequested();
                return action(sdk);
            }, ct);

        void Save(string file, object value)
        {
            var path = Path.Combine(folder, file);
            T01WebhookProbe.RequireOrdinaryPath(path);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            System.Text.Json.JsonSerializer.Serialize(stream, value);
            stream.Flush(true);
        }

        (Guid Id, string Token, string Version)[] Read(IOrganizationService sdk)
        {
            var query = new QueryExpression(table)
            {
                TopCount = 15,
                ColumnSet = new ColumnSet("new_tenantid", "new_scopekey", "new_name", "new_touchtoken", "versionnumber")
            };
            query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenant);
            var either = query.Criteria.AddFilter(LogicalOperator.Or);
            either.AddCondition(table + "id", ConditionOperator.In, ids.Cast<object>().ToArray());
            either.AddCondition("new_scopekey", ConditionOperator.In, keys.Cast<object>().ToArray());
            var result = sdk.RetrieveMultiple(query);
            Assert.False(result.MoreRecords);
            Assert.True(result.Entities.Count is 0 or 14);
            if (result.Entities.Count == 0) return [];
            return ids.Select((id, i) =>
            {
                var row = Assert.Single(result.Entities, r => r.Id == id);
                Assert.Equal(keys[i], row["new_scopekey"]);
                Assert.Equal(keys[i], row["new_name"]);
                Assert.Equal(new EntityReference("account", tenant), row["new_tenantid"]);
                var token = (string)row["new_touchtoken"];
                Assert.Contains(token, tokens);
                Assert.False(string.IsNullOrWhiteSpace(row.RowVersion));
                return (id, token, row.RowVersion!);
            }).ToArray();
        }

        void Send(OrganizationRequestCollection requests) => Use(sdk =>
        {
            D365LeaveAuthority.ExecuteBoundedTransaction(sdk, requests);
            return true;
        }, limit.Token);

        var creates = new OrganizationRequestCollection();
        for (int i = 0; i < ids.Length; i++)
            creates.Add(new CreateRequest { Target = new Entity(table, ids[i])
            {
                ["new_name"] = keys[i], ["new_tenantid"] = new EntityReference("account", tenant),
                ["new_scopekey"] = keys[i], ["new_touchtoken"] = tokens[0]
            } });

        Use(sdk =>
        {
            var meta = ((RetrieveEntityResponse)sdk.Execute(new RetrieveEntityRequest
            {
                LogicalName = table, EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            })).EntityMetadata;
            Assert.True(meta.IsOptimisticConcurrencyEnabled == true && meta.IsAuditEnabled?.Value == true &&
                meta.OwnershipType == OwnershipTypes.UserOwned);
            var key = Assert.Single(meta.Keys, k => k.LogicalName == "new_ak_leavescopefence_scope");
            Assert.Equal(EntityKeyIndexStatus.Active, key.EntityKeyIndexStatus);
            Assert.True(key.KeyAttributes.Order(StringComparer.Ordinal).ToArray() is ["new_scopekey", "new_tenantid"]);
            Assert.True(Assert.Single(meta.Attributes, a => a.LogicalName == "new_tenantid") is
                LookupAttributeMetadata { IsAuditEnabled.Value: true, Targets: ["account"] });
            Assert.Empty(Read(sdk));
            T01WebhookProbe.RequireOrdinaryPath(folder);
            Directory.CreateDirectory(folder);
            Save("intent.json", new { org, tenant, keys, ids, tokens, sdkKeyOrder = key.KeyAttributes });
            return true;
        }, limit.Token);

        try
        {
            Send(creates);
            var initial = Use(Read, limit.Token);
            Assert.Equal(14, initial.Length);
            Assert.All(initial, r => Assert.Equal(tokens[0], r.Token));
            var updates = new OrganizationRequestCollection();
            foreach (var row in initial)
                updates.Add(new UpdateRequest
                {
                    Target = new Entity(table, row.Id) { RowVersion = row.Version, ["new_touchtoken"] = tokens[1] },
                    ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
            Send(updates);
            var current = Use(Read, limit.Token);
            Assert.Equal(14, current.Length);
            for (int i = 0; i < current.Length; i++)
            {
                Assert.Equal(tokens[1], current[i].Token);
                Assert.NotEqual(initial[i].Version, current[i].Version);
                var patch = ((UpdateRequest)updates[i]).Target;
                patch["new_touchtoken"] = tokens[2];
                if (i != current.Length - 1) patch.RowVersion = current[i].Version;
            }
            var fault = Assert.Throws<FaultException<OrganizationServiceFault>>(() => Send(updates));
            Assert.Equal(-2147088254, fault.Detail.ErrorCode);
            Assert.Equal(current, Use(Read, limit.Token));
            Save("rollback.json", new { rows = current.Select(r => new { r.Id, r.Version }), fault.Detail.ErrorCode });
        }
        finally
        {
            using var drain = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            int removed = Use(sdk =>
            {
                var deletes = new OrganizationRequestCollection();
                foreach (var row in Read(sdk))
                    deletes.Add(new DeleteRequest
                    {
                        Target = new EntityReference(table, row.Id) { RowVersion = row.Version },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    });
                if (deletes.Count != 0) D365LeaveAuthority.ExecuteBoundedTransaction(sdk, deletes);
                Assert.Empty(Read(sdk));
                return deletes.Count;
            }, drain.Token);
            Save("cleanup.json", new { removed, remaining = 0 });
        }
    }
}
