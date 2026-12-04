/*
檔案整體說明
目的與定位：本檔提供好牧人 2.0 G1-0b 與 G2-0 共用的 Schema_AddOnly_BeforeAfterExport 讀回斷言，以及獨立的離線回歸測試。
主要功能與流程：從 GS2_D365_EXPORT_BEFORE／AFTER 指定的 metadata.json 讀取兩份匯出。使用 SchemaFiles 的有界嚴格解析，
再以組織名稱、GUID、版本及基礎語言核對同一個測試組織。對既有實體、欄位、鍵與方案／SDK 註冊投影依正式 GUID 逐項核對，
允許新增列、保留既有選項只新增代碼，以及既有查閱欄增加新表的自動多型目標。任何刪除、重複身份或其他既有投影差異拒絕。
輸入輸出與依賴：此驗收只證明 export-metadata 實際匯出的欄位與元件身份。表單、檢視、Plugin 套件及流程本文需要另有
同組織前後基線；用方案元件存在與 SDK 註冊投影相同不能證明本文相同。缺少匯出路徑時，明確執行的讀回測試會失敗。
資源與隔離：測試只讀使用者指定的本機證據，由 SchemaFiles 擁有每次讀取的串流，解析後即釋放；每檔最多 100 MiB。
兩份快照與身份索引只存活於同一測試，不建立 D365 連線、SDK 租約、背景工作或跨組織快取，不在斷言訊息輸出原始內容。
維護驗證：離線案例以真格式寫出合成前後檔驗正常新增，並注入穩定身份遺失或重複、欄位改名／改型別／縮長、
選項刪除、查閱目標突變、UI／流程方案元件異動與 SDK 步驟差異。合成暫存檔由各案於 finally 清理，不作實機證據。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>比對 G1-0b 的唯讀結構證據，依同組織的正式身份驗證已匯出的既有定義完整保留。</summary>
public sealed class SchemaAddOnlyReadbackTests
{
    /// <summary>只有具備同一核定測試組織的前後證據才能通過；本案借用既有預設實機分類以避開一般測試。</summary>
    [Fact]
    [Trait("Category", "Live3P")]
    [Trait("Category", "LiveGS2")]
    [Trait("Kind", "D365Readback")]
    [Trait("WP", "G1-0b")]
    public void Schema_AddOnly_BeforeAfterExport()
    {
        var before = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_BEFORE");
        var after = Environment.GetEnvironmentVariable("GS2_D365_EXPORT_AFTER");
        if (string.IsNullOrWhiteSpace(before) || string.IsNullOrWhiteSpace(after))
            throw new InvalidDataException("GS2_D365_EXPORT_BEFORE and GS2_D365_EXPORT_AFTER must identify the two metadata.json exports.");
        CompareExports(before, after);
    }

    /// <summary>以正式匯出格式與讀取器保護新增欄、選項、系統註冊及新表多型查閱關係的合法差異。</summary>
    [Fact]
    public void AddOnlyComparison_AcceptsNewRowsAndNewEntityLookupTargets()
    {
        var before = Fixture();
        var account = before.Entities[0];
        var newEntity = account with { Id = Guid.NewGuid(), LogicalName = "new_intake", Fields = [], Keys = [] };
        var updated = account with
        {
            Fields =
            [
                account.Fields[0],
                account.Fields[1] with { Options = [100000001, 100000002] },
                account.Fields[2] with { Targets = ["account", newEntity.LogicalName] },
                account.Fields[0] with { Id = Guid.NewGuid(), LogicalName = "new_generated" }
            ]
        };
        var after = before with
        {
            Entities = [newEntity, before.Entities[1], updated],
            Components = [.. before.Components, new SchemaComponentState(Guid.NewGuid(), 1, newEntity.Id)],
            Filters = [.. before.Filters, new SchemaFilterState(Guid.NewGuid(), before.Filters[0].MessageId, newEntity.LogicalName, "")],
            Steps = [.. before.Steps, before.Steps[0] with { Id = Guid.NewGuid() }]
        };
        var directory = Directory.CreateTempSubdirectory("gs2-add-only-");
        try
        {
            var first = SchemaFiles.WriteNew(directory.FullName, "before.json", before);
            var second = SchemaFiles.WriteNew(directory.FullName, "after.json", after);
            CompareExports(first, second);
            Assert.Throws<InvalidDataException>(() => CompareExports(first, first));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>逐案只變更一種既有匯出契約；失敗必須指向該集合，避免由其他壞資料遮蔽回歸。</summary>
    /// <param name="fault">要注入的合成錯誤。</param>
    /// <param name="category">預期由身分或值核對指出的集合。</param>
    [Theory]
    [InlineData("org", "organization")]
    [InlineData("deleted-entity", "entity")]
    [InlineData("deleted-field", "field")]
    [InlineData("replaced-field", "field")]
    [InlineData("duplicate-field", "field")]
    [InlineData("renamed-field", "field")]
    [InlineData("field-type", "field")]
    [InlineData("field-length", "field")]
    [InlineData("option", "option")]
    [InlineData("lookup-target", "lookup")]
    [InlineData("ui", "solution component")]
    [InlineData("workflow", "solution component")]
    [InlineData("plugin", "SDK step")]
    public void AddOnlyComparison_RejectsRemovedOrChangedExistingRows(string fault, string category)
    {
        var before = Fixture();
        var account = before.Entities[0];
        var field = account.Fields[0];
        var after = fault switch
        {
            "org" => before with { OrganizationId = Guid.NewGuid() },
            "deleted-entity" => before with { Entities = [before.Entities[1]] },
            "deleted-field" => WithFields([account.Fields[1], account.Fields[2]]),
            "replaced-field" => WithFields([field with { Id = Guid.NewGuid() }, account.Fields[1], account.Fields[2]]),
            "duplicate-field" => WithFields([.. account.Fields, field with { LogicalName = "new_other" }]),
            "renamed-field" => WithFields([field with { LogicalName = "new_other" }, account.Fields[1], account.Fields[2]]),
            "field-type" => WithFields([field with { Type = "memo" }, account.Fields[1], account.Fields[2]]),
            "field-length" => WithFields([field with { MaxLength = 79 }, account.Fields[1], account.Fields[2]]),
            "option" => WithFields([field, account.Fields[1] with { Options = [] }, account.Fields[2]]),
            "lookup-target" => WithFields([field, account.Fields[1], account.Fields[2] with { Targets = ["account", "contact"] }]),
            "ui" => before with { Components = [before.Components[0] with { ObjectId = Guid.NewGuid() }, before.Components[1]] },
            "workflow" => before with { Components = [before.Components[0]] },
            "plugin" => before with { Steps = [before.Steps[0] with { Rank = 2 }] },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };

        var exception = Assert.Throws<InvalidDataException>(() => Compare(before, after));
        Assert.Contains(category, exception.Message, StringComparison.Ordinal);

        SchemaSnapshot WithFields(IReadOnlyList<SchemaFieldState> fields) =>
            before with { Entities = [account with { Fields = fields }, before.Entities[1]] };
    }

    /// <summary>用正式讀取器各讀一次有界快照。拒絕同一路徑，避免誤指同一匯出而取得空差異。</summary>
    private static void CompareExports(string before, string after)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Path.GetFullPath(before).Equals(Path.GetFullPath(after), comparison))
            throw new InvalidDataException("The before and after exports must be separate files.");
        Compare(SchemaFiles.ReadBeforeSnapshot(before), SchemaFiles.ReadBeforeSnapshot(after));
    }

    /// <summary>只比對兩份同組織投影。既有列必須按 GUID 保留，允許各集合中業務欄與系統自動產生列共同新增。</summary>
    internal static void Compare(SchemaSnapshot before, SchemaSnapshot after)
    {
        if (before.Organization is not ("goodshepherd20" or "construction" or "association") ||
            before.Organization != after.Organization || before.OrganizationId == Guid.Empty ||
            before.OrganizationId != after.OrganizationId ||
            !Version.TryParse(before.Version, out _) || before.Version != after.Version ||
            before.LanguageCode is < 1 or > 65535 || before.LanguageCode != after.LanguageCode)
            throw new InvalidDataException("The metadata exports must match one authorized test organization.");
        if (before.Entities.Count == 0 || after.Entities.Count == 0)
            throw new InvalidDataException("The metadata exports must contain entity definitions.");

        var priorNames = before.Entities.Select(entity => entity.LogicalName).ToHashSet(StringComparer.Ordinal);
        var newNames = after.Entities.Select(entity => entity.LogicalName).Where(name => !priorNames.Contains(name))
            .ToHashSet(StringComparer.Ordinal);
        RequireRetained(before.Entities, after.Entities, row => row.Id, "entity", (prior, current) =>
        {
            if ((prior with { Fields = current.Fields, Keys = current.Keys }) != current)
                throw new InvalidDataException("An existing entity definition changed.");
            RequireRetained(prior.Fields, current.Fields, row => row.Id, "field",
                (oldField, newField) => CompareField(oldField, newField, newNames));
            RequireRetained(prior.Keys, current.Keys, row => row.Id, "alternate key", (oldKey, newKey) =>
            {
                if ((oldKey with { Attributes = newKey.Attributes }) != newKey ||
                    !oldKey.Attributes.SequenceEqual(newKey.Attributes, StringComparer.Ordinal))
                    throw new InvalidDataException("An existing alternate key definition changed.");
            });
        });
        RequireRetained(before.Solutions, after.Solutions, row => row.Id, "solution");
        RequireRetained(before.Publishers, after.Publishers, row => row.Id, "publisher");
        RequireRetained(before.Components, after.Components, row => row.Id, "solution component");
        RequireRetained(before.Filters, after.Filters, row => row.Id, "SDK filter");
        RequireRetained(before.Steps, after.Steps, row => row.Id, "SDK step");
    }

    /// <summary>
    /// 核對既有欄位的所有純值。新實體可能由 D365 自動加入既有多型查閱，因此只允許本次新增的表名作為額外目標；
    /// 保留所有既有目標與選項值，且保留原長度、型別與安全政策。
    /// </summary>
    private static void CompareField(SchemaFieldState prior, SchemaFieldState current, HashSet<string> newNames)
    {
        if ((prior with { Targets = current.Targets, Options = current.Options }) != current)
            throw new InvalidDataException("An existing field definition changed.");
        var oldTargets = prior.Targets.ToHashSet(StringComparer.Ordinal);
        var newTargets = current.Targets.ToHashSet(StringComparer.Ordinal);
        if (oldTargets.Count != prior.Targets.Count || newTargets.Count != current.Targets.Count ||
            !oldTargets.IsSubsetOf(newTargets) || newTargets.Any(name => !oldTargets.Contains(name) && !newNames.Contains(name)))
            throw new InvalidDataException("An existing lookup target was removed, duplicated or altered.");
        var oldOptions = prior.Options.ToHashSet();
        var newOptions = current.Options.ToHashSet();
        if (oldOptions.Count != prior.Options.Count || newOptions.Count != current.Options.Count || !oldOptions.IsSubsetOf(newOptions))
            throw new InvalidDataException("An existing option value was removed or duplicated.");
    }

    /// <summary>每個集合依 GUID 索引一次並拒絕空值／重複；檢查既有列時保留明確類別，不輸出匯出內容。</summary>
    private static void RequireRetained<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid> id,
        string category, Action<T, T>? compare = null) where T : class
    {
        var candidates = new Dictionary<Guid, T>(after.Count);
        foreach (var row in after)
        {
            if (row is null || id(row) == Guid.Empty || !candidates.TryAdd(id(row), row))
                throw new InvalidDataException("Invalid or duplicate " + category + " identity in the after export.");
        }
        var seen = new HashSet<Guid>();
        foreach (var original in before)
        {
            if (original is null || id(original) == Guid.Empty || !seen.Add(id(original)))
                throw new InvalidDataException("Invalid or duplicate " + category + " identity in the before export.");
            if (!candidates.TryGetValue(id(original), out var retained))
                throw new InvalidDataException("An existing " + category + " is missing.");
            if (compare is not null)
                compare(original, retained);
            else if (!EqualityComparer<T>.Default.Equals(original, retained))
                throw new InvalidDataException("An existing " + category + " definition changed.");
        }
    }

    /// <summary>建立獨立合成快照，包含正式形狀的 UI／workflow 方案元件與 SDK 註冊，供局部差異測試。</summary>
    private static SchemaSnapshot Fixture()
    {
        var field = new SchemaFieldState(Guid.NewGuid(), "new_title", "string", 80, "None", false, [], "", "", [], false);
        var choice = field with { Id = Guid.NewGuid(), LogicalName = "new_state", Type = "choice", MaxLength = null, Options = [100000001] };
        var lookup = field with { Id = Guid.NewGuid(), LogicalName = "new_subjectid", Type = "lookup", MaxLength = null, Targets = ["account"] };
        var account = new SchemaEntityState(Guid.NewGuid(), "account", "accountid", "name", "UserOwned", true, true, false,
            [field, choice, lookup], [new SchemaKeyState(Guid.NewGuid(), "new_title_key", [field.LogicalName], "Active")]);
        var filter = new SchemaFilterState(Guid.NewGuid(), Guid.NewGuid(), "account", "");
        return new SchemaSnapshot
        {
            Organization = "goodshepherd20",
            OrganizationId = Guid.NewGuid(),
            LanguageCode = 1028,
            Version = "9.1.0.0",
            Entities = [account, account with { Id = Guid.NewGuid(), LogicalName = "contact", Fields = [], Keys = [] }],
            Components = [new SchemaComponentState(Guid.NewGuid(), 60, Guid.NewGuid()), new SchemaComponentState(Guid.NewGuid(), 29, Guid.NewGuid())],
            Filters = [filter],
            Steps = [new SchemaStepState(Guid.NewGuid(), filter.MessageId, filter.Id, Guid.NewGuid(), 20, 0, 1, 0, field.LogicalName)]
        };
    }
}
