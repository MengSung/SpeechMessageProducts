/*
 * 檔案整體說明
 *
 * 目的與定位：由第 11 階段正式結構規劃選取最小 DateOnly 取樣，並以 SDK 脫離後的
 * 完整純值辨識唯一新增欄。結果供建立可重播證據，不能作為發布或放寬預設值的依據。
 * 主要流程：用當次組織快照重驗整份結構計畫，只選 new_blockeddate、原主名稱欄及 new_startdate。
 * 不執行 UI 指紋讀回或 UI 操作，因此取證不能單獨替代原部署範圍驗證。
 * 讀回驗證使用建表後、加欄前的完整同表基準，加上兩份獨立讀回及正式建立回應 ID。
 * 完整比對每個舊節點與集合計數，核對新欄的身分、日期行為、格式、稽核、安全、必要性
 * 和標籤。新欄完整原子樹保存為證據，尚未辨識的服務端值不視為核准預設。
 * 信任邊界：來源須由外層在同組織鎖內以現有 SDK 護欄取得，並先保全寫前基準及雜湊。
 * 呼叫端持有租約、鎖與證據檔，本類不執行 SDK、檔案寫入、發布、資料列驗證或清理。
 * 生命週期：只處理三份有界純值及兩棵小型欄位投影，回傳無可變 SDK 物件或背景作業。
 * 取消和任何未知舊節點差異一律停止，外層不得據此原樣重試或刪除已建立的持久元件。
 * 驗證：以合成純值注入異表、非 DateOnly、雙來源差異與父節點漂移，測試結果僅限離線。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>選取及驗證固定的 DateOnly 診斷證據，沒有 SDK 寫入或發布入口。</summary>
internal static class G3DateOnlySampling
{
    /// <summary>固定取樣表，沿用核定產品清單的正式邏輯名稱。</summary>
    internal const string Table = "new_blockeddate";
    /// <summary>固定取樣欄，獨立核對 DateOnly 行為及格式。</summary>
    internal const string Column = "new_startdate";
    private const string Attributes = Table + ".Attributes";
    private const int MaximumSnapshotNodes = 500_000;
    private const long MaximumSnapshotBytes = 64L * 1024 * 1024;

    /// <summary>由當次完整原計畫重算後取出的兩筆只新增操作，主名稱欄隨表建立。</summary>
    internal sealed record Selection(string PlanSha256, Guid OrganizationId, int LanguageCode, SchemaEntity Entity,
        SchemaField Field, SchemaOperation CreateEntity, SchemaOperation CreateAttribute);

    /// <summary>正式建立識別來自本輪兩個 SDK 回應，接續中的失聯或空識別不能由同名回查代填。</summary>
    internal sealed record Receipt(Guid EntityId, Guid PrimaryAttributeId, Guid AttributeId);

    /// <summary>供人工重播的完整新欄純值，並保存原完整計畫雜湊與三份來源的完整純值雜湊。</summary>
    internal sealed record Evidence(string PlanSha256, Guid OrganizationId, Receipt Created,
        string BeforeSha256, string PublishedSha256, string WorkingSha256, bool PublishedContainsSample,
        IReadOnlyDictionary<string, Scalar> RequestedAttribute, IReadOnlyDictionary<string, Scalar> ObservedAttribute);

    /// <summary>驗固定版控定義與當次組織基線。已建立同名表或整份計畫已變動時，不能當作首輪取樣。</summary>
    internal static Selection Select(string repositoryRoot, SchemaPlan plan, SchemaSnapshot before)
    {
        var definition = SchemaFiles.LoadG3ProductPhase(repositoryRoot);
        SchemaPlanner.ValidatePlan(plan, definition, before);
        if (before.Entities.Any(entity => entity.LogicalName == Table))
            throw Invalid();
        var entity = definition.Entities.Single(item => item.LogicalName == Table);
        var field = entity.Fields.Single(item => item.LogicalName == Column);
        if (field is not { Type: "datetime", Behavior: "DateOnly", Format: "DateOnly", Required: true, Secured: false })
            throw Invalid();
        var createEntity = plan.Operations.SingleOrDefault(item => item is { Kind: "CreateEntity", Entity: Table } &&
            item.Id == Guid.Empty && item.Name == entity.PrimaryName) ?? throw Invalid();
        var createColumn = plan.Operations.SingleOrDefault(item => item is { Kind: "CreateAttribute", Entity: Table, Name: Column } &&
            item.Id == Guid.Empty) ?? throw Invalid();
        return new(plan.Sha256, plan.OrganizationId, before.LanguageCode, entity, field, createEntity, createColumn);
    }

    /// <summary>
    /// 建表後基準和工作讀回的所有舊節點必須一致。唯一容許的差異是固定新欄以及欄集合計數加一。
    /// 已發布來源可仍為基準，或已包含同一棵完整新欄原子樹。證據不授權發送 PublishXml。
    /// </summary>
    internal static Evidence Compare(Selection selection, Receipt receipt, Snapshot beforeColumn, Snapshot published,
        Snapshot working, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (selection.Entity.LogicalName != Table || selection.Field.LogicalName != Column ||
            receipt.AttributeId == Guid.Empty || receipt.AttributeId == receipt.EntityId ||
            receipt.AttributeId == receipt.PrimaryAttributeId)
            throw Invalid();
        var sources = new[] { beforeColumn, published, working };
        if (sources.Any(source => source.Values.Count is < 1 or > MaximumSnapshotNodes ||
            source.CapturedBytes is < 0 or > MaximumSnapshotBytes))
            throw Invalid();
        UiMetadataPublicationGuard.RequireCreatedTable(beforeColumn, selection.Entity, receipt.EntityId, receipt.PrimaryAttributeId);
        var root = Attributes + "[id:" + receipt.AttributeId.ToString("D") + "]";
        var expected = SchemaDeploymentEngine.Attribute(selection.Field, selection.Entity.Audit, selection.LanguageCode);
        var delta = new UiMetadataPublicationGuard.SchemaDelta();
        delta.Add(delta.CaptureAttribute(Table, expected, ct), receipt.AttributeId);
        var requested = delta.Additions.Single().Values;
        var observed = CompareSource(beforeColumn, working, root, includesSample: true, ct);
        var publishedContainsSample = published.Values.ContainsKey(root);
        var publishedTree = CompareSource(beforeColumn, published, root, publishedContainsSample, ct);
        if (publishedContainsSample && !observed.SequenceEqual(publishedTree))
            throw Invalid();

        string[] exactPaths =
        [
            "", ".MetadataId", ".LogicalName", ".SchemaName", ".IsManaged", ".AttributeType", ".DateTimeBehavior.Value",
            ".Format", ".RequiredLevel.Value", ".IsAuditEnabled.Value", ".IsSecured",
            FormattableString.Invariant($".DisplayName.LocalizedLabels[lcid:{selection.LanguageCode}].Label"),
            FormattableString.Invariant($".DisplayName.LocalizedLabels[lcid:{selection.LanguageCode}].LanguageCode")
        ];
        foreach (var path in exactPaths)
            if (!observed.TryGetValue(path, out var scalar) || scalar != requested[path])
                throw Invalid();
        if (!observed.TryGetValue(".EntityLogicalName", out var owner) || owner != new Scalar("System.String", Table))
            throw Invalid();

        return new(selection.PlanSha256, selection.OrganizationId, receipt,
            Hash(beforeColumn, ct), Hash(published, ct), Hash(working, ct), publishedContainsSample,
            requested, new ReadOnlyDictionary<string, Scalar>(observed));
    }

    /// <summary>逐項比對來源全樹並保全唯一欄原子樹。少欄、多欄及正式根外任何漂移都拒絕。</summary>
    private static SortedDictionary<string, Scalar> CompareSource(Snapshot baseline, Snapshot observed, string root,
        bool includesSample, CancellationToken ct)
    {
        if (!baseline.Values.TryGetValue(Attributes, out var count) ||
            count is not { Type: "Collection", Value: int fieldCount } || fieldCount is < 1 or >= 2048 ||
            baseline.Values.ContainsKey(root))
            throw Invalid();
        var expectedCount = new Scalar("Collection", fieldCount + (includesSample ? 1 : 0));
        foreach (var pair in baseline.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (!observed.Values.TryGetValue(pair.Key, out var actual) || actual != (pair.Key == Attributes ? expectedCount : pair.Value))
                throw Invalid();
        }
        var added = new SortedDictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var pair in observed.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (baseline.Values.ContainsKey(pair.Key)) continue;
            if (!includesSample || added.Count == 512 ||
                (pair.Key != root && !pair.Key.StartsWith(root + ".", StringComparison.Ordinal)))
                throw Invalid();
            added.Add(pair.Key[root.Length..], pair.Value);
        }
        if (includesSample && !added.ContainsKey(""))
            throw Invalid();
        return added;
    }

    /// <summary>以序號排序完整快照，雜湊不受 SDK 屬性或字典插入順序影響。</summary>
    private static string Hash(Snapshot snapshot, CancellationToken ct)
    {
        var sorted = new SortedDictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var pair in snapshot.Values)
        {
            ct.ThrowIfCancellationRequested();
            sorted.Add(pair.Key, pair.Value);
        }
        var hash = SchemaFiles.HashValue(sorted);
        ct.ThrowIfCancellationRequested();
        return hash;
    }

    /// <summary>結構錯誤只回固定分類，呼叫端的受限證據檔才保存原始投影。</summary>
    private static InvalidDataException Invalid() => new("G3 DateOnly sampling evidence does not match the bounded scope.");
}
