/*
檔案整體說明
目的與定位：G3-3 排班資料層的 LiveGS2 驗收。透過正式 D365ServiceSlotStore 在 goodshepherd20
的 g201 測試教會建立團隊、團員、主日班表、名額、三筆候選與服事歷史，以原主鍵讀回同一班表。
測試依賴：測試用 SDK 僅準備合成職分與三名同名會友、檢查歸屬及清理。模擬時間推進至第二順位逾期，
驗證婉拒與逾期後一分鐘內遞補、同版並行接受只有一位提交者成功。F4、F5、LINE 與手機不在本案範圍。
信任邊界：由安全入口持有跨線鎖，測試核對環境、F12 清冊及教會旗標。每次產生獨立前綴及合成主鍵，
先確認基線為空並持久化意圖。證據只含本輪識別、時間與結果，不記錄任何認證材料。
資源生命週期：測試擁有八分鐘操作期限、組態與 DI 容器。每次 SDK 租約由共用 helper 歸還。
兩個競爭者完全排空後，即使例外也用獨立兩分鐘期限核對原列並反序條件刪除。版次、歸屬或清理結果
無法確認時保留意圖供對帳；讀回零殘留才寫清理回執。G3-3 預設驗證 g201，M4 呼叫端明確注入 g290
驗證器；每一測試教會必須以自己的已確認清冊驗證，禁止跨場次沿用固定教會代碼。最後依序釋放容器及組態。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using SpeechMessageProducts.GoodShepherd2.Web.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;
using SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using ToolUtilityNameSpace.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Service;

/// <summary>只在具名寫入窗口中驗證自有排班六表。用合成三順位及重複提交檢查正式資料層的交易與版本隔離。</summary>
[Trait("Category", "LiveGS2")]
[Trait("WP", "G3-3-Slots")]
public sealed class D365ServiceSlotStoreLiveTests(ITestOutputHelper output)
{
    private const string Package = "G3-3-Slots";
    private const string Product = "GoodShepherd2";
    private static readonly Guid Organization = Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>第一位婉拒、第二位逾時、第三位同版接受兩次。驗收每次遞補的時限、唯一的接受者及原主鍵零殘留。</summary>
    [Fact]
    public async Task LiveGS2_G3_3_Slots_DeclineExpirePromoteConcurrentAcceptAndExactCleanup()
    {
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        Assert.Equal(Package, Environment.GetEnvironmentVariable("GS2_D365_READBACK"));
        var owner = File.ReadAllText(Path.Combine(common, "lanes", "gs2", "test-env-d365.lock"));
        Assert.StartsWith($"lane=B wp={Package} start=", owner, StringComparison.Ordinal);
        Assert.Contains(" purpose=LiveGS2-", owner, StringComparison.Ordinal);

        var church = AttendanceLiveTests.ReadF12Account();
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var sunday = today.AddDays(21 - (int)today.DayOfWeek);
        var draft = new ServiceRosterDraft(church, Guid.NewGuid(), Guid.NewGuid(), sunday,
            "B33S" + Guid.NewGuid().ToString("N"), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var directory = Path.Combine(common, "evidence", "gs2", "G3-3", "slots-live-" + draft.Code);
        Directory.CreateDirectory(directory);
        output.WriteLine($"G3-3 排班證據 {directory}");

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct = deadline.Token;
        var configuration = ApplicationD365LiveTests.OpenConnectionConfiguration();
        using var configurationOwner = (IDisposable)configuration;
        await using var provider = new ServiceCollection().AddToolUtility(configuration, Product)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var manager = provider.GetRequiredService<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions(Product, Organization,
            "Server=127.0.0.1,1;Database=GoodShepherd2TestOnly;Integrated Security=true;Encrypt=true;Connect Timeout=1");
        var store = new D365ServiceSlotStore(manager, deployment);
        Assert.Empty(GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
            service => ReadOwned(service, draft, ct), ct));
        Save(directory, "intent.json", new { Organization, Church = "g201", Draft = draft, Started = DateTimeOffset.UtcNow });
        Exception? failure = null;
        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, Organization, service =>
            {
                AttendanceLiveTests.VerifyTestChurch(service, church, ct);
                CreateFixtures(service, draft);
                return true;
            }, ct);
            var first = store.EnsureDraft(draft, ct);
            Assert.Equal(1, first.Rank);
            Assert.Null(first.AcceptedContactId);
            Assert.Equal(first, store.ReadDraft(draft, ct));
            Assert.Equal(first, store.EnsureDraft(draft, ct));

            var second = Promote(first, ServiceInvitationAction.Decline, first.InvitedAtUtc.AddMinutes(1));
            var third = Promote(second, ServiceInvitationAction.Expire, second.InvitedAtUtc.AddHours(24));
            var acceptance = third.InvitedAtUtc.AddMinutes(1);
            // 兩個工作固定帶相同名額與候選版本；即使 SDK 依序取得租約，後到者也不能再提交。
            Task<bool> AcceptAsync() => Task.Run(() =>
                store.TryTransition(draft, third, ServiceInvitationAction.Accept, acceptance, ct), ct);
            var outcomes = await Task.WhenAll(AcceptAsync(), AcceptAsync());
            Assert.Single(outcomes, applied => applied);
            var final = store.ReadDraft(draft, ct) ?? throw new InvalidOperationException("接受後名額消失。");
            Assert.Equal(draft.ThirdContactId, final.AcceptedContactId);
            Assert.True(final.SlotVersion > third.SlotVersion);
            Assert.True(final.CandidateVersion > third.CandidateVersion);
            var rows = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                service => ReadOwned(service, draft, ct), ct);
            Assert.Equal(12, rows.Count);
            Save(directory, "readback.json", new { first, second, third, acceptance, outcomes, final, Rows = rows.Count });

            ServiceRosterReceipt Promote(ServiceRosterReceipt before, ServiceInvitationAction action, DateTimeOffset at)
            {
                Assert.True(store.TryTransition(draft, before, action, at, ct));
                var next = store.ReadDraft(draft, ct) ?? throw new InvalidOperationException("遞補後名額消失。");
                Assert.Equal(before.Rank + 1, next.Rank);
                Assert.Null(next.AcceptedContactId);
                Assert.True(next.SlotVersion > before.SlotVersion);
                Assert.InRange(next.InvitedAtUtc, at, at.AddMinutes(1));
                return next;
            }
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var count = GoodShepherd2SchedulingCrmLease.Execute(manager, Organization,
                    service => Cleanup(service, draft, cleanup.Token), cleanup.Token);
                Save(directory, "cleanup-readback.json", new
                {
                    Deleted = count, Remaining = 0, Completed = DateTimeOffset.UtcNow, OperationPassed = failure is null
                });
                if (failure is null)
                    Assert.Equal(12, count);
                output.WriteLine($"G3-3 排班條件刪除 {count} 列，原主鍵及前綴讀回零殘留。");
            }
            catch (Exception cleanupFailure) when (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(new AggregateException("排班操作及原鍵清理皆失敗，請沿 intent 對帳。", failure, cleanupFailure));
            }
        }
    }

    /// <summary>在同一交易建立一個獨立職分和三名同名會友，強制後續按 Contact 主鍵選人。結果未知時由外層原鍵查回。</summary>
    internal static void CreateFixtures(IOrganizationService service, ServiceRosterDraft draft)
    {
        var account = new EntityReference("account", draft.ChurchId);
        var requests = new OrganizationRequestCollection
        {
            new CreateRequest
            {
                Target = new Entity("new_servicerole", draft.RoleId)
                {
                    ["new_tenantid"] = account, ["new_code"] = draft.Code, ["new_name"] = draft.Code,
                    ["new_category"] = new OptionSetValue(100000000), ["new_isactive"] = new OptionSetValue(100000001),
                    ["new_requiredcount"] = 1, ["new_aliases"] = "[]", ["new_sortorder"] = 1
                }
            }
        };
        foreach (var id in new[] { draft.ContactId, draft.SecondContactId, draft.ThirdContactId })
        {
            requests.Add(new CreateRequest
            {
                Target = new Entity("contact", id)
                {
                    ["firstname"] = draft.Code, ["lastname"] = "合成服事驗收", ["parentcustomerid"] = account
                }
            });
        }
        Assert.IsType<ExecuteTransactionResponse>(service.Execute(new ExecuteTransactionRequest { Requests = requests }));
    }

    /// <summary>分表查原主鍵或同教會精確標記，雙向拒絕越界主鍵與冒名列。查詢上限比預期多一列以偵測集合膨脹。</summary>
    /// <param name="service">由呼叫端 SDK lease 擁有的單次 D365 服務。</param>
    /// <param name="draft">固定教會、主鍵及本輪名稱前綴的不可變草稿。</param>
    /// <param name="ct">呼叫端持有的有限操作期限。</param>
    /// <param name="verifyChurch">選用的清冊驗證器。未提供時沿用 G3-3 的 g201 驗證；跨包呼叫必須傳入該包的專用代碼驗證器。</param>
    internal static List<Entity> ReadOwned(IOrganizationService service, ServiceRosterDraft draft, CancellationToken ct,
        Action<IOrganizationService, Guid, CancellationToken>? verifyChurch = null)
    {
        (verifyChurch ?? AttendanceLiveTests.VerifyTestChurch)(service, draft.ChurchId, ct);
        var rows = new List<Entity>(12);
        Read("new_slotcandidate", draft.CandidateId, draft.SecondCandidateId, draft.ThirdCandidateId);
        Read("new_servicehistory", draft.HistoryId);
        Read("new_serviceslot", draft.SlotId);
        Read("new_serviceschedule", draft.ScheduleId);
        Read("new_serviceteammember", draft.MemberId);
        Read("new_serviceteam", draft.TeamId);
        Read("new_servicerole", draft.RoleId);
        Read("contact", draft.ContactId, draft.SecondContactId, draft.ThirdContactId);
        return rows;

        void Read(string table, params Guid[] expected)
        {
            ct.ThrowIfCancellationRequested();
            var tenant = table == "contact" ? "parentcustomerid" : "new_tenantid";
            var marker = table == "contact" ? "firstname" : "new_name";
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(tenant, marker, "versionnumber"),
                TopCount = expected.Length + 1,
                Criteria = new FilterExpression(LogicalOperator.Or)
            };
            query.Criteria.AddCondition(table + "id", ConditionOperator.In, expected.Cast<object>().ToArray());
            var tagged = query.Criteria.AddFilter(LogicalOperator.And);
            tagged.AddCondition(tenant, ConditionOperator.Equal, draft.ChurchId);
            tagged.AddCondition(marker, ConditionOperator.Equal, draft.Code);
            var found = service.RetrieveMultiple(query);
            var ids = new HashSet<Guid>(expected);
            if (found.MoreRecords || found.Entities.Count > expected.Length)
                throw new InvalidOperationException($"排班 {table} 原列數量超出本輪上限。");
            foreach (var row in found.Entities)
            {
                if (row.LogicalName != table || !ids.Remove(row.Id) ||
                    row.GetAttributeValue<EntityReference>(tenant) is not { LogicalName: "account", Id: var church } ||
                    church != draft.ChurchId || row.GetAttributeValue<string>(marker) != draft.Code ||
                    !long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
                    version <= 0)
                    throw new InvalidOperationException($"排班 {table} 原主鍵、範圍、標記或版次不符，停止清理。");
                rows.Add(row);
            }
        }
    }

    /// <summary>候選先於名額、團員先於團隊，最後刪除職分與會友。任何列版次衝突使整批回滾，完成後重查八張表。</summary>
    /// <param name="service">由呼叫端 SDK lease 擁有的單次 D365 服務。</param>
    /// <param name="draft">唯一清理授權來源，定義本輪預期主鍵及前綴。</param>
    /// <param name="ct">呼叫端持有的獨立清理期限。</param>
    /// <param name="verifyChurch">必須與讀取階段相同的教會範圍驗證器。</param>
    internal static int Cleanup(IOrganizationService service, ServiceRosterDraft draft, CancellationToken ct,
        Action<IOrganizationService, Guid, CancellationToken>? verifyChurch = null)
    {
        var rows = ReadOwned(service, draft, ct, verifyChurch);
        if (rows.Count == 0)
            return 0;
        var requests = new OrganizationRequestCollection();
        foreach (var row in rows)
        {
            requests.Add(new DeleteRequest
            {
                Target = new EntityReference(row.LogicalName, row.Id) { RowVersion = row.RowVersion },
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }
        ct.ThrowIfCancellationRequested();
        Assert.IsType<ExecuteTransactionResponse>(service.Execute(new ExecuteTransactionRequest { Requests = requests }));
        Assert.Empty(ReadOwned(service, draft, ct, verifyChurch));
        return rows.Count;
    }

    /// <summary>以新檔且同步落盤保存本輪合成資料意圖與回執。檔名固定，寫入失敗直接中止該階段。</summary>
    private static void Save<T>(string directory, string name, T value)
    {
        using var stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value);
        stream.Flush(flushToDisk: true);
    }
}
