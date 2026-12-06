/*
 * 檔案整體說明
 *
 * 目的與定位：測試 G3 限定取樣的正常計畫及完整雙來源純值比較，不建立 SDK 連線。
 * 主要流程：用已保全的前期匯出重算最小取樣範圍。其他案例由正式欄位工廠產生寫前純值，
 * 模擬建表後的基準、工作讀回及已發布讀回。刻意注入錯誤日期行為、格式、正式身分、
 * 舊節點漂移、未知同層成員、欄數與兩來源差異。
 * 斷言：固定兩筆核定操作和非空識別、所有舊節點一致，未知新欄輔助值留在取證中，
 * 完整來源雜湊不受輸入順序影響，取證結果不保留可變來源。
 * 邊界與生命週期：每案獨占純值字典，無測試資料列、寫入、網路、背景作業或租約。
 * 歷史匯出僅由明示環境變數定位，正式讀取器關閉檔案後回傳單案純值。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>離線驗最小採樣、範圍拒絕、兩來源及全樹保全。</summary>
public sealed class G3DateOnlySamplingTests
{
    private const string Entity = "new_blockeddate";
    private const string Field = "new_startdate";
    private const string Attributes = Entity + ".Attributes";

    /// <summary>從實測舊快照重算正式計畫，只選同一張核定表和一個核定欄，拒絕舊計畫及部分既有表續作。</summary>
    [G3PriorExportFact]
    public void G3_Sampling_Selects_Only_Two_Approved_Creates()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var before = SchemaFiles.ReadBeforeSnapshot(Environment.GetEnvironmentVariable("GS2_G3_PRIOR_EXPORT")!);
        var definition = SchemaFiles.LoadG3ProductPhase(root);
        var savedPlan = Environment.GetEnvironmentVariable("GS2_G3_SAMPLING_PLAN");
        var plan = string.IsNullOrWhiteSpace(savedPlan)
            ? SchemaPlanner.Create(definition, before, DateTimeOffset.UnixEpoch)
            : SchemaFiles.ReadPlan(savedPlan);
        var sample = G3DateOnlySampling.Select(root, plan, before);
        Assert.Equal(plan.Sha256, sample.PlanSha256);
        Assert.Equal(before.OrganizationId, sample.OrganizationId);
        Assert.Equal(new SchemaOperation("CreateEntity", Entity, "new_name", Guid.Empty), sample.CreateEntity);
        Assert.Equal(new SchemaOperation("CreateAttribute", Entity, Field, Guid.Empty), sample.CreateAttribute);
        Assert.Equal("DateOnly", sample.Field.Behavior);
        Assert.Equal("DateOnly", sample.Field.Format);

        var foreign = before with { OrganizationId = Guid.NewGuid() };
        Assert.Throws<InvalidDataException>(() => G3DateOnlySampling.Select(root, plan, foreign));
        var existing = before with
        {
            Entities = [.. before.Entities, new(Guid.NewGuid(), Entity, Entity + "id", "new_name", "UserOwned",
                true, true, false, [], [])]
        };
        Assert.Throws<InvalidDataException>(() => G3DateOnlySampling.Select(root, plan, existing));
        var altered = plan with { Operations = [sample.CreateAttribute], Sha256 = "" };
        altered = altered with { Sha256 = SchemaFiles.HashValue(altered) };
        Assert.Throws<InvalidDataException>(() => G3DateOnlySampling.Select(root, altered, before));
    }

    /// <summary>只有同一個正式欄新增，完整原子樹可脫離輸入保存，發布來源是否包含欄位如實記錄。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void G3_Sampling_Preserves_Complete_Observed_Attribute(bool publishedHasField)
    {
        var fixture = Case();
        var published = publishedHasField ? fixture.Working : fixture.Before;
        var proof = Compare(fixture, published, fixture.Working);
        Assert.Equal(publishedHasField, proof.PublishedContainsSample);
        Assert.Equal(fixture.Receipt, proof.Created);
        Assert.Equal(new Scalar("System.Int32", 12345), proof.ObservedAttribute[".ColumnNumber"]);
        Assert.Equal(new Scalar("System.String", "合成輔助收據"), proof.ObservedAttribute[".FutureSdkMember"]);
        Assert.False(proof.RequestedAttribute.ContainsKey(".FutureSdkMember"));
        Assert.Equal(fixture.Working.Count - fixture.Before.Count, proof.ObservedAttribute.Count);
        var shuffled = fixture.Working.Reverse().ToDictionary(StringComparer.Ordinal);
        Assert.Equal(proof.WorkingSha256, Compare(fixture, published, shuffled).WorkingSha256);
        Assert.NotEqual(proof.BeforeSha256, proof.WorkingSha256);
        Assert.Equal(publishedHasField ? proof.WorkingSha256 : proof.BeforeSha256, proof.PublishedSha256);
        fixture.Working.Clear();
        Assert.Equal(new Scalar("System.Int32", 12345), proof.ObservedAttribute[".ColumnNumber"]);
    }

    /// <summary>錯日期語意、正式身分、舊欄、兩來源輔助值、漏欄、額外元件和集合計數都拒絕取樣。</summary>
    [Theory]
    [InlineData("behavior")]
    [InlineData("format")]
    [InlineData("response")]
    [InlineData("old-field")]
    [InlineData("published-only-drift")]
    [InlineData("different-sources")]
    [InlineData("sibling")]
    [InlineData("count")]
    [InlineData("missing")]
    [InlineData("audit")]
    public void G3_Sampling_Rejects_Out_Of_Scope_Or_Inconsistent_Wire(string fault)
    {
        var fixture = Case();
        var published = new Dictionary<string, Scalar>(fixture.Working, StringComparer.Ordinal);
        var working = fixture.Working;
        switch (fault)
        {
            case "behavior": SetBoth(".DateTimeBehavior.Value", new("System.String", "UserLocal")); break;
            case "format": SetBoth(".Format", new(typeof(DateTimeFormat).FullName!, (long)DateTimeFormat.DateAndTime)); break;
            case "response": SetBoth(".MetadataId", new("System.Guid", Guid.NewGuid())); break;
            case "old-field": working[Entity + ".DisplayName"] = new("System.String", "舊表遭更動"); break;
            case "published-only-drift": published["account" + ".Changed"] = new("System.Boolean", true); break;
            case "different-sources": published[fixture.Root + ".ColumnNumber"] = new("System.Int32", 12346); break;
            case "sibling": working[Attributes + "[id:" + Guid.NewGuid().ToString("D") + "]"] = new("Contract", "other"); break;
            case "count": working[Attributes] = new("Collection", 1); break;
            case "missing": working.Remove(fixture.Root + ".IsSecured"); break;
            case "audit": SetBoth(".IsAuditEnabled.Value", new("System.Boolean", false)); break;
        }
        Assert.Throws<InvalidDataException>(() => Compare(fixture, published, working));

        void SetBoth(string path, Scalar value) => published[fixture.Root + path] = working[fixture.Root + path] = value;
    }

    /// <summary>取消時不讀取或回傳部分證據。</summary>
    [Fact]
    public void G3_Sampling_Stops_On_Cancellation()
    {
        var fixture = Case();
        Assert.Throws<OperationCanceledException>(() => G3DateOnlySampling.Compare(fixture.Selection, fixture.Receipt,
            new(fixture.Before), new(fixture.Before), new(fixture.Working), new CancellationToken(canceled: true)));
    }

    /// <summary>將同一輪合成範圍與正式欄位收據交給真實差異驗證器。</summary>
    private static G3DateOnlySampling.Evidence Compare(Fixture fixture, Dictionary<string, Scalar> published,
        Dictionary<string, Scalar> working) => G3DateOnlySampling.Compare(fixture.Selection, fixture.Receipt,
            new Snapshot(fixture.Before), new Snapshot(published), new Snapshot(working), CancellationToken.None);

    /// <summary>使用正式 SDK 產生器準備完整欄位純值，服務端衍生值完全使用合成資料。</summary>
    private static Fixture Case()
    {
        var table = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot()).Entities.Single(item => item.LogicalName == Entity);
        var field = table.Fields.Single(item => item.LogicalName == Field);
        const int language = 1028;
        var selection = new G3DateOnlySampling.Selection("synthetic-plan", Guid.NewGuid(), language, table, field,
            new("CreateEntity", Entity, table.PrimaryName, Guid.Empty), new("CreateAttribute", Entity, Field, Guid.Empty));
        var receipt = new G3DateOnlySampling.Receipt(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var primary = Attributes + "[id:" + receipt.PrimaryAttributeId.ToString("D") + "]";
        var before = new Dictionary<string, Scalar>(StringComparer.Ordinal)
        {
            [Entity] = new("Contract", typeof(EntityMetadata).FullName),
            [Entity + ".MetadataId"] = new("System.Guid", receipt.EntityId),
            [Entity + ".LogicalName"] = new("System.String", Entity),
            [Entity + ".PrimaryNameAttribute"] = new("System.String", table.PrimaryName),
            [Entity + ".OwnershipType"] = new(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned),
            [Entity + ".IsAuditEnabled.Value"] = new("System.Boolean", true),
            [Attributes] = new("Collection", 1),
            [primary] = new("Contract", typeof(StringAttributeMetadata).FullName),
            [primary + ".MetadataId"] = new("System.Guid", receipt.PrimaryAttributeId),
            [primary + ".LogicalName"] = new("System.String", table.PrimaryName)
        };
        var root = Attributes + "[id:" + receipt.AttributeId.ToString("D") + "]";
        var candidate = new UiMetadataPublicationGuard.SchemaDelta();
        candidate.Add(candidate.CaptureAttribute(Entity, SchemaDeploymentEngine.Attribute(field, table.Audit, language),
            CancellationToken.None), receipt.AttributeId);
        var working = new Dictionary<string, Scalar>(before, StringComparer.Ordinal) { [Attributes] = new("Collection", 2) };
        foreach (var pair in candidate.Additions.Single().Values) working.Add(root + pair.Key, pair.Value);
        working[root + ".EntityLogicalName"] = new("System.String", Entity);
        working[root + ".ColumnNumber"] = new("System.Int32", 12345);
        working.Add(root + ".FutureSdkMember", new("System.String", "合成輔助收據"));
        return new(selection, receipt, before, working, root);
    }

    /// <summary>單案的三份純值來源，測試結束即釋放且不包含憑證與可釋放資源。</summary>
    private sealed record Fixture(G3DateOnlySampling.Selection Selection, G3DateOnlySampling.Receipt Receipt,
        Dictionary<string, Scalar> Before, Dictionary<string, Scalar> Working, string Root);
}
