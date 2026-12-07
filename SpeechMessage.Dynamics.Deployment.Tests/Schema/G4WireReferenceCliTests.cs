/*
檔案整體說明
目的與定位：離線驗證 G4 參照匯出的固定組織及唯讀寫證據邊界。
主要功能與流程：以合成 SDK 回傳固定的六個端點及雙來源純值，核對查詢參數、租約釋放與 SHA-256。
注入未核定指令、錯組織及工作來源漂移，要求未產生成功收據，並逐案核對正式讀取次數。
使用邊界與維護：測試只建立各案自己的合成租約及暫存輸出，沒有 D365、SQL、網路或共用環境設定。
測試輸出與已關閉的本機檔案由夾具清除，查詢或落檔失敗也不留開啟的檔案與連線。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以獨占合成 SDK 驗證固定讀取與寫證據，並確保所有拒絕路徑排空。</summary>
public sealed class G4WireReferenceCliTests
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] Names =
        ["new_channelslot", "new_importjob", "new_linechannel", "new_menuset", "new_slotrequest", "new_verse"];

    /// <summary>異組織及額外參數必須在取得任何 SDK 租約前停止。</summary>
    [Theory]
    [InlineData("extra")]
    [InlineData("org")]
    [InlineData("target")]
    public void Rejects_Unsupported_Arguments_Before_Connector(string mode)
    {
        using var fixture = new Fixture();
        var target = mode == "target" ? fixture.Target with { Kind = "production" } : fixture.Target;
        string[] tail = mode == "extra" ? ["--extra"] : [];
        var org = mode == "org" ? "construction" : "goodshepherd20";
        var code = fixture.Run(target, [G4WireReferenceCli.Command, "--org", org, .. tail]);

        Assert.Equal(2, code);
        Assert.Equal(0, fixture.Opened);
        Assert.Empty(fixture.Identities);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    /// <summary>固定組織 ID 漂移時必須歸還租約，且不讀任何實體或保存成功取證。</summary>
    [Fact]
    public void Rejects_An_Unexpected_Organization_Id_And_Releases_Lease()
    {
        using var fixture = new Fixture { ReportedId = Guid.NewGuid() };
        Assert.Equal(1, fixture.Run(fixture.Target));
        Assert.Equal(1, fixture.Opened);
        Assert.Equal(1, fixture.Returned);
        Assert.Empty(fixture.Reads);
        Assert.IsType<InvalidDataException>(Assert.Single(fixture.Failures));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    /// <summary>兩來源的選項本文若有差異，來源比對失敗且不產生成功收據。</summary>
    [Fact]
    public void Rejects_Working_Choice_Drift_Without_Artifacts()
    {
        using var fixture = new Fixture { Drift = true };
        Assert.Equal(1, fixture.Run(fixture.Target));
        Assert.Equal(1, fixture.Returned);
        Assert.Contains(("new_importjob", true), fixture.Reads);
        Assert.IsType<InvalidDataException>(Assert.Single(fixture.Failures));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    /// <summary>逐一核對六張表的雙來源讀取，租約釋放後成功保存原件及可獨立驗證的雜湊。</summary>
    [Fact]
    public void Writes_Only_Equal_Snapshot_And_Verified_Receipt()
    {
        using var fixture = new Fixture();
        Assert.Equal(0, fixture.Run(fixture.Target));
        Assert.Equal(1, fixture.Opened);
        Assert.Equal(1, fixture.Returned);
        Assert.Empty(fixture.Failures);
        Assert.Equal(Names.SelectMany(entity => new[] { (entity, false), (entity, true) }).ToArray(), fixture.Reads.ToArray());

        var receiptPath = Assert.Single(Directory.GetFiles(fixture.Root, "g4-wire-references.sha256.json", SearchOption.AllDirectories));
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(receiptPath));
        var row = receipt.RootElement;
        Assert.Equal(OrganizationId, row.GetProperty("organizationId").GetGuid());
        Assert.Equal("9.1.49.13", row.GetProperty("serverVersion").GetString());
        Assert.Equal(Names, row.GetProperty("entities").EnumerateArray().Select(name => name.GetString()).ToArray());
        var evidenceBytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(receiptPath)!, row.GetProperty("evidenceFile").GetString()!));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(evidenceBytes)), row.GetProperty("baselineSha256").GetString());
        using var evidence = JsonDocument.Parse(evidenceBytes);
        Assert.True(evidence.RootElement.GetProperty("publishedAndUnpublishedEquivalent").GetBoolean());
        var pureValues = evidence.RootElement.GetProperty("values");
        Assert.Equal(row.GetProperty("nodeCount").GetInt32(), pureValues.EnumerateObject().Count());
        Assert.Equal(6, pureValues.EnumerateObject().Count(value => value.Name.EndsWith(".OptionSet.Options", StringComparison.Ordinal) &&
            value.Value.GetProperty("value").GetInt32() == 6));
    }

    /// <summary>每案獨占讀取記錄、輸出根及租約，所有 SDK 回應皆為組織與 metadata 形狀的合成值。</summary>
    private sealed class Fixture : IOrganizationConnector, IOrganizationService, IDisposable
    {
        internal OrganizationDefinition Target { get; } = OrganizationCatalog.LoadDefault().GetTest("goodshepherd20");
        internal string Root { get; } = Directory.CreateTempSubdirectory("g4-wire-cli-").FullName;
        internal List<Guid> Identities { get; } = [];
        internal List<(string Entity, bool Working)> Reads { get; } = [];
        internal List<Exception> Failures { get; } = [];
        internal Guid ReportedId { get; init; } = OrganizationId;
        internal bool Drift { get; init; }
        internal int Opened { get; private set; }
        internal int Returned { get; private set; }

        /// <summary>直接測試 CLI 本體，輸出在當次觀察後即關閉。</summary>
        internal int Run(OrganizationDefinition target, string[]? args = null)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            return G4WireReferenceCli.Run(args ?? [G4WireReferenceCli.Command, "--org", "goodshepherd20"],
                target, this, output, Failures.Add, Root, default);
        }

        /// <summary>借出本測試唯一的純值服務，Dispose 時記錄釋放並比對成功收據尚未發布。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Opened++;
            return new(this, () =>
            {
                Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
                Returned++;
            });
        }

        /// <summary>只接受固定組織及完整實體讀取；未知請求立即中止測試。</summary>
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveCurrentOrganizationRequest)
            {
                Identities.Add(ReportedId);
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail
                    {
                        OrganizationId = ReportedId, UniqueName = "goodshepherd20", OrganizationVersion = "9.1.49.13"
                    } }
                };
            }

            var read = Assert.IsType<RetrieveEntityRequest>(request);
            var index = Array.IndexOf(Names, read.LogicalName);
            Assert.InRange(index, 0, Names.Length - 1);
            Assert.Equal(EntityFilters.All, read.EntityFilters);
            Reads.Add((read.LogicalName, read.RetrieveAsIfPublished));
            var metadata = new EntityMetadata { MetadataId = Id(index + 1), LogicalName = read.LogicalName };
            var choice = new PicklistAttributeMetadata
            {
                MetadataId = Id(index + 11), LogicalName = "new_syntheticchoice", OptionSet = new OptionSetMetadata { IsGlobal = false }
            };
            for (var value = 0; value < 6; value++)
                choice.OptionSet.Options.Add(new OptionMetadata(
                    new Label(Drift && read is { LogicalName: "new_importjob", RetrieveAsIfPublished: true } && value == 0
                        ? "漂移" : "合成選項", 1028), 100000000 + value));
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[] { choice });
            Set(metadata, nameof(EntityMetadata.Keys), Array.Empty<EntityKeyMetadata>());
            Set(metadata, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.ManyToOneRelationships), Array.Empty<OneToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.ManyToManyRelationships), Array.Empty<ManyToManyRelationshipMetadata>());
            Set(metadata, nameof(EntityMetadata.Privileges), Array.Empty<SecurityPrivilegeMetadata>());
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
        }

        /// <summary>用索引建立跨兩來源固定的合成 GUID，不依賴新連線或全域狀態。</summary>
        private static Guid Id(int number) => new(number, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1);

        /// <summary>設定 SDK 原本只由反序列化填入的必要集合，無真實連線。</summary>
        private static void Set(EntityMetadata metadata, string property, object value) =>
            typeof(EntityMetadata).GetProperty(property)!.SetValue(metadata, value);

        /// <summary>刪除本案明確擁有的輸出樹；所有外借串流及租約已在命令返回前歸還。</summary>
        public void Dispose() => Directory.Delete(Root, recursive: true);

        /// <summary>建立呼叫不屬於唯讀匯出。</summary>
        public Guid Create(Entity entity) => throw new NotSupportedException();
        /// <summary>更新呼叫不屬於唯讀匯出。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>刪除呼叫不屬於唯讀匯出。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>業務資料單筆讀取不屬於匯出範圍。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotSupportedException();
        /// <summary>業務資料集合查詢不屬於匯出範圍。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();
        /// <summary>關聯寫入不屬於唯讀匯出。</summary>
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();
        /// <summary>解除關聯不屬於唯讀匯出。</summary>
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            throw new NotSupportedException();
    }
}
