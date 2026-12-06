/*
 * 檔案整體說明
 *
 * 目的與定位：以完整合成 SDK 重播 G3-0 第 11 階段部署引擎，核對同一批 22 表及六份檢視、
 * 建立後原生成員基線、實際 DateOnly 建立參數和只定向發布。所有依賴為本機測試替身。
 * 主要流程：先建立只含 G1 查閱目標和 G2 鍵狀態的操作內快照，再由正式規劃器與引擎產生及套用。
 * 故障注入在最後發布比較時修改新欄摘要，或增加未知原生 UI。預期保存寫前證據並拒絕 PublishXml。
 * 隔離與生命週期：每案只擁有一個隔離的暫存目錄和兩個同步替身，無 D365、網路、秘密或業務資料。
 * 驗收結束先清回呼及純值再清除本案目錄。正向回歸只證明協議與同形輸入，真實伺服器預設仍須實機證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using SpeechMessage.Dynamics.Deployment.Tests.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>重播 G3-0 結構套用主流程和發布護欄，完全使用模擬 D365 回應。</summary>
public sealed class G3Phase11DeploymentTests
{
    /// <summary>驗完整套用與發布讀回。注入兩種不可預期改動時，第一個 PublishXml 也不能發出。</summary>
    /// <param name="fault">此測試案要注入的發布前漂移。</param>
    [Theory]
    [InlineData("none")]
    [InlineData("wire-label")]
    [InlineData("foreign-ui")]
    public void G3_Apply_Uses_Complete_Baselines_And_Stops_On_Drift(string fault)
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        Assert.Equal(22, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(6, plan.Ui!.Views.Count);
        if (fault == "foreign-ui") fixture.Service.AddLateNativeForm = true;
        if (fault == "wire-label") fixture.Service.OnFullMetadataRead = (table, _) =>
        {
            if (table.LogicalName == "new_serviceslot" && table.Attributes.Length > 2)
                table.Attributes.Single(field => field.LogicalName == "new_currentrank").DisplayName =
                    new Label("未核准標籤", 1028);
        };

        if (fault != "none")
        {
            Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
            Assert.Empty(fixture.Service.LastPublishXml);
            Assert.Equal(20, fixture.Metadata.KeyCreates);
            Assert.True(fixture.Service.ViewCreates > 0);
            Assert.True(File.Exists(Path.Combine(fixture.Root, "before-ui-metadata-baseline.json")));
            return;
        }

        var result = fixture.Engine.Apply(plan, fixture.Definition, default);
        Assert.Empty(result.Operations);
        Assert.Empty(result.PendingKeys);
        Assert.Equal(0, result.Ui!.Changes);
        Assert.Equal(9, fixture.Metadata.DateOnlyCreates);
        Assert.Equal(20, fixture.Metadata.KeyCreates);
        Assert.Equal(6, fixture.Service.ViewCreates);
        var published = XElement.Parse(fixture.Service.LastPublishXml).Descendants("entity").Select(node => node.Value).ToArray();
        Assert.Equal(26, published.Length);
        Assert.All(fixture.Definition.Entities, table => Assert.Contains(table.LogicalName, published));
        string[] lookupTargets = ["account", "contact", "list", "new_approval"];
        Assert.All(lookupTargets, table => Assert.Contains(table, published));
        Assert.DoesNotContain("new_caretask", published);
        var slot = Assert.Single(fixture.Metadata.Entities, entity => entity.LogicalName == "new_serviceslot");
        Assert.True(slot.IsOptimisticConcurrencyEnabled);
        Assert.Empty(fixture.Engine.Verify(fixture.Definition, default).Operations);
        var before = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "before-metadata.json"));
        var after = SchemaFiles.ReadBeforeSnapshot(Path.Combine(fixture.Root, "after-metadata.json"));
        G3ReadbackTests.RequireExpectedMetadataDelta(before, after, fixture.Definition);

        var accountId = before.Entities.Single(entity => entity.LogicalName == "account").Id;
        var foreignField = new SchemaFieldState(Guid.NewGuid(), "new_outside_g3", "string", 100, "None", false, [], "", "", [], false);
        var extraOldField = after with
        {
            Entities = after.Entities.Select(entity => entity.Id == accountId ?
                entity with { Fields = [.. entity.Fields, foreignField] } : entity).ToArray()
        };
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => G3ReadbackTests.RequireExpectedMetadataDelta(before, extraOldField, fixture.Definition));
    }

    /// <summary>計畫後發生任何既有正式欄位漂移時，即使本批沒有改舊表的計畫也要在首次寫入前拒絕。</summary>
    [Fact]
    public void G3_Apply_Rejects_A_Stale_Snapshot_Before_Any_Writes()
    {
        using var fixture = new Fixture();
        var plan = fixture.Engine.Plan(fixture.Definition, default);
        var account = Assert.Single(fixture.Metadata.Entities, entity => entity.LogicalName == "account");
        Assert.IsType<StringAttributeMetadata>(account.Attributes[0]).MaxLength++;
        Assert.Throws<InvalidDataException>(() => fixture.Engine.Apply(plan, fixture.Definition, default));
        Assert.Equal(0, fixture.Metadata.WriteCount);
        Assert.Equal(0, fixture.Service.UiWrites);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "before-metadata.json")));
    }

    /// <summary>在獨立目錄初始化已核定測試複本的合成中繼資料與回應，沒有寫入真實組織。</summary>
    private sealed class Fixture : IDisposable
    {
        /// <summary>唯一測試目錄，持有生產輸出的備份與計畫摘要。</summary>
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "g3-phase11-" + Guid.NewGuid().ToString("N"));

        /// <summary>固定 G3 頁面與結構範圍。</summary>
        internal SchemaDefinition Definition { get; } = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());

        /// <summary>本案獨占 SDK metadata 的收據，無網路或設定。</summary>
        internal SchemaEngineTests.Store Metadata { get; }

        /// <summary>本案獨占的 UI 及中繼資料替身。</summary>
        internal UiViewDeploymentTests.UiService Service { get; }

        /// <summary>用真實的工具路徑產生及套用合成操作。</summary>
        internal SchemaDeploymentEngine Engine { get; }

        /// <summary>組裝本次合成複本。此處不要求 user secrets，也不能替換組織的正式識別。</summary>
        internal Fixture()
        {
            Metadata = new SchemaEngineTests.Store(Root)
            {
                OrganizationName = "goodshepherd20",
                OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916")
            };
            var publisher = new Entity("publisher", Guid.NewGuid())
            {
                ["uniquename"] = "SpeechMessagePublisher", ["customizationprefix"] = "new"
            };
            Metadata.PublisherRows.Add(publisher);
            Metadata.SolutionRows.Add(new Entity("solution", Guid.NewGuid())
            {
                ["uniquename"] = "SpeechMessageCore", ["ismanaged"] = false,
                ["publisherid"] = publisher.ToEntityReference()
            });
            AddPriorTables(Metadata);
            Service = new UiViewDeploymentTests.UiService(Root, Metadata);
            var catalog = OrganizationCatalog.LoadDefault();
            Engine = new SchemaDeploymentEngine(Service, Root, new SchemaEngineTests.Clock(),
                catalog.GetTest("goodshepherd20"), catalog);
        }

        /// <summary>基線只保留 G3 前置須存在的完整正式結構身分、六欄及 G2 Active 索引。</summary>
        private static void AddPriorTables(SchemaEngineTests.Store store)
        {
            var g2 = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
            var names = g2.Entities.Select(entity => entity.LogicalName).Concat(["list", "new_approval"]);
            foreach (var name in names)
            {
                var entity = SchemaMetadataTests.MetadataService.BaseEntity(name, "new_name");
                var keyColumn = G2KeyColumnPhase.Columns.SingleOrDefault(column => column.Entity == name);
                if (keyColumn.Field is not null)
                {
                    var attribute = new StringAttributeMetadata
                    {
                        MetadataId = Guid.NewGuid(), LogicalName = keyColumn.Field, MaxLength = keyColumn.MaximumLength,
                        IsSecured = false, RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                    };
                    SchemaMetadataTests.MetadataService.SetResponse(attribute, "IsManaged", false);
                    SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes", new AttributeMetadata[] { attribute });
                }
                var keys = g2.Entities.SingleOrDefault(table => table.LogicalName == name)?.Keys ?? [];
                var fields = entity.Attributes.ToList();
                foreach (var keyColumnName in keys.SelectMany(key => key.Attributes).Distinct(StringComparer.Ordinal))
                    if (!fields.Any(field => field.LogicalName == keyColumnName))
                        fields.Add(new StringAttributeMetadata { MetadataId = Guid.NewGuid(), LogicalName = keyColumnName, MaxLength = 100 });
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Attributes", fields.ToArray());
                var states = new List<EntityKeyMetadata>();
                foreach (var key in keys)
                {
                    var state = new EntityKeyMetadata
                    {
                        MetadataId = Guid.NewGuid(), LogicalName = key.LogicalName, KeyAttributes = key.Attributes.ToArray()
                    };
                    SchemaMetadataTests.MetadataService.SetResponse(state, "EntityKeyIndexStatus", EntityKeyIndexStatus.Active);
                    states.Add(state);
                }
                SchemaMetadataTests.MetadataService.SetResponse(entity, "Keys", states.ToArray());
                store.Entities.Add(entity);
            }
        }

        /// <summary>同步結清替身後清除本案獨占目錄，不持有任何實機租約。</summary>
        public void Dispose()
        {
            Service.ClearCallbacks();
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
