/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 G3-0 種子 Create 計畫對同一教會之既有資料採替代鍵冪等，且不更新已存在列。
 * 主要流程：由固定三份清冊產生 95 筆候選，再以合成 SDK 已發布列投影驗證單一 CreateTransaction、完整重送零寫入與額外非種子列保留。
 * 故障注入與斷言：注入同 key 重複列、欄位漂移、錯誤教會與失效父 Lookup 身分，必須在回傳交易前拒絕；空白選填文字必須符合 Dataverse null 讀回語意。
 * 資源與隔離：只使用短生命週期 Entity、Guid 與記憶體集合，不連線 D365／SQL、不持有鎖或背景工作，也不建立檔案。
 * 驗證限制：本測試證明候選交易形狀，不代表 D365 實體／鍵已發布、已 Active 或種子已實際讀回。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Seed;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 G3 種子只 Create 缺列，重送不改寫既有教會設定或其他測試資料。</summary>
public sealed class Gs2SeedCreatePlanTests
{
    /// <summary>全數缺列時，95 個 Create 依父列在前的清冊次序放入同一交易。</summary>
    [Fact]
    public void Build_AllRowsMissing_UsesOneCreateOnlyTransaction()
    {
        var tenant = Guid.NewGuid();
        var rows = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), tenant);

        var batch = Gs2SeedCreatePlan.Build(rows, [], tenant);

        Assert.Equal(95, batch.CreateCount);
        Assert.Equal(0, batch.ReadbackCount);
        Assert.Equal(95, batch.Transaction.Requests.Count);
        Assert.All(batch.Transaction.Requests, request => Assert.IsType<CreateRequest>(request));
        Assert.Equal("new_servicerole", Assert.IsType<CreateRequest>(batch.Transaction.Requests[0]).Target.LogicalName);
        Assert.Equal("new_conflictgroup", Assert.IsType<CreateRequest>(batch.Transaction.Requests[61]).Target.LogicalName);
        Assert.Equal("new_conflictmember", Assert.IsType<CreateRequest>(batch.Transaction.Requests[66]).Target.LogicalName);
        Assert.Equal("new_leavetype", Assert.IsType<CreateRequest>(batch.Transaction.Requests[86]).Target.LogicalName);
        Assert.True(batch.Transaction.ReturnResponses);
    }

    /// <summary>版控清冊中的空白選填說明不送空字串，以符合 Dataverse 將其讀回為 null 的實際語意。</summary>
    [Fact]
    public void PrepareRows_OmitsEmptyOptionalQualification()
    {
        var rows = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), Guid.NewGuid());
        var emptyDescription = rows.Single(row => row.LogicalName == "new_servicerole" &&
            row.GetAttributeValue<string>("new_code") == "childcare");
        var populatedDescription = rows.Single(row => row.LogicalName == "new_servicerole" &&
            row.GetAttributeValue<string>("new_code") == "worship-chair");

        Assert.False(emptyDescription.Attributes.ContainsKey("new_qualification"));
        Assert.True(populatedDescription.Attributes.ContainsKey("new_qualification"));
    }

    /// <summary>既有 95 列按正式 alternate key 逐欄相符時，重送不產生任何 SDK request。</summary>
    [Fact]
    public void Build_ExactExistingRows_IsIdempotentWithoutUpdates()
    {
        var tenant = Guid.NewGuid();
        var candidates = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), tenant);
        var existing = Materialize(candidates);

        var batch = Gs2SeedCreatePlan.Build(candidates, existing, tenant);

        Assert.Equal(0, batch.CreateCount);
        Assert.Equal(95, batch.ReadbackCount);
        Assert.Empty(batch.Transaction.Requests);
    }

    /// <summary>同一 alternate key 的已存值偏離版本化清冊時拒絕，不以第二筆或 Update 掩蓋人工差異。</summary>
    [Fact]
    public void Build_ExistingSeedValueDrift_RejectsWholeBatch()
    {
        var tenant = Guid.NewGuid();
        var candidates = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), tenant);
        var existing = Materialize(candidates);
        var role = existing.Single(row => row.LogicalName == "new_servicerole" &&
            row.GetAttributeValue<string>("new_code") == "worship-chair");
        role["new_name"] = "人工調整名稱";

        var failure = Assert.Throws<Gs2SeedMismatchException>(() => Gs2SeedCreatePlan.Build(candidates, existing, tenant));
        Assert.Equal("new_servicerole", failure.Entity);
        Assert.Equal("role|worship-chair", failure.SeedIdentity);
        Assert.Equal("new_name", failure.Attribute);
    }

    /// <summary>同一替代鍵若讀回多筆列，先拒絕而不推測哪筆為權威資料。</summary>
    [Fact]
    public void Build_DuplicateExistingAlternateKey_RejectsWholeBatch()
    {
        var tenant = Guid.NewGuid();
        var candidates = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), tenant);
        var existing = Materialize(candidates);
        var duplicate = Materialize(candidates.Take(1).ToArray()).Single();
        existing.Add(duplicate);

        Assert.Throws<InvalidDataException>(() => Gs2SeedCreatePlan.Build(candidates, existing, tenant));
    }

    /// <summary>同名但使用另一個教會或其他 seed key 的列不會被覆寫、去重或併入本批。</summary>
    [Fact]
    public void Build_RejectsForeignTenantAndKeepsUnrelatedSameNameRowSeparate()
    {
        var tenant = Guid.NewGuid();
        var candidates = Gs2SeedCommand.PrepareRows(DeploymentCli.FindRepositoryRoot(), tenant);
        var existing = Materialize(candidates);
        var extra = Clone(candidates[0]);
        extra.Id = Guid.NewGuid();
        extra["new_tenantid"] = new EntityReference("account", tenant);
        extra["new_code"] = "manual-service-role";
        extra["statecode"] = new OptionSetValue(0);
        existing.Add(extra);

        var batch = Gs2SeedCreatePlan.Build(candidates, existing, tenant);
        Assert.Equal(0, batch.CreateCount);
        Assert.Equal(95, batch.ReadbackCount);
        Assert.Contains(existing, row => row.Id == extra.Id && row.GetAttributeValue<string>("new_code") == "manual-service-role");

        var foreign = Materialize(candidates);
        foreign[0]["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
        Assert.Throws<InvalidDataException>(() => Gs2SeedCreatePlan.Build(candidates, foreign, tenant));
    }

    /// <summary>依清冊父列身份建立僅供本測試的正式 GUID 關聯投影，確保重送比對不依賴名稱文字。</summary>
    private static List<Entity> Materialize(IReadOnlyList<Entity> candidates)
    {
        var roleIds = candidates.Where(row => row.LogicalName == "new_servicerole")
            .ToDictionary(row => row.GetAttributeValue<string>("new_code")!, _ => Guid.NewGuid(), StringComparer.Ordinal);
        var groupIds = candidates.Where(row => row.LogicalName == "new_conflictgroup")
            .ToDictionary(row => row.GetAttributeValue<string>("new_code")!, _ => Guid.NewGuid(), StringComparer.Ordinal);
        var result = new List<Entity>(candidates.Count);
        foreach (var source in candidates)
        {
            var row = Clone(source);
            row.Id = source.LogicalName switch
            {
                "new_servicerole" => roleIds[source.GetAttributeValue<string>("new_code")!],
                "new_conflictgroup" => groupIds[source.GetAttributeValue<string>("new_code")!],
                _ => Guid.NewGuid()
            };
            row["statecode"] = new OptionSetValue(0);
            foreach (var (attribute, ids) in new[]
                     {
                         ("new_conflictgroupid", groupIds),
                         ("new_serviceroleid", roleIds)
                     })
            {
                if (row.GetAttributeValue<EntityReference>(attribute) is { } reference &&
                    reference.KeyAttributes.TryGetValue("new_code", out var rawCode) && rawCode is string code)
                    row[attribute] = new EntityReference(reference.LogicalName, ids[code]);
            }
            result.Add(row);
        }
        return result;
    }

    /// <summary>建立測試案例獨有的深拷貝；SDK來源物件不與被測規劃器共享可變集合。</summary>
    private static Entity Clone(Entity source)
    {
        var clone = new Entity(source.LogicalName, source.Id);
        foreach (var pair in source.Attributes)
        {
            clone[pair.Key] = pair.Value switch
            {
                EntityReference reference => CloneReference(reference),
                OptionSetValue option => new OptionSetValue(option.Value),
                _ => pair.Value
            };
        }
        return clone;
    }

    /// <summary>複製 Lookup 身分與 alternate key 欄位，讓 fixture 不保留原候選的可變引用。</summary>
    private static EntityReference CloneReference(EntityReference source)
    {
        var clone = new EntityReference(source.LogicalName, source.Id);
        foreach (var pair in source.KeyAttributes) clone.KeyAttributes.Add(pair.Key, pair.Value);
        return clone;
    }
}
