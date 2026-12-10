/*
 * 檔案整體說明
 *
 * 目的與定位：為 G3-0 服事角色、互斥群組、群組成員與假別種子，將權威清冊候選和同教會已發布列比對成只建立計畫。
 * 主要流程：以各表明列的 Active alternate key 建立穩定業務身份；既有列只有在所有清冊擁有欄位及教會 Lookup 完全相符時重用，
 * 缺列才產生 CreateRequest，並依角色／群組先於互斥成員的順序放入一個 ExecuteTransactionRequest。
 * 安全與隔離：輸入只含單一已核對測試教會的候選及讀回純值，不查 SDK、不持有租約／鎖、不改既有列，也不快取跨呼叫狀態。
 * 失敗處理：未知列、重複 key、錯教會、種子值漂移、無法解析互斥參照或空候選均拒絕整批，不以 Upsert 覆寫營運調整。
 * 驗證方式：合成測試注入完整重送、不同 ID 同 key 衝突、欄位漂移與額外非種子列，確認建立清單穩定且保留其他記錄。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace SpeechMessage.Dynamics.Deployment.Seed;

/// <summary>G3-0 種子 Create 交易的純值規劃器，不執行或授權 D365 寫入。</summary>
internal static class Gs2SeedCreatePlan
{
    /// <summary>依同一教會的既有列建立缺少種子列的原子 Create 批次。</summary>
    /// <param name="expectedRows">固定清冊投影出的完整候選。</param>
    /// <param name="existingRows">限定單一 test tenant 的四個種子實體讀回列。</param>
    /// <param name="tenantId">已核對的正式測試教會 Account GUID。</param>
    /// <returns>含單一交易、精確新建數與已驗重用數的純值結果。</returns>
    internal static Gs2SeedCreateBatch Build(IReadOnlyList<Entity> expectedRows, IReadOnlyList<Entity> existingRows, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(expectedRows);
        ArgumentNullException.ThrowIfNull(existingRows);
        if (tenantId == Guid.Empty || expectedRows.Count != 95)
            throw Invalid();

        var expectedKeys = new HashSet<string>(StringComparer.Ordinal);
        var existingByKey = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var roleIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var groupIds = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var row in expectedRows)
        {
            RequireTenant(row, tenantId);
            var key = Identity(row, roleIds, groupIds, allowUnresolvedReferences: true);
            if (!expectedKeys.Add(key)) throw Invalid();
        }

        foreach (var row in existingRows)
        {
            RequireTenant(row, tenantId);
            if (row.Id == Guid.Empty) throw Invalid();
            if (row.LogicalName == "new_servicerole") AddUnique(roleIds, RequiredString(row, "new_code"), row.Id);
            if (row.LogicalName == "new_conflictgroup") AddUnique(groupIds, RequiredString(row, "new_code"), row.Id);
        }

        foreach (var row in existingRows)
        {
            var key = Identity(row, roleIds, groupIds, allowUnresolvedReferences: false);
            if (!existingByKey.TryAdd(key, row)) throw Invalid();
        }

        var requests = new OrganizationRequestCollection();
        var created = 0;
        var reused = 0;
        var verifiedRows = new List<Gs2SeedVerifiedRow>(expectedRows.Count);
        foreach (var expected in expectedRows)
        {
            var key = Identity(expected, roleIds, groupIds, allowUnresolvedReferences: true);
            if (existingByKey.TryGetValue(key, out var existing))
            {
                RequireEquivalent(expected, existing, roleIds, groupIds, tenantId);
                verifiedRows.Add(new Gs2SeedVerifiedRow(existing.LogicalName, existing.Id, key));
                reused++;
                continue;
            }

            requests.Add(new CreateRequest { Target = CloneForCreate(expected) });
            verifiedRows.Add(new Gs2SeedVerifiedRow(expected.LogicalName, Guid.Empty, key));
            created++;
        }

        return new Gs2SeedCreateBatch(new ExecuteTransactionRequest
            {
                Requests = requests,
                ReturnResponses = true
            }, created, reused, verifiedRows.AsReadOnly());
    }

    private static string Identity(Entity row, IReadOnlyDictionary<string, Guid> roleIds,
        IReadOnlyDictionary<string, Guid> groupIds, bool allowUnresolvedReferences)
    {
        return row.LogicalName switch
        {
            "new_servicerole" => "role|" + RequiredString(row, "new_code"),
            "new_conflictgroup" => "group|" + RequiredString(row, "new_code"),
            "new_leavetype" => "leave|" + RequiredString(row, "new_code") + "|" +
                row.GetAttributeValue<int>("new_version").ToString(CultureInfo.InvariantCulture),
            "new_conflictmember" => "member|" + ReferenceCode(row, "new_conflictgroupid", groupIds, allowUnresolvedReferences) + "|" +
                ReferenceCode(row, "new_serviceroleid", roleIds, allowUnresolvedReferences),
            _ => throw Invalid()
        };
    }

    private static string ReferenceCode(Entity row, string attribute, IReadOnlyDictionary<string, Guid> identities,
        bool allowUnresolvedReferences)
    {
        var reference = row.GetAttributeValue<EntityReference>(attribute);
        if (reference is null) throw Invalid();
        if (reference.KeyAttributes.TryGetValue("new_code", out var rawCode) && rawCode is string code && code.Length is > 0 and <= 50)
            return code;
        if (!allowUnresolvedReferences && reference.Id != Guid.Empty)
        {
            var match = identities.SingleOrDefault(pair => pair.Value == reference.Id);
            if (!string.IsNullOrEmpty(match.Key)) return match.Key;
        }
        throw Invalid();
    }

    private static void RequireEquivalent(Entity expected, Entity existing, IReadOnlyDictionary<string, Guid> roleIds,
        IReadOnlyDictionary<string, Guid> groupIds, Guid tenantId)
    {
        if (existing.LogicalName != expected.LogicalName || existing.Id == Guid.Empty ||
            existing.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            existing.GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenantId)
            throw Invalid();

        foreach (var pair in expected.Attributes)
        {
            if (!existing.Attributes.TryGetValue(pair.Key, out var actual) || !EquivalentValue(pair.Value, actual, roleIds, groupIds))
                throw new Gs2SeedMismatchException(expected.LogicalName,
                    Identity(expected, roleIds, groupIds, allowUnresolvedReferences: true), pair.Key, pair.Value, actual);
        }
    }

    private static bool EquivalentValue(object? expected, object? actual, IReadOnlyDictionary<string, Guid> roleIds,
        IReadOnlyDictionary<string, Guid> groupIds)
    {
        if (expected is EntityReference expectedReference)
        {
            if (actual is not EntityReference actualReference || actualReference.LogicalName != expectedReference.LogicalName)
                return false;
            if (expectedReference.Id != Guid.Empty) return actualReference.Id == expectedReference.Id;
            var map = expectedReference.LogicalName switch
            {
                "new_conflictgroup" => groupIds,
                "new_servicerole" => roleIds,
                _ => null
            };
            return expectedReference.KeyAttributes.TryGetValue("new_code", out var codeValue) && codeValue is string code &&
                map is not null && map.TryGetValue(code, out var expectedId) && actualReference.Id == expectedId;
        }
        if (expected is OptionSetValue expectedOption)
            return actual is OptionSetValue actualOption && actualOption.Value == expectedOption.Value;
        if (expected is DateTime expectedDate)
            return actual is DateTime actualDate && actualDate.Ticks == expectedDate.Ticks;
        return Equals(expected, actual);
    }

    private static Entity CloneForCreate(Entity candidate)
    {
        if (candidate.Id != Guid.Empty) throw Invalid();
        var clone = new Entity(candidate.LogicalName);
        foreach (var pair in candidate.Attributes)
            clone[pair.Key] = CloneValue(pair.Value);
        return clone;
    }

    private static object? CloneValue(object? value) => value switch
    {
        EntityReference reference => CloneReference(reference),
        OptionSetValue option => new OptionSetValue(option.Value),
        _ => value
    };

    private static EntityReference CloneReference(EntityReference source)
    {
        var clone = new EntityReference(source.LogicalName, source.Id);
        foreach (var pair in source.KeyAttributes) clone.KeyAttributes.Add(pair.Key, pair.Value);
        return clone;
    }

    private static void RequireTenant(Entity row, Guid tenantId)
    {
        if (row is null || row.LogicalName is not ("new_servicerole" or "new_conflictgroup" or "new_conflictmember" or "new_leavetype") ||
            row.GetAttributeValue<EntityReference>("new_tenantid")?.Id != tenantId)
            throw Invalid();
    }

    private static string RequiredString(Entity row, string attribute) =>
        row.GetAttributeValue<string>(attribute) is { Length: > 0 and <= 100 } value ? value : throw Invalid();

    private static void AddUnique(IDictionary<string, Guid> map, string code, Guid id)
    {
        if (id == Guid.Empty || !map.TryAdd(code, id)) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("G3 seed identity or values conflict with the verified test church.");
}

/// <summary>同一教會種子批次的執行計畫；候選交易由呼叫端持有，不共享可變資料。</summary>
/// <param name="Transaction">只含新列 Create 的單一原子交易。</param>
/// <param name="CreateCount">本次預計新建數。</param>
/// <param name="ReadbackCount">已逐欄核對並保留的既有種子數。</param>
/// <param name="VerifiedRows">候選順序對應的穩定身份與讀回正式 GUID；未提交前新列 GUID 為空。</param>
internal sealed record Gs2SeedCreateBatch(ExecuteTransactionRequest Transaction, int CreateCount, int ReadbackCount,
    IReadOnlyList<Gs2SeedVerifiedRow> VerifiedRows);

/// <summary>一筆已依穩定 seed 身分比對的純值回執，不包含教會名稱、會友資料或 SDK 物件。</summary>
/// <param name="Entity">固定清冊中的實體邏輯名稱。</param>
/// <param name="Id">資料庫正式列識別；規劃階段尚未讀回時為空 GUID。</param>
/// <param name="SeedIdentity">依該實體 alternate key 欄位形成的固定識別文字。</param>
internal sealed record Gs2SeedVerifiedRow(string Entity, Guid Id, string SeedIdentity);

/// <summary>只攜帶固定清冊的實體與穩定種子識別，供 CLI 診斷值不符而不輸出資料列本文或教會個資。</summary>
/// <param name="entity">固定 G3-0 清冊的實體邏輯名稱。</param>
/// <param name="seedIdentity">由版控 seed code 及關聯 code 組成的非個資身份。</param>
/// <param name="attribute">出現值差異的固定清冊欄位邏輯名稱。</param>
/// <param name="expected">固定清冊中的候選欄值。</param>
/// <param name="actual">D365 唯讀查回的欄值。</param>
internal sealed class Gs2SeedMismatchException(string entity, string seedIdentity, string attribute, object? expected, object? actual)
    : Exception("G3 seed data differs from its versioned source.")
{
    internal string Entity { get; } = entity;
    internal string SeedIdentity { get; } = seedIdentity;
    internal string Attribute { get; } = attribute;
    internal string ExpectedShape { get; } = Describe(expected);
    internal string ActualShape { get; } = Describe(actual);

    private static string Describe(object? value) => value switch
    {
        string text => "string:length=" + text.Length.ToString(CultureInfo.InvariantCulture) + ";sha256=" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
        OptionSetValue option => "option=" + option.Value.ToString(CultureInfo.InvariantCulture),
        DateTime date => "datetime-ticks=" + date.Ticks.ToString(CultureInfo.InvariantCulture),
        EntityReference reference => "lookup=" + reference.LogicalName,
        null => "null",
        _ => value.GetType().Name
    };
}
