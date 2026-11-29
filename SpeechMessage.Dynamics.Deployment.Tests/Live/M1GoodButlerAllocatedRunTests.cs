/*
檔案整體說明
目的與定位：驗證 M1 好管家預演只有在 b001 和 b002 的 F12 正式分配與會友都經獨立 SDK 讀回後才能進入寫前階段。
主要功能與流程：以真 F12 清冊和只讀合成 SDK 組合成功及故障案例，覆蓋固定組織、正式租戶、名額、Channel 及同手機的不同聯絡人。
使用邊界與維護：不建立真實 SDK 或 HTTP，測試 owner 持有與清理限定 Temp 目錄和已知檔。成功案例在發送入口以本地例外停止。
驗證方式：決定性斷言包含零跨租戶發送、錯誤結果零寫前檔、SDK 連線釋放先於任何發送委派，以及兩個聯絡人各自有唯一主鍵。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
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

    /// <summary>唯一擁有合成 SDK、受限檔案路徑與 GUID。只讀取本案例的記錄且顯式記錄生命週期。</summary>
    private sealed class AllocatedFixture : IDisposable, IOrganizationConnector, IOrganizationService
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("speechmessage-m1-allocated-");
        private readonly Dictionary<(string Entity, Guid Id), Entity> rows = new();
        private readonly string fault;
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid org = Guid.NewGuid();
        private readonly Guid firstContact = Guid.NewGuid();
        private readonly Guid secondContact = Guid.NewGuid();
        private readonly Guid secondTenant = Guid.NewGuid();
        private readonly OrganizationDefinition definition = new("construction", "test", "https://construction.example.invalid", "notStarted");

        /// <summary>第一筆清冊的正式租戶證據，不含會員識別。</summary>
        internal Guid FirstTenant { get; } = Guid.NewGuid();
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
            Add("b002", secondTenant, fault == "reused-contact" ? firstContact : secondContact,
                channelId, confirmed: fault != "pending-f12");
        }

        /// <summary>透過真配置驗證和寫前編排，只以合成委派取代危險外部呼叫。</summary>
        internal Task<Microsoft.Xrm.Sdk.Messages.DeleteRequest[]> ExecuteAsync(
            Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> submit) =>
            M1GoodButlerAllocatedRun.RunAsync(root.FullName, root.FullName, run, definition, org, Channel,
                SyntheticMember, this, submit, CancellationToken.None);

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

        /// <summary>合成 SDK 只接受固定組織名稱，第二案例不使用第一租約狀態。</summary>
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

        /// <summary>預檢不使用多列查詢，任何額外操作都令測試失敗。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();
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
            var manifests = Path.Combine(root.FullName, "test-tenants");
            File.Delete(Path.Combine(manifests, "b001.json"));
            File.Delete(Path.Combine(manifests, "b002.json"));
            Directory.Delete(manifests);
            root.Delete();
        }
    }
}
