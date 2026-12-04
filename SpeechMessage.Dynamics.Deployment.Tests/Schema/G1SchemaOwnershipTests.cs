/*
檔案整體說明

目的與定位：依線 C 的 C-005 核定，界定部署測試的原有結構和 G1 phase 9 結構，防止驗收缺漏或重複歸屬，並保護 G1 教會實體稽核設定。
主要功能與流程：原有投影保留 phase 1–8 的實體、欄位與索引。G1 新表以主名稱欄位的 phase 識別，欄位依自身 phase，索引依參與欄位的最高 phase 識別。既有實體的 G1 新欄位仍由 G1 驗收。既有 D365 實體若到 G1 才首次列入 schema，則由 G1 確認實體身分及方案納入。list 的既有表身分與 phase 9 欄位均由 G1 讀回驗收。
使用邊界與維護：正式部署仍使用完整宣告。F3 歷史前置對 F9 的單一豁免只在該前置入口套用，不能用於排除歸屬或 G1 批次的完整讀回。
輸入輸出與依賴：純投影借用本案已驗證 SchemaDefinition，回傳區域定義與邏輯名稱，不持有連線、秘密、背景工作或跨組織快取。
失敗處理與維護驗證：對三組織正式清單平鋪實體、欄位及索引。逐項核對兩份歸屬的聯集和交集，再以缺項、重複及額外身份注入證明拒絕。這些測試不執行實機。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>分隔 C-005 驗收歸屬，按正式邏輯身份追查每項宣告，所有集合皆為單案資料。</summary>
public sealed class G1SchemaOwnershipTests
{
    internal const int OriginalPhase = 8;
    internal const int G1Phase = 9;

    /// <summary>原有驗收只投影 phase 1–8 有受管欄位的實體與可完整比對的原有鍵。</summary>
    internal static SchemaDefinition OriginalStructure(SchemaDefinition schema)
    {
        var original = schema.Entities.Where(entity => entity.Fields.Any(field => field.Phase <= OriginalPhase));
        return schema with
        {
            ActivePhase = OriginalPhase,
            Entities = original.Select(entity =>
            {
                var fields = entity.Fields.Where(field => field.Phase <= OriginalPhase).ToArray();
                var names = fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal);
                return entity with
                {
                    Fields = fields,
                    Keys = entity.Keys.Where(key => key.Attributes.All(names.Contains)).ToArray()
                };
            }).ToArray(),
            Views = [],
            Forms = []
        };
    }

    /// <summary>枚舉 G1 宣告的實體身分、欄位與索引。首次受管的既有表由 G1 驗證其存在及方案根元件。</summary>
    internal static IEnumerable<SchemaIdentity> G1Items(SchemaDefinition schema)
    {
        foreach (var entity in schema.Entities)
        {
            var g1Entity = entity.IsNew
                ? entity.Fields.Any(field => field.LogicalName == entity.PrimaryName && field.Phase == G1Phase)
                : entity.Fields.Any(field => field.Phase == G1Phase) &&
                  entity.Fields.All(field => field.Phase >= G1Phase);
            if (g1Entity)
                yield return new("entity", entity.LogicalName, entity.LogicalName);
            foreach (var field in entity.Fields.Where(field => field.Phase == G1Phase))
                yield return new("field", entity.LogicalName, field.LogicalName);
            var phases = entity.Fields.ToDictionary(field => field.LogicalName, field => field.Phase, StringComparer.Ordinal);
            foreach (var key in entity.Keys.Where(key => key.Attributes.Max(attribute => phases[attribute]) == G1Phase))
                yield return new("key", entity.LogicalName, key.LogicalName);
        }
    }

    /// <summary>正式 phase 9 清單的每個實體、欄位、索引皆有且只有一個驗收歸屬。G1 不會以空清單通過。</summary>
    [Theory]
    [InlineData("goodshepherd20", 9, 9)]
    [InlineData("construction", 5, 6)]
    [InlineData("association", 5, 6)]
    public void SchemaOwnership_EveryEntityFieldAndKeyBelongsToExactlyOneAcceptance(
        string organization, int g1EntityCount, int g1KeyCount)
    {
        using var fixture = SchemaLayerFixture.FromRepository();
        var schema = SchemaFiles.LoadForOrganization(fixture.Root, organization);
        Assert.Equal(G1Phase, schema.ActivePhase);
        var original = OriginalStructure(schema);
        SchemaFiles.Validate(original);
        var additions = G1Items(schema).ToArray();
        var originalItems = Items(original).ToArray();
        Assert.True(ExactOwnership(Items(schema), originalItems, additions));
        Assert.Equal(g1EntityCount, additions.Count(item => item.Kind == "entity"));
        Assert.Equal(g1KeyCount, additions.Count(item => item.Kind == "key"));
        var existingList = new SchemaIdentity("entity", "list", "list");
        Assert.DoesNotContain(existingList, originalItems);
        if (organization == "goodshepherd20")
            Assert.Contains(existingList, additions);
        else
            Assert.DoesNotContain(existingList, additions);
        Assert.Contains(new SchemaIdentity("field", "new_linechannel", "new_suspendedadminrichmenuid"), additions);
        Assert.Contains(new SchemaIdentity("field", "account", "new_applicationid"), additions);
    }

    /// <summary>
    /// C-020 的平台鍵在三份有效組織清單都必須完整保留四個欄位。
    /// 本案只讀本機清單；任一欄位缺漏、重複或順序錯誤都會讓精確斷言失敗。
    /// </summary>
    [Theory]
    [InlineData("goodshepherd20")]
    [InlineData("construction")]
    [InlineData("association")]
    public void SchemaOwnership_MenuSetKeyIncludesChannel(string organization)
    {
        using var fixture = SchemaLayerFixture.FromRepository();
        var schema = SchemaFiles.LoadForOrganization(fixture.Root, organization);
        var menuSet = Assert.Single(schema.Entities, entity => entity.LogicalName == "new_menuset");
        var key = Assert.Single(menuSet.Keys, candidate => candidate.LogicalName == "new_ak_menuset");
        Assert.Equal(["new_tenantid", "new_channelid", "new_menurole", "new_templateversion"], key.Attributes);
    }

    /// <summary>
    /// GS2-AUD-001 依主名稱欄取得 G1 新表，再驗每個帶教會欄的 UserOwned 實體已宣告稽核。
    /// 欄位只依邏輯名稱納入，避免型別或必填宣告退化時，被稽核測試一併排除。
    /// 本案只讀本機三組織清單，並以匯入批次存在防止空集合通過。
    /// </summary>
    [Theory]
    [InlineData("goodshepherd20")]
    [InlineData("construction")]
    [InlineData("association")]
    public void SchemaOwnership_G1UserOwnedTenantEntitiesEnableAudit(string organization)
    {
        using var fixture = SchemaLayerFixture.FromRepository();
        var schema = SchemaFiles.LoadForOrganization(fixture.Root, organization);
        var g1EntityNames = G1Items(schema).Where(item => item.Kind == "entity")
            .Select(item => item.Entity).ToHashSet(StringComparer.Ordinal);
        var tenantEntities = schema.Entities.Where(entity => g1EntityNames.Contains(entity.LogicalName) &&
            entity.OwnershipType == "UserOwned" &&
            entity.Fields.Any(field => field.LogicalName == "new_tenantid")).ToArray();

        Assert.Contains(tenantEntities, entity => entity.LogicalName == "new_importjob");
        Assert.All(tenantEntities, entity => Assert.True(entity.Audit, $"{organization}/{entity.LogicalName} 必須啟用稽核"));
    }

    /// <summary>合成各一筆欄位與索引，改變歸屬後直接斷言缺項、重複與額外身份都不會通過。</summary>
    [Fact]
    public void SchemaOwnership_RejectsMissingDuplicateAndUnexpectedIdentities()
    {
        var original = new SchemaIdentity("field", "new_linechannel", "new_capacity");
        var addition = new SchemaIdentity("key", "new_menuset", "new_ak_menuset");
        SchemaIdentity[] expected = [original, addition];
        Assert.True(ExactOwnership(expected, [original], [addition]));
        Assert.False(ExactOwnership(expected, [original], []));
        Assert.False(ExactOwnership(expected, [original], [addition, original]));
        Assert.False(ExactOwnership(expected, [original, original], [addition]));
        Assert.False(ExactOwnership(expected, [original], [addition, new("entity", "new_unexpected", "new_unexpected")]));
    }

    /// <summary>依正式邏輯名稱平鋪完整定義，不用顯示名稱或集合順序判定身份。</summary>
    private static IEnumerable<SchemaIdentity> Items(SchemaDefinition schema)
    {
        foreach (var entity in schema.Entities)
        {
            yield return new("entity", entity.LogicalName, entity.LogicalName);
            foreach (var field in entity.Fields)
                yield return new("field", entity.LogicalName, field.LogicalName);
            foreach (var key in entity.Keys)
                yield return new("key", entity.LogicalName, key.LogicalName);
        }
    }

    /// <summary>逐項移除期待身份，因此未宣告、重複或無歸屬皆會失敗，不以先去重掩蓋問題。</summary>
    private static bool ExactOwnership(IEnumerable<SchemaIdentity> expected,
        IEnumerable<SchemaIdentity> original, IEnumerable<SchemaIdentity> additions)
    {
        var unassigned = new HashSet<SchemaIdentity>();
        foreach (var item in expected)
            if (!unassigned.Add(item)) return false;
        foreach (var item in original.Concat(additions))
            if (!unassigned.Remove(item)) return false;
        return unassigned.Count == 0;
    }

    /// <summary>只保存 metadata 邏輯身份的純值，實體名稱在不同元件種類之間不互相覆蓋。</summary>
    internal sealed record SchemaIdentity(string Kind, string Entity, string Name);
}
