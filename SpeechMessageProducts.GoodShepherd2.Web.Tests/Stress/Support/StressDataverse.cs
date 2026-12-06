/*
檔案整體說明
目的與定位：G5-1 離線壓力的 SDK 邊界替身。用一個明確測試組織、二十個分離
Account／Contact／Slot 及同一 Channel，支援真正 F6 resolver 與 F5 membership／send record。
主要功能與流程：每次依查詢條件投影新的 Entity。送信紀錄以模擬替代鍵及 RowVersion 邊界
在本機原子建立與完成，刻意讓錯誤租戶的合成 Contact 被產品拒絕。
使用邊界與維護：每案最多 60 個固定送信紀錄，沒有真正 D365、SQL、憑證或背景資源。
各 SDK 租約由 F11 觀測 owner 當案借入，釋放時精確計數。必須排空全部借入後才清除字典；
任何未知查詢、錯誤版本、非本試驗位置都會失敗，避免合成資料掩蓋實際產品路由。
*/
using System.Globalization;
using System.ServiceModel;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Stress.Support;

/// <summary>各自擁有穩定合成資料的單教會，空間與測試環境 F12 無任何對應。</summary>
/// <param name="ChurchId">固定教會 GUID。</param>
/// <param name="ContactId">此 Account 的獨立 Contact GUID。</param>
/// <param name="SlotId">此 Account 的獨立 Channel Slot GUID。</param>
/// <param name="LineId">可被既有 LINE wire 驗證的合成識別。</param>
/// <param name="Brand">既有 F5 Authoritative Sender 的合成名稱。</param>
/// <param name="Marker">此教會單案操作用的固定去識別事件內容。</param>
internal sealed record StressChurch(Guid ChurchId, Guid ContactId, Guid SlotId, string LineId, string Brand, string Marker)
{
    /// <summary>單案 ID token 由此精確資源演算，不用真 LINE token。</summary>
    internal string LiffToken => "gs2-local-" + Marker;
}

/// <summary>在 F11 原有觀測租約之下服務 SDK 呼叫，所有資料純屬本試驗。</summary>
internal sealed class StressDataverse
{
    private const int MaxRecords = 60;
    private const int Yes = 100000001;
    private const string RecordTable = "new_sendrecord";
    private readonly object gate = new();
    private readonly Dictionary<Guid, Entity> records = new();
    private readonly Dictionary<string, Guid> batchIds = new(StringComparer.Ordinal);
    private readonly Mock<IOrganizationService> sdk = new(MockBehavior.Strict);
    private readonly Dictionary<Guid, StressChurch> byChurch;
    private readonly Dictionary<Guid, StressChurch> bySlot;
    private int acquires;
    private int releases;

    /// <summary>合成組織識別供產品 WhoAmI 檢查。</summary>
    internal Guid Organization { get; } = Guid.NewGuid();
    /// <summary>同一個正式樣本 Channel GUID，同時用於 F5 與配額。</summary>
    internal Guid ChannelId { get; } = Guid.NewGuid();
    /// <summary>注入真 Product DI 的合成資料端。</summary>
    internal IDataverseConnectionManager Manager { get; }
    /// <summary>獨立的二十個教會純值，讀取不回傳 SDK 參照。</summary>
    internal IReadOnlyList<StressChurch> Churches { get; }
    /// <summary>累計成功借入的合成 SDK 租約。</summary>
    internal int Acquires => Volatile.Read(ref acquires);
    /// <summary>累計已唯一歸還的合成 SDK 租約。</summary>
    internal int Releases => Volatile.Read(ref releases);
    /// <summary>資料端已保留的本次送信紀錄數。</summary>
    internal int RecordCount { get { lock (gate) return records.Count; } }
    /// <summary>HTTP 取消後仍保留不確定狀態，不能用換鍵重新送。</summary>
    internal int Uncertain
    {
        get
        {
            lock (gate) return records.Values.Count(row =>
                row.GetAttributeValue<OptionSetValue>("new_result")?.Value == (int)SendRecordOutcome.Uncertain);
        }
    }

    /// <summary>用與正式 Adapter 相同的 SDK 契約建立短命替身，不替產品做權威判斷。</summary>
    internal StressDataverse()
    {
        Churches = Array.AsReadOnly(Enumerable.Range(50, 20).Select(index => new StressChurch(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "U" + index.ToString("x32", CultureInfo.InvariantCulture),
            FormattableString.Invariant($"教會{index:000}"), FormattableString.Invariant($"g{index:000}"))).ToArray());
        byChurch = Churches.ToDictionary(church => church.ChurchId);
        bySlot = Churches.ToDictionary(church => church.SlotId);

        var metadata = new EntityMetadata { LogicalName = RecordTable };
        metadata.GetType().GetProperty("IsOptimisticConcurrencyEnabled")!.SetValue(metadata, true);
        var key = new EntityKeyMetadata { LogicalName = "new_ak_sendrecord", KeyAttributes = ["new_batchkey"] };
        key.GetType().GetProperty("EntityKeyIndexStatus")!.SetValue(key, EntityKeyIndexStatus.Active);
        metadata.GetType().GetProperty("Keys")!.SetValue(metadata, new[] { key });

        sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
            .Returns<OrganizationRequest>(request => Execute(request, metadata));
        sdk.Setup(service => service.Create(It.IsAny<Entity>())).Returns<Entity>(Create);
        sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns<string, Guid, ColumnSet>((name, id, _) => Read(name, id));
        sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns<QueryBase>(query => Query((QueryExpression)query));

        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns<CancellationToken>(Borrow);
        Manager = manager.Object;
    }

    /// <summary>資源只跟一個冷啟動測試工作，接手位址及資料皆為合成。</summary>
    private IClientLease Borrow(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref acquires);
        var lease = new Mock<IClientLease>(MockBehavior.Strict);
        var disposed = 0;
        lease.SetupGet(item => item.Service).Returns(sdk.Object);
        lease.Setup(item => item.MarkFaulted());
        lease.Setup(item => item.Dispose()).Callback(() =>
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                throw new InvalidOperationException("Synthetic SDK lease was released twice.");
            Interlocked.Increment(ref releases);
        });
        return lease.Object;
    }

    /// <summary>只接受既有產品呼叫的三種 SDK 裁決，完成前重新核對相同資料列版本。</summary>
    private OrganizationResponse Execute(OrganizationRequest request, EntityMetadata metadata)
    {
        switch (request)
        {
            case WhoAmIRequest:
                var identity = new WhoAmIResponse();
                identity.Results["OrganizationId"] = Organization;
                identity.Results["UserId"] = Organization;
                identity.Results["BusinessUnitId"] = ChannelId;
                return identity;
            case RetrieveEntityRequest read when read.LogicalName == RecordTable && !read.RetrieveAsIfPublished:
                var result = new RetrieveEntityResponse();
                result.Results["EntityMetadata"] = metadata;
                return result;
            case UpdateRequest update when update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches &&
                update.Target.LogicalName == RecordTable:
                lock (gate)
                {
                    var stored = records[update.Target.Id];
                    if (stored.RowVersion != update.Target.RowVersion)
                        throw new InvalidOperationException("Synthetic CAS rejected a stale row version.");
                    foreach (var pair in update.Target.Attributes) stored[pair.Key] = pair.Value;
                    stored.RowVersion = (int.Parse(stored.RowVersion, CultureInfo.InvariantCulture) + 1)
                        .ToString(CultureInfo.InvariantCulture);
                    return new UpdateResponse();
                }
            default: throw new InvalidOperationException("Unexpected synthetic SDK operation.");
        }
    }

    /// <summary>以本案例的原子資料端模擬 Active 業務鍵，返回真正獨立的列 ID 與版本形狀。</summary>
    private Guid Create(Entity candidate)
    {
        if (candidate.LogicalName != RecordTable) throw new InvalidOperationException("Unexpected synthetic SDK write.");
        var batch = candidate.GetAttributeValue<string>("new_batchkey");
        lock (gate)
        {
            if (batchIds.ContainsKey(batch))
                throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                { ErrorCode = unchecked((int)0x80060892) });
            if (records.Count >= MaxRecords) throw new InvalidOperationException("Synthetic send-record bound exceeded.");
            var copy = Copy(candidate);
            copy.Id = Guid.NewGuid();
            copy["new_sendrecordid"] = copy.Id;
            copy.RowVersion = "1";
            records.Add(copy.Id, copy);
            batchIds.Add(batch, copy.Id);
            return copy.Id;
        }
    }

    /// <summary>依實際 SDK 主鍵執行權威資料投影；不接受外來 Account 或 Channel。</summary>
    private Entity Read(string name, Guid id)
    {
        switch (name)
        {
            case RecordTable:
                lock (gate) return Copy(records[id]);
            case "account" when byChurch.TryGetValue(id, out var church):
                return ActiveEntity(name, id, new()
                {
                    ["name"] = church.Brand, ["new_istenant"] = new OptionSetValue(Yes),
                    ["new_istesttenant"] = new OptionSetValue(Yes), ["new_channelslot"] = new EntityReference("new_channelslot", church.SlotId)
                });
            case "new_channelslot" when bySlot.TryGetValue(id, out var slot):
                return ActiveEntity(name, id, new()
                {
                    ["new_tenant"] = new EntityReference("account", slot.ChurchId),
                    ["new_channel"] = new EntityReference("new_linechannel", ChannelId), ["new_slotstatus"] = new OptionSetValue(Yes)
                });
            case "new_linechannel" when id == ChannelId:
                return ActiveEntity(name, id, new()
                {
                    ["new_product"] = GoodShepherd2Product.Name, ["new_channelid"] = StressFixture.ChannelKey,
                    ["new_channelstatus"] = new OptionSetValue(Yes)
                });
            default: throw new InvalidOperationException("Unexpected synthetic SDK row identity.");
        }
    }

    /// <summary>只套用每次查詢的正式身份與租戶條件，避免共用可變 SDK row。</summary>
    private EntityCollection Query(QueryExpression query)
    {
        if (query.EntityName == RecordTable)
        {
            var batch = (string)query.Criteria.Conditions.Single(condition => condition.AttributeName == "new_batchkey").Values.Single();
            lock (gate) return batchIds.TryGetValue(batch, out var id) ? new EntityCollection([Copy(records[id])]) : new EntityCollection();
        }
        if (query.EntityName != "contact") throw new InvalidOperationException("Unexpected synthetic SDK read.");
        var ids = query.Criteria.Conditions.Single(condition => condition.AttributeName == "new_lineid").Values.Cast<string>().ToHashSet(StringComparer.Ordinal);
        var tenant = query.Criteria.Conditions.SingleOrDefault(condition => condition.AttributeName == "parentcustomerid")?.Values.Single();
        if (tenant is Guid owned)
            return new EntityCollection(Churches.Where(church => church.ChurchId == owned && ids.Contains(church.LineId))
                .Select(CreateContact).ToArray());
        if (query.LinkEntities.Count == 0) throw new InvalidOperationException("Expected the real F6 linked read.");
        return new EntityCollection(Churches.Where(church => ids.Contains(church.LineId)).Select(CreateJoinedContact).ToArray());
    }

    /// <summary>F5 接受的唯一聯絡人權威形狀；不使用前端顯示名稱為鍵。</summary>
    private static Entity CreateContact(StressChurch church) => ActiveEntity("contact", church.ContactId, new()
    {
        ["new_lineid"] = church.LineId, ["parentcustomerid"] = new EntityReference("account", church.ChurchId)
    });

    /// <summary>F6 實際產出的 Contact、Account、Slot 與 Channel join 列各自有獨立欄位容器。</summary>
    private Entity CreateJoinedContact(StressChurch church)
    {
        var row = CreateContact(church);
        foreach (var (alias, entity, id) in new[]
        {
            ("tenant", "account", church.ChurchId), ("slot", "new_channelslot", church.SlotId),
            ("channel", "new_linechannel", ChannelId)
        })
            foreach (var pair in Read(entity, id).Attributes)
                row[alias + "." + pair.Key] = new AliasedValue(entity, pair.Key, pair.Value);
        return row;
    }

    /// <summary>建構脫離 SDK 的最小活動資料列形狀。</summary>
    private static Entity ActiveEntity(string name, Guid id, AttributeCollection values)
    {
        var row = new Entity(name, id) { Attributes = values };
        row[name + "id"] = id;
        row["statecode"] = new OptionSetValue(0);
        return row;
    }

    /// <summary>重讀保留同一資料列身份與版本，但不將儲存容器交給呼叫端修改。</summary>
    private static Entity Copy(Entity row)
    {
        var clone = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var pair in row.Attributes) clone[pair.Key] = pair.Value switch
        {
            EntityReference reference => new EntityReference(reference.LogicalName, reference.Id),
            OptionSetValue choice => new OptionSetValue(choice.Value),
            _ => pair.Value
        };
        return clone;
    }

    /// <summary>只在所有借入工作確實歸還後釋放本案送信資料；多一筆 active 即停止驗證。</summary>
    internal void Clear()
    {
        lock (gate)
        {
            if (Acquires != Releases) throw new InvalidOperationException("Synthetic SDK resources have not drained.");
            records.Clear();
            batchIds.Clear();
        }
    }
}
