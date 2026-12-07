/*
檔案整體說明
兩張 Phase 13 外殼對帳亦驗同類原生規則。只有正確兩表、無外部根與所有既有行維持精確才能取得對帳。
目的與定位：保護第 11、12 與 13 階段首批建表後輕量結構投影的原生增量驗證。
主要功能與流程：以獨立合成組織基準和各階段正式回應形狀建立新表，模擬多型查閱、物件型別與不同擁有權的
訊息註冊。注入集合缺漏、舊欄換鍵、重複識別、擁有權錯誤、註冊異動和取消，斷言比對整次拒絕。
使用邊界與維護：使用純值物件及合成正式識別，無 SDK 連線、實機資料、檔案或背景工作。輸出比較確認
原生增量之外的資料仍可由 Apply 外層檢查，測試區域沒有外借資源或跨案狀態。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using CreatedTable = SpeechMessage.Dynamics.Deployment.Schema.G4PlatformNativeAdditions.CreatedTable;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以核定兩類擁有權及完整組織純值保護首批建表的差異比較。</summary>
public sealed class G4PlatformNativeAdditionsTests
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] Names =
    [
        "new_billingperiod", "new_billingcharge", "new_billingcontact", "new_paymentattempt",
        "new_quotamonth", "new_quotaledger", "new_platformquotasnapshot"
    ];
    private static readonly string[] Phase11Names =
    [
        "new_calendarevent", "new_eventreminder", "new_blockeddate", "new_venue", "new_venuebooking",
        "new_venueslotlock", "new_servicerole", "new_conflictgroup", "new_conflictmember", "new_serviceteam",
        "new_serviceteammember", "new_serviceschedule", "new_serviceslot", "new_slotcandidate", "new_servicehistory",
        "new_staffprofile", "new_workschedule", "new_leavetype", "new_leaverequest", "new_leavedetail",
        "new_leaveledger", "new_calendarday"
    ];
    private static readonly string[] Phase13Names = ["new_survey", "new_surveyanswer", "new_surveyhandraise"];
    private static readonly (string Table, string Field)[] Lookups =
    [
        ("asyncoperation", "regardingobjectid"), ("bulkdeletefailure", "regardingobjectid"),
        ("mailboxtrackingfolder", "regardingobjectid"), ("principalobjectattributeaccess", "objectid"),
        ("processsession", "regardingobjectid"), ("syncerror", "regardingobjectid"), ("userentityinstancedata", "objectid")
    ];
    private static readonly (string Table, string Field)[] Choices =
    [
        ("duplicaterule", "baseentitytypecode"), ("duplicaterule", "matchingentitytypecode"), ("importmap", "targetentity"),
        ("msdyn_callablecontext", "msdyn_EntityOTC"), ("msdyn_playbookactivity", "msdyn_activityType"),
        ("similarityrule", "baseentitytypecode"), ("similarityrule", "matchingentitytypecode"), ("sla", "objecttypecode")
    ];

    /// <summary>七表的五組 10／15 與兩組 16／21 正規增量可供精確比較，保留所有正式新表和方案元件。</summary>
    [Fact]
    public void Normalizes_All_Seven_Tables_Regardless_Of_Receipt_Order()
    {
        var data = Build();
        var normalized = G4PlatformNativeAdditions.Normalize(data.Before, data.After, data.Receipts.Reverse().ToArray(),
            CancellationToken.None);
        Assert.Equal(data.Before.Filters.ToArray(), normalized.Filters.ToArray());
        Assert.Equal(data.Before.Steps.ToArray(), normalized.Steps.ToArray());
        Assert.Same(data.After.Components, normalized.Components);
        Assert.Same(data.After.Solutions, normalized.Solutions);
        foreach (var receipt in data.Receipts)
            Assert.Same(data.After.Entities.Single(entity => entity.Id == receipt.EntityId),
                normalized.Entities.Single(entity => entity.Id == receipt.EntityId));
        var prior = normalized with { Entities = normalized.Entities.Where(entity => !Names.Contains(entity.LogicalName)).ToArray() };
        var original = data.Before with { Components = data.After.Components };
        Assert.Equal(SchemaFiles.HashValue(original), SchemaFiles.HashValue(prior));
    }

    /// <summary>保留原表的其他欄位和註冊改動，讓外層對完整快照拒絕無關漂移。</summary>
    [Fact]
    public void Preserves_Unrelated_Metadata_For_Outer_Verification()
    {
        var data = Build();
        var affected = data.Before.Filters.First(filter => filter.Primary == "unrelated");
        var oldStep = data.Before.Steps.Single(step => step.FilterId == affected.Id);
        var drift = data.After with
        {
            Entities = data.After.Entities.Select(entity => entity.LogicalName == "asyncoperation" ? entity with { Audit = false } : entity).ToArray(),
            Steps = data.After.Steps.Select(step => step.Id == oldStep.Id ? step with { Rank = 99 } : step).ToArray()
        };
        var result = G4PlatformNativeAdditions.Normalize(data.Before, drift, data.Receipts, CancellationToken.None);
        Assert.False(result.Entities.Single(entity => entity.LogicalName == "asyncoperation").Audit);
        Assert.Equal(99, result.Steps.Single(step => step.Id == oldStep.Id).Rank);
    }

    /// <summary>只有正式同輪的表／型別／原欄與完整註冊可去除，無法以名稱、筆數或相同擁有權冒充。</summary>
    [Theory]
    [InlineData("wrong-organization")]
    [InlineData("wrong-owner")]
    [InlineData("wrong-table-id")]
    [InlineData("other-table")]
    [InlineData("missing-receipt")]
    [InlineData("duplicate-otc")]
    [InlineData("lookup-wrong-id")]
    [InlineData("lookup-omission")]
    [InlineData("lookup-extra-target")]
    [InlineData("choice-duplicate")]
    [InlineData("choice-omission")]
    [InlineData("wrong-message")]
    [InlineData("wrong-handler")]
    [InlineData("wrong-step-rank")]
    [InlineData("wrong-filter-secondary")]
    [InlineData("old-filter-reused")]
    [InlineData("old-step-reused")]
    [InlineData("unapproved-peer-owner")]
    public void Refuses_Unproven_Registration_And_Field_Delta(string fault)
    {
        var data = Build();
        var before = data.Before;
        var after = data.After;
        var receipts = data.Receipts.ToArray();
        var newFilter = after.Filters.First(filter => filter.Primary == receipts[0].LogicalName &&
            after.Steps.Any(step => step.FilterId == filter.Id));
        var newStep = after.Steps.First(step => step.FilterId == newFilter.Id);

        switch (fault)
        {
            case "wrong-organization": after = after with { Organization = "construction" }; break;
            case "wrong-owner": after = ChangeEntity(after, receipts[0].LogicalName, entity => entity with { Ownership = "UserOwned" }); break;
            case "wrong-table-id": receipts[0] = receipts[0] with { EntityId = Guid.NewGuid() }; break;
            case "other-table": receipts[0] = receipts[0] with { LogicalName = "new_verse" }; break;
            case "missing-receipt": receipts = receipts[1..]; break;
            case "duplicate-otc": receipts[0] = receipts[0] with { ObjectTypeCode = receipts[1].ObjectTypeCode }; break;
            case "lookup-wrong-id": after = ChangeField(after, Lookups[0], field => field with { Id = Guid.NewGuid() }); break;
            case "lookup-omission": after = ChangeField(after, Lookups[0],
                field => field with { Targets = field.Targets.Where(target => target != receipts[0].LogicalName).ToArray() }); break;
            case "lookup-extra-target": after = ChangeField(after, Lookups[0],
                field => field with { Targets = field.Targets.Append("extra").Order(StringComparer.Ordinal).ToArray() }); break;
            case "choice-duplicate": after = ChangeField(after, Choices[0],
                field => field with { Options = field.Options.Append(receipts[0].ObjectTypeCode).Order().ToArray() }); break;
            case "choice-omission": after = ChangeField(after, Choices[0],
                field => field with { Options = field.Options.Where(option => option != receipts[0].ObjectTypeCode).ToArray() }); break;
            case "wrong-message": after = ChangeStep(after, newStep, step => step with { MessageId = Guid.NewGuid() }); break;
            case "wrong-handler": after = ChangeStep(after, newStep, step => step with { HandlerId = Guid.NewGuid() }); break;
            case "wrong-step-rank": after = ChangeStep(after, newStep, step => step with { Rank = 999 }); break;
            case "wrong-filter-secondary": after = after with
                { Filters = after.Filters.Select(filter => filter == newFilter ? filter with { Secondary = "other" } : filter).ToArray() }; break;
            case "old-filter-reused": after = after with
                { Filters = after.Filters.Select(filter => filter == newFilter ? filter with { Id = before.Filters[0].Id } : filter).ToArray() }; break;
            case "old-step-reused": after = ChangeStep(after, newStep, step => step with { Id = before.Steps[0].Id }); break;
            case "unapproved-peer-owner": before = ChangeEntity(before, "new_channelslot", entity => entity with { Ownership = "UserOwned" }); break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        Assert.Throws<InvalidDataException>(() => G4PlatformNativeAdditions.Normalize(before, after, receipts, CancellationToken.None));
    }

    /// <summary>把一張受證表用於中途讀回，並核對取消時整次停止。</summary>
    [Fact]
    public void Supports_One_Received_Table_And_Propagates_Cancellation()
    {
        var data = Build(tableCount: 1);
        var result = G4PlatformNativeAdditions.Normalize(data.Before, data.After, data.Receipts, CancellationToken.None);
        Assert.Equal(data.Before.Filters.ToArray(), result.Filters.ToArray());
        Assert.Throws<OperationCanceledException>(() => G4PlatformNativeAdditions.Normalize(data.Before, data.After, data.Receipts,
            new CancellationToken(true)));
    }


    /// <summary>phase 11 比對必須包含完整二十二張表與既有兩類註冊，並保留新表及原組件。</summary>
    [Fact]
    public void Normalizes_Phase11_Only_When_All_Twenty_Two_Receipts_Match()
    {
        var data = Build(phase11: true);
        Assert.Equal(346, data.After.Filters.Count - data.Before.Filters.Count);
        Assert.Equal(456, data.After.Steps.Count - data.Before.Steps.Count);
        var normalized = G4PlatformNativeAdditions.NormalizePhase11(data.Before, data.After, data.Receipts, CancellationToken.None);

        Assert.Equal(data.Before.Filters.ToArray(), normalized.Filters.ToArray());
        Assert.Equal(data.Before.Steps.ToArray(), normalized.Steps.ToArray());
        Assert.Same(data.After.Components, normalized.Components);
        var prior = normalized with
        {
            Entities = normalized.Entities.Where(entity => !Phase11Names.Contains(entity.LogicalName)).ToArray(),
            Components = data.Before.Components
        };
        Assert.Equal(SchemaFiles.HashValue(data.Before), SchemaFiles.HashValue(prior));
    }

    /// <summary>部分完成、舊基準已有 phase 11 表及錯誤擁有權都不能視為已完成的新表增量。</summary>
    [Theory]
    [InlineData("partial")]
    [InlineData("prior-table")]
    [InlineData("slot-lock-owner")]
    [InlineData("other-owner")]
    [InlineData("wrong-id")]
    public void Rejects_Phase11_With_An_Incomplete_Or_Invalid_Receipt(string fault)
    {
        var data = Build(phase11: true);
        var before = data.Before;
        var after = data.After;
        var receipts = data.Receipts.ToArray();
        if (fault == "partial")
        {
            var partial = Build(tableCount: 21, phase11: true);
            before = partial.Before;
            after = partial.After;
            receipts = partial.Receipts;
        }
        else if (fault == "prior-table")
            before = before with { Entities = [.. before.Entities, Entity("new_calendarevent", Guid.NewGuid(), "UserOwned", [])] };
        else if (fault == "slot-lock-owner")
            after = ChangeEntity(after, "new_venueslotlock", entity => entity with { Ownership = "UserOwned" });
        else if (fault == "other-owner")
            after = ChangeEntity(after, "new_venue", entity => entity with { Ownership = "OrganizationOwned" });
        else
            receipts[0] = receipts[0] with { EntityId = Guid.NewGuid() };

        Assert.Throws<InvalidDataException>(() => G4PlatformNativeAdditions.NormalizePhase11(before, after, receipts, CancellationToken.None));
    }

    /// <summary>三張問卷表必須各自吻合擁有權範本，移除 42 筆篩選器及 57 筆步驟並保留正式新表與元件。</summary>
    [Fact]
    public void Normalizes_Phase13_Only_For_The_Three_Survey_Tables()
    {
        var data = BuildPhase13();
        Assert.Equal(42, data.After.Filters.Count - data.Before.Filters.Count);
        Assert.Equal(57, data.After.Steps.Count - data.Before.Steps.Count);

        var normalized = G4PlatformNativeAdditions.NormalizePhase13(data.Before, data.After,
            data.Receipts.Reverse().ToArray(), CancellationToken.None);

        Assert.Equal(data.Before.Filters.ToArray(), normalized.Filters.ToArray());
        Assert.Equal(data.Before.Steps.ToArray(), normalized.Steps.ToArray());
        Assert.Same(data.After.Components, normalized.Components);
        foreach (var receipt in data.Receipts)
            Assert.Same(data.After.Entities.Single(entity => entity.Id == receipt.EntityId),
                normalized.Entities.Single(entity => entity.Id == receipt.EntityId));
        var restored = normalized with
        {
            Entities = normalized.Entities.Where(entity => !Phase13Names.Contains(entity.LogicalName)).ToArray(),
            Components = data.Before.Components
        };
        Assert.Equal(SchemaFiles.HashValue(data.Before), SchemaFiles.HashValue(restored));
    }

    /// <summary>取兩張外殼的合成工作版，證明完整既有結構對帳接受該批的原生增量，不接受其他表、根或原欄異動。</summary>
    [Theory]
    [InlineData("exact")]
    [InlineData("third-table")]
    [InlineData("other-root")]
    [InlineData("existing-field")]
    [InlineData("changed-code")]
    public void Requires_Exact_Two_Table_Survey_Residue_Without_Relaxing_First_Additions(string fault)
    {
        var data = fault == "third-table"
            ? BuildPhase13()
            : Build(Phase13Names.Take(2), Phase13Owner);
        var roots = data.Receipts.Select(table =>
            new SchemaComponentState(Guid.NewGuid(), 1, table.EntityId) { RootBehavior = 0 }).ToArray();
        var after = data.After with { Components = [.. data.Before.Components, .. roots] };
        switch (fault)
        {
            case "other-root":
                after = after with { Components = [.. after.Components, new(Guid.NewGuid(), 1, Guid.NewGuid()) { RootBehavior = 0 }] };
                break;
            case "existing-field":
                after = ChangeField(after, ("importmap", "targetentity"), field => field with { MaxLength = 999 });
                break;
        }
        var receipts = data.Receipts.ToArray();
        if (fault == "changed-code")
            receipts[0] = receipts[0] with { ObjectTypeCode = receipts[0].ObjectTypeCode + 100 };
        if (fault == "exact")
        {
            G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(data.Before, after, receipts, CancellationToken.None);
            // 兩份來源及原件逐項一致才取得續作所有權。工作版等於舊讀回但已發布版漂移時仍須拒絕。
            var fingerprint = SchemaFiles.HashValue(after);
            var expected = new G5SurveyRecovery.Receipt(after.OrganizationId, "", "", fingerprint, fingerprint,
                receipts.Select(table => new G5SurveyRecovery.Shell(table.LogicalName, table.EntityId,
                    Guid.NewGuid(), table.ObjectTypeCode, "")).ToArray(), [], [], []);
            G5SurveyRecovery.RequireObservedMetadata(data.Before, expected, after, after, CancellationToken.None);
            var drift = ChangeField(after, ("importmap", "targetentity"), field => field with { MaxLength = 999 });
            Assert.Throws<InvalidDataException>(() =>
                G5SurveyRecovery.RequireObservedMetadata(data.Before, expected, after, drift, CancellationToken.None));
            var confirmed = new G5SurveyRecovery.Confirmed(expected.Tables, roots);
            G5SurveyRecovery.RequireOriginalRoots(confirmed, after);
            var replacedRoot = after with { Components = [.. data.Before.Components, roots[0] with { Id = Guid.NewGuid() }, roots[1]] };
            Assert.Throws<InvalidDataException>(() => G5SurveyRecovery.RequireOriginalRoots(confirmed, replacedRoot));
            Assert.Throws<InvalidDataException>(() =>
                G4PlatformNativeAdditions.NormalizePhase13(data.Before, after, receipts, CancellationToken.None));
        }
        else
            Assert.Throws<InvalidDataException>(() =>
                G4PlatformNativeAdditions.RequirePhase13ResidueUnchanged(data.Before, after, receipts, CancellationToken.None));
    }

    /// <summary>注入收據不足、同擁有權範圍外新表、匿名答案擁有權不符及步驟簽章異動，逐一拒絕。</summary>
    [Theory]
    [InlineData("missing-receipt")]
    [InlineData("extra-receipt")]
    [InlineData("other-table")]
    [InlineData("answer-owner")]
    [InlineData("step-signature")]
    public void Rejects_Invalid_Phase13_Receipts_And_Registration(string fault)
    {
        var data = BuildPhase13();
        var after = data.After;
        var receipts = data.Receipts;
        switch (fault)
        {
            case "missing-receipt":
                receipts = receipts[..^1];
                break;
            case "extra-receipt":
                receipts = [.. receipts, receipts[0] with { LogicalName = "new_unapprovedsurvey", EntityId = Guid.NewGuid() }];
                break;
            case "other-table":
                data = Build(["new_survey", "new_surveyanswer", "new_unapprovedsurvey"], Phase13Owner);
                after = data.After;
                receipts = data.Receipts;
                break;
            case "answer-owner":
                after = ChangeEntity(after, "new_surveyanswer", entity => entity with { Ownership = "UserOwned" });
                break;
            case "step-signature":
                var id = after.Filters.First(filter => filter.Primary == "new_surveyanswer" &&
                    after.Steps.Any(step => step.FilterId == filter.Id)).Id;
                var chosen = after.Steps.First(step => step.FilterId == id);
                after = ChangeStep(after, chosen, step => step with { Rank = 999 });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault));
        }
        Assert.Throws<InvalidDataException>(() =>
            G4PlatformNativeAdditions.NormalizePhase13(data.Before, after, receipts, CancellationToken.None));
    }

    /// <summary>只改一筆指定實體，讓測項判別完整結構作用範圍。</summary>
    private static SchemaSnapshot ChangeEntity(SchemaSnapshot source, string name, Func<SchemaEntityState, SchemaEntityState> change) =>
        source with { Entities = source.Entities.Select(entity => entity.LogicalName == name ? change(entity) : entity).ToArray() };

    /// <summary>只改一個具名原生欄，不改其他欄或其順序。</summary>
    private static SchemaSnapshot ChangeField(SchemaSnapshot source, (string Table, string Field) name,
        Func<SchemaFieldState, SchemaFieldState> change) =>
        ChangeEntity(source, name.Table, entity => entity with
        {
            Fields = entity.Fields.Select(field => field.LogicalName == name.Field ? change(field) : field).ToArray()
        });

    /// <summary>注入一筆步驟漂移而維持其他步驟的完整純值。</summary>
    private static SchemaSnapshot ChangeStep(SchemaSnapshot source, SchemaStepState old, Func<SchemaStepState, SchemaStepState> change) =>
        source with { Steps = source.Steps.Select(step => step == old ? change(step) : step).ToArray() };

    /// <summary>沿用第 11 與 12 階段的既有清冊及可指定的分批收據筆數。</summary>
    private static Fixture Build(int? tableCount = null, bool phase11 = false)
    {
        var names = phase11 ? Phase11Names : Names;
        return Build(names.Take(tableCount ?? names.Length), name => Owner(name, phase11));
    }

    /// <summary>第 13 階段以獨立的三張合成表及同類原生簽章建立完整收據。</summary>
    private static Fixture BuildPhase13() => Build(Phase13Names, Phase13Owner);

    /// <summary>測試清冊明定匿名答案由組織擁有，其餘問卷表由使用者擁有。</summary>
    private static string Phase13Owner(string name) => name == "new_surveyanswer" ? "OrganizationOwned" : "UserOwned";

    /// <summary>建立組織專屬純值。兩種擁有權的註冊使用不同訊息與處理器，並按真實投影維持順序。</summary>
    private static Fixture Build(IEnumerable<string> names, Func<string, string> owner)
    {
        var receipt = names.Select((name, index) => new CreatedTable(name, Guid.NewGuid(), 10_200 + index)).ToArray();
        var lookupFields = Lookups.Select(name => (name.Table, Value: new SchemaFieldState(Guid.NewGuid(), name.Field,
            "lookup", null, "None", false, ["account"], "", "", [], false)));
        var choiceFields = Choices.Select(name => (name.Table, Value: new SchemaFieldState(Guid.NewGuid(), name.Field,
            "choice", null, "None", false, [], "", "", [1, 2], false)));
        var entities = lookupFields.Concat(choiceFields).GroupBy(field => field.Table).Select(group => Entity(group.Key,
            Guid.NewGuid(), "OrganizationOwned", group.Select(field => field.Value).OrderBy(field => field.LogicalName, StringComparer.Ordinal).ToArray()))
            .Concat([Entity("new_channelslot", Guid.NewGuid(), "OrganizationOwned", []), Entity("new_approval", Guid.NewGuid(), "UserOwned", [])])
            .OrderBy(entity => entity.LogicalName, StringComparer.Ordinal).ToArray();

        var filters = new List<SchemaFilterState>();
        var steps = new List<SchemaStepState>();
        AddPeer("new_channelslot", 10, 15);
        AddPeer("new_approval", 16, 21);
        AddPeer("unrelated", 1, 1);
        var before = new SchemaSnapshot
        {
            OrganizationId = OrganizationId, Organization = "goodshepherd20", LanguageCode = 1028, Version = "9.1.49.13",
            Entities = entities, Filters = filters.OrderBy(filter => filter.Id).ToArray(), Steps = steps.OrderBy(step => step.Id).ToArray()
        };
        foreach (var table in receipt)
        {
            var peerName = owner(table.LogicalName) == "UserOwned" ? "new_approval" : "new_channelslot";
            var mapping = before.Filters.Where(filter => filter.Primary == peerName)
                .ToDictionary(filter => filter.Id, filter => filter with { Id = Guid.NewGuid(), Primary = table.LogicalName });
            filters.AddRange(mapping.Values);
            steps.AddRange(before.Steps.Where(step => mapping.ContainsKey(step.FilterId))
                .Select(step => step with { Id = Guid.NewGuid(), FilterId = mapping[step.FilterId].Id }));
        }
        var after = before with
        {
            Entities = before.Entities.Select(entity => entity with { Fields = entity.Fields.Select(field => field.Type switch
            {
                "lookup" => field with { Targets = field.Targets.Concat(receipt.Select(table => table.LogicalName)).Order(StringComparer.Ordinal).ToArray() },
                "choice" => field with { Options = field.Options.Concat(receipt.Select(table => table.ObjectTypeCode)).Order().ToArray() },
                _ => field
            }).ToArray() }).Concat(receipt.Select(table => Entity(table.LogicalName, table.EntityId, owner(table.LogicalName), [])))
                .OrderBy(entity => entity.LogicalName, StringComparer.Ordinal).ToArray(),
            Filters = filters.OrderBy(filter => filter.Id).ToArray(), Steps = steps.OrderBy(step => step.Id).ToArray(),
            Components = receipt.Select(table => new SchemaComponentState(Guid.NewGuid(), 1, table.EntityId) { RootBehavior = 0 }).ToArray()
        };
        return new(before, after, receipt);

        void AddPeer(string name, int filterCount, int stepCount)
        {
            var own = Enumerable.Range(0, filterCount).Select(_ => new SchemaFilterState(Guid.NewGuid(), Guid.NewGuid(), name, "none")).ToArray();
            filters.AddRange(own);
            for (var index = 0; index < stepCount; index++)
            {
                var filter = own[index % own.Length];
                steps.Add(new(Guid.NewGuid(), filter.MessageId, filter.Id, Guid.NewGuid(), 40, 0, index + 1, 0, ""));
            }
        }
    }

    /// <summary>依各階段固定清冊判定擁有權，以相同類別建立原生註冊。</summary>
    private static string Owner(string name, bool phase11) => phase11
        ? (name == "new_venueslotlock" ? "OrganizationOwned" : "UserOwned")
        : (name is "new_billingcontact" or "new_quotamonth" ? "UserOwned" : "OrganizationOwned");

    /// <summary>建合成實體純值，具穩定身分且沒有外部依賴。</summary>
    private static SchemaEntityState Entity(string name, Guid id, string owner, IReadOnlyList<SchemaFieldState> fields) =>
        new(id, name, name + "id", "new_name", owner, true, true, false, fields, []);

    /// <summary>單一測項擁有的純值，不涉及共用 SDK 或遠端資料。</summary>
    private sealed record Fixture(SchemaSnapshot Before, SchemaSnapshot After, CreatedTable[] Receipts);
}
