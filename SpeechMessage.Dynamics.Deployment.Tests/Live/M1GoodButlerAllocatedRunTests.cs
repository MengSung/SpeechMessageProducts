/*
檔案整體說明
目的與定位：驗證 M1 好管家預演只有在 b001 和 b002 的 F12 正式分配與會友都經獨立 SDK 讀回後才能進入寫前階段。
主要功能與流程：以真 F12 清冊和只讀合成 SDK 組合成功及故障案例，覆蓋固定組織、正式租戶、名額、Channel 及同手機的不同聯絡人。
使用邊界與維護：只用合成 SDK 與 HTTP handler。測試 owner 關閉租約及傳輸並清除限定 Temp 中的已知檔，完整案例重用真共用 Gateway。
驗證方式：決定性斷言包含零跨租戶發送、錯誤結果零寫前檔、SDK 連線釋放先於任何發送委派，兩個聯絡人各自有唯一主鍵，以及重複批次讀回或沒有新 HTTP 時停止第二筆。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>離線驗證 F12 清冊與遠端主鍵一致才可進入好管家發送流程。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1GoodButlerAllocatedRunTests
{
    private const string Channel = "1999999999";
    private static readonly string SyntheticMember = "U" + new string('a', 32);

    /// <summary>兩筆都讀回且預檢租約已釋放，才呼叫第一筆發送。測試停在委派邊界。</summary>
    [Fact]
    public async Task TwoConfirmedTenantMembers_ClosePreflightLeaseBeforeSending()
    {
        using var fixture = new AllocatedFixture("");
        var stop = new IOException("Synthetic stop at the gateway boundary.");
        var failure = await Assert.ThrowsAsync<IOException>(() => fixture.ExecuteAsync((operation, _) =>
        {
            Assert.Equal(1, fixture.Disposals);
            Assert.Equal(2, fixture.ContactReads);
            Assert.Equal("b001", operation.Code);
            Assert.Equal(fixture.FirstTenant, operation.TenantId);
            Assert.True(File.Exists(fixture.IntentPath));
            throw stop;
        }));

        Assert.Same(stop, failure);
        Assert.Equal(1, fixture.Connections);
    }

    /// <summary>錯組織、錯父租戶、錯聯絡人、錯 Channel 或未知提交皆不得到達發送委派。</summary>
    [Theory]
    [InlineData("server-id", 1, 1)]
    [InlineData("server-name", 1, 1)]
    [InlineData("foreign-parent", 1, 1)]
    [InlineData("reused-contact", 0, 0)]
    [InlineData("pending-f12", 0, 0)]
    [InlineData("wrong-channel", 1, 1)]
    [InlineData("disabled-contact", 1, 1)]
    public async Task UnverifiedScope_RejectsBeforeSavingIntentOrSending(string fault, int connects, int disposals)
    {
        using var fixture = new AllocatedFixture(fault);

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.ExecuteAsync((_, _) =>
            throw new InvalidOperationException("The gateway must not receive an unverified tenant.")));

        Assert.False(File.Exists(fixture.IntentPath));
        Assert.Equal(connects, fixture.Connections);
        Assert.Equal(disposals, fixture.Disposals);
    }

    /// <summary>用真正共用 Gateway、寫前清冊與只讀 SDK 邊界驗證完整雙租戶發送流程。傳輸及資料是合成。</summary>
    [Fact]
    public async Task M1_GoodButler_PushThroughSharedGateway()
    {
        using var fixture = new AllocatedFixture("");
        var transport = new PushTransport();
        using var observation = new BLinePushLiveObservation(transport, "synthetic-" + Channel);
        var store = new GatewayStore();
        var records = await fixture.SendViaGatewayAsync(store, observation, duplicate: false);

        Assert.Equal(2, transport.Posts);
        Assert.Equal(3, fixture.Disposals);
        Assert.Equal(3, fixture.Connections);
        Assert.Equal(2, fixture.ContactReads);
        Assert.Equal(new[] { fixture.FirstTenant, fixture.SecondTenant }, store.Claims.Select(claim => claim.Identity.TenantId));
        Assert.Equal(store.Claims.Select(claim => claim.RecordId), records.Select(record => record.Target.Id));
        Assert.All(records, record => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, record.ConcurrencyBehavior));
    }

    /// <summary>首筆 LINE 雖接受，唯一鍵讀回若有重複列，保留原文件且第二筆不可送。</summary>
    [Fact]
    public async Task DuplicateBatchReadback_StopsBeforeSecondGatewayCall()
    {
        using var fixture = new AllocatedFixture("");
        var transport = new PushTransport();
        using var observation = new BLinePushLiveObservation(transport, "synthetic-" + Channel);
        var store = new GatewayStore();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.SendViaGatewayAsync(store, observation, duplicate: true));

        Assert.Equal(1, transport.Posts);
        Assert.Single(store.Claims);
        Assert.Equal(2, fixture.Disposals);
        Assert.True(File.Exists(fixture.IntentPath));
    }

    /// <summary>既有已接受列沒有新 HTTP 證據時不合格，也不查讀回以冒充本輪接受。</summary>
    [Fact]
    public async Task ExistingAcceptedClaimWithoutNewHttp_StopsTheRound()
    {
        using var fixture = new AllocatedFixture("");
        var transport = new PushTransport();
        using var observation = new BLinePushLiveObservation(transport, "synthetic-" + Channel);
        var store = new GatewayStore(alreadyAccepted: true);

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.SendViaGatewayAsync(store, observation, duplicate: false));

        Assert.Equal(0, transport.Posts);
        Assert.Single(store.Claims);
        Assert.Equal(1, fixture.Connections);
        Assert.True(File.Exists(fixture.IntentPath));
    }

    /// <summary>只在各自回合捕捉合成 HTTP 次數，回應的所有權移交共用 LINE client。</summary>
    private sealed class PushTransport : HttpMessageHandler
    {
        /// <summary>完成或拒絕的投遞都可用此計數驗證外部界線。</summary>
        internal int Posts { get; private set; }

        /// <summary>固定 provider 回 200 並回傳不重複的合成請求識別，不儲存 request。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Posts++;
            var result = new HttpResponseMessage(HttpStatusCode.OK);
            result.Headers.Add("x-line-request-id", "synthetic-" + Guid.NewGuid().ToString("N"));
            return Task.FromResult(result);
        }
    }

    /// <summary>合成固定 Channel 憑證、會員權威快照與批次儲存，狀態只活到單一離線案例。</summary>
    private sealed class GatewayStore(bool alreadyAccepted = false) : ILineCredentialExecutor, IRecipientMembership, ISendRecordStore
    {
        private readonly Dictionary<string, SendBatchCompletion> completed = new(StringComparer.Ordinal);
        /// <summary>離線觀察已宣告的正式發送請求，僅核對真 Gateway 的輸出。</summary>
        internal List<SendBatchClaim> Claims { get; } = new();

        /// <summary>只提供固定合成 Channel 的 header-safe 憑證，錯 Channel 禁止借用。</summary>
        public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
        {
            credential = channelKey == Channel ? new("synthetic-" + Channel) : null;
            return credential is not null;
        }

        /// <summary>單次執行合成 Channel 的傳輸委派，憑證不跨操作保留。</summary>
        public Task<LinePushResult> ExecuteAsync(string channelKey,
            Func<LineChannelCredential, CancellationToken, Task<LinePushResult>> send, CancellationToken cancellationToken)
        {
            if (!TryGetCredential(channelKey, out var credential)) throw new InvalidOperationException("Unexpected test channel.");
            return send(credential!, cancellationToken);
        }

        /// <summary>同名的 b001／b002 都可有相同顯示名稱以核對正式鍵隔離，來源只用於離線。</summary>
        public Task<TenantPushFacts?> ReadTenantAsync(PushScope scope, CancellationToken cancellationToken) =>
            Task.FromResult<TenantPushFacts?>(new TenantPushFacts("合成同名租戶", null, true));

        /// <summary>核對本案例一個合成會員的完整名單，傳輸與真資料無關。</summary>
        public Task<bool> AreAllMembersAsync(PushScope scope, IReadOnlyList<string> recipientUserIds, CancellationToken cancellationToken) =>
            Task.FromResult(Assert.Single(recipientUserIds) == SyntheticMember);

        /// <summary>測試資料皆帶測試旗標，真 D365 啟用狀態另由預檢驗回。</summary>
        public Task<bool> IsTestTenantAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(true);

        /// <summary>為每個合成批次委派產生不同正式列，測試可模擬既有接受證據。</summary>
        public Task<SendBatchClaim> ClaimBatchAsync(SendBatchIdentity identity, CancellationToken cancellationToken)
        {
            var claim = new SendBatchClaim(identity, Guid.NewGuid(), "1",
                alreadyAccepted ? SendClaimDisposition.AlreadyAccepted : SendClaimDisposition.Acquired);
            Claims.Add(claim);
            return Task.FromResult(claim);
        }

        /// <summary>只保存共用 Gateway 完成的當次純值供獨立讀回。</summary>
        public Task CompleteBatchAsync(SendBatchClaim claim, SendBatchCompletion completion, CancellationToken cancellationToken)
        {
            completed.Add(claim.Identity.BatchKey, completion);
            return Task.CompletedTask;
        }

        /// <summary>以查詢精確批次鍵產生正式列形狀，或故障注入同鍵兩筆。拒絕無界或非批次查詢。</summary>
        internal EntityCollection Readback(QueryExpression query, bool duplicate)
        {
            Assert.Equal("new_sendrecord", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.False(query.ColumnSet.AllColumns);
            var condition = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_batchkey", condition.AttributeName);
            Assert.Equal(ConditionOperator.Equal, condition.Operator);
            var key = Assert.IsType<string>(Assert.Single(condition.Values));
            var claim = Assert.Single(Claims, entry => entry.Identity.BatchKey == key);
            var identity = claim.Identity;
            var result = completed[key];
            var row = new Entity("new_sendrecord", claim.RecordId)
            {
                RowVersion = "2",
                ["new_sendrecordid"] = claim.RecordId,
                ["new_tenant"] = new EntityReference("account", identity.TenantId),
                ["new_product"] = identity.Product,
                ["new_channelkey"] = identity.ChannelKey,
                ["new_correlationid"] = identity.CorrelationId,
                ["new_batchkey"] = identity.BatchKey,
                ["new_batchindex"] = identity.BatchIndex,
                ["new_batchcount"] = identity.BatchCount,
                ["new_recipientcount"] = identity.RecipientCount,
                ["new_messagecount"] = identity.MessageCount,
                ["new_category"] = new OptionSetValue((int)identity.Category),
                ["new_result"] = new OptionSetValue((int)result.Outcome),
                ["new_attempts"] = result.Attempts,
                ["new_errorcode"] = result.ErrorCode
            };
            var rows = new EntityCollection();
            rows.Entities.Add(row);
            if (duplicate) rows.Entities.Add(row);
            return rows;
        }
    }
    /// <summary>唯一擁有合成 SDK、受限檔案路徑與 GUID。只讀取本案例的記錄且顯式記錄生命週期。</summary>
    private sealed class AllocatedFixture : IDisposable, IOrganizationConnector, IOrganizationService
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("speechmessage-m1-allocated-");
        private readonly Dictionary<(string Entity, Guid Id), Entity> rows = new();
        private readonly string fault;
        private Func<QueryExpression, EntityCollection>? readback;
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid org = Guid.NewGuid();
        private readonly Guid firstContact = Guid.NewGuid();
        private readonly Guid secondContact = Guid.NewGuid();
        private readonly OrganizationDefinition definition = new("construction", "test", "https://construction.example.invalid", "notStarted");

        /// <summary>第一筆清冊的正式租戶證據，不含會員識別。</summary>
        internal Guid FirstTenant { get; } = Guid.NewGuid();
        /// <summary>第二筆清冊及讀回必須使用的不同正式租戶主鍵。</summary>
        internal Guid SecondTenant { get; } = Guid.NewGuid();
        /// <summary>同一測試根內預期的寫前文件。</summary>
        internal string IntentPath => Path.Combine(root.FullName, run.ToString("N") + ".json");
        /// <summary>拒絕錯誤清冊時應保持零次連線。</summary>
        internal int Connections { get; private set; }
        /// <summary>成功與失敗都由實際入口確定性釋放租約。</summary>
        internal int Disposals { get; private set; }
        /// <summary>成功進入發送前，兩個獨立的聯絡人都已讀回。</summary>
        internal int ContactReads { get; private set; }

        /// <summary>透過真 F12 保存路徑，合成兩筆明確提交和各自的名額鏈。</summary>
        internal AllocatedFixture(string fault)
        {
            this.fault = fault;
            var channelId = Guid.NewGuid();
            rows.Add(("new_linechannel", channelId), new("new_linechannel", channelId)
            {
                ["new_product"] = "GoodButler",
                ["new_channelid"] = fault == "wrong-channel" ? "1888888888" : Channel
            });
            Add("b001", FirstTenant, firstContact, channelId, confirmed: true);
            Add("b002", SecondTenant, fault == "reused-contact" ? firstContact : secondContact,
                channelId, confirmed: fault != "pending-f12");
        }

        /// <summary>透過真配置驗證和寫前編排，只以合成委派取代外部呼叫。</summary>
        internal Task<Microsoft.Xrm.Sdk.Messages.DeleteRequest[]> ExecuteAsync(
            Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> submit) =>
            M1GoodButlerAllocatedRun.RunAsync(root.FullName, root.FullName, run, definition, org, Channel,
                SyntheticMember, this, submit, CancellationToken.None);

        /// <summary>接用共用 Gateway 及獨立讀回，保持本案例的兩份 F12 清冊與觀察器。</summary>
        internal Task<DeleteRequest[]> SendViaGatewayAsync(GatewayStore store, BLinePushLiveObservation observation, bool duplicate)
        {
            readback = query => store.Readback(query, duplicate);
            return M1GoodButlerGatewayRun.RunAsync(root.FullName, root.FullName, run, definition, org, Channel, SyntheticMember,
                this, store, store, store, observation, (_, _) => { }, CancellationToken.None);
        }
        /// <summary>保存單一 F12 清冊，並建立與該清冊相對應的 SDK 資料，按案例加入一個錯誤。</summary>
        private void Add(string code, Guid tenant, Guid contact, Guid channel, bool confirmed)
        {
            var allocation = Guid.NewGuid();
            var manifest = TestTenantManifest.Create("construction", "GoodButler", code,
                [new("account", tenant), new("new_slotrequest", allocation), new("contact", contact)]);
            _ = manifest.Save(root.FullName);
            if (confirmed) _ = manifest.RecordCreationOutcome(root.FullName, TestTenantCreationOutcome.Confirmed);
            var slot = Guid.NewGuid();
            rows.Add(("account", tenant), new("account", tenant)
            {
                ["accountid"] = tenant,
                ["statecode"] = new OptionSetValue(0),
                ["new_tenantcode"] = code,
                ["new_istenant"] = new OptionSetValue(100000001),
                ["new_istesttenant"] = new OptionSetValue(100000001),
                ["new_channelslot"] = new EntityReference("new_channelslot", slot)
            });
            rows.Add(("new_channelslot", slot), new("new_channelslot", slot)
            {
                ["new_tenant"] = new EntityReference("account", tenant),
                ["new_channel"] = new EntityReference("new_linechannel", channel)
            });
            rows[("contact", contact)] = new Entity("contact", contact)
            {
                ["contactid"] = contact,
                ["parentcustomerid"] = new EntityReference("account", fault == "foreign-parent" && code == "b002" ? FirstTenant : tenant),
                ["statecode"] = new OptionSetValue(fault == "disabled-contact" && code == "b002" ? 1 : 0),
                ["new_lineid"] = SyntheticMember
            };
        }

        /// <summary>合成 SDK 只接受固定組織名稱，每次發送後都需要獨立租約。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("construction", organization);
            Connections++;
            return new(this, () => Disposals++);
        }

        /// <summary>只提供預檢必要的組織讀取訊息，其他操作會令測試失敗。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["OrganizationId"] = fault == "server-id" ? Guid.NewGuid() : org } },
            RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { OrganizationId = org, UniqueName = fault == "server-name" ? "association" : "construction" } }
            },
            _ => throw new NotSupportedException()
        };

        /// <summary>只回傳同一案例且已記錄的正式 ID，讀取時租約不得已釋放。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            Assert.Equal(0, Disposals);
            Assert.False(columnSet.AllColumns);
            if (entityName == "contact") ContactReads++;
            return rows[(entityName, id)];
        }

        /// <summary>讀回必須使用取得後的新租約，預檢不可進多筆查詢。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            Assert.True(Connections > 1);
            Assert.Equal(Connections - 1, Disposals);
            return (readback ?? throw new NotSupportedException())(Assert.IsType<QueryExpression>(query));
        }
        /// <summary>預檢只讀，建立請求會使測試失敗。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>預檢只讀，變更請求會使測試失敗。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>預檢只讀，刪除請求會使測試失敗。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>預檢只讀，建立關聯會使測試失敗。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();
        /// <summary>預檢只讀，解除關聯會使測試失敗。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();

        /// <summary>釋放本案例的固定清冊與空目錄，意外新增檔案會使測試失敗。</summary>
        public void Dispose()
        {
            File.Delete(IntentPath);
            var runKey = run.ToString("N");
            File.Delete(Path.Combine(root.FullName, runKey + ".b001.accepted.json"));
            File.Delete(Path.Combine(root.FullName, runKey + ".b002.accepted.json"));
            var manifests = Path.Combine(root.FullName, "test-tenants");
            File.Delete(Path.Combine(manifests, "b001.json"));
            File.Delete(Path.Combine(manifests, "b002.json"));
            Directory.Delete(manifests);
            root.Delete();
        }
    }
}
