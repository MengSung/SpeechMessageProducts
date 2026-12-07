/*
檔案整體說明
目的與定位：限定 GS2 G5-0 問卷資料結構的唯讀規劃及匿名邊界。
主要功能與流程：載入固定的三張新表、三個檢視及替代鍵。規劃前核對同一測試複本、
G3／G4 前置和完整匿名資料欄位。只接受已驗平台欄位的原生多型參照。首批只新增計畫另限三表皆未存在、三把鍵及三份新檢視。
兩張已建外殼的剩餘計畫由獨立唯讀入口核對原送出標記後，只比對移除已完成的六項及其原檢視。
使用邊界與維護：只接收命令內脫離 SDK 的有界中繼資料。不得反查會友、寫入問卷、
重播業務資料，或讓標準階段入口繞過核身。本檔沒有連線、識別令牌、快取、任務或
需釋放資源。錯誤、漂移、匿名欄外溢或前期未完成都在規劃前停止。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>好牧人問卷只新增候選的預期資料邊界及匿名元件白名單。</summary>
internal static class G5ProductPhase
{
    /// <summary>僅供本階段定義與雜湊使用，外部命令不接受一般第 13 階段寫路徑。</summary>
    internal const string Option = "13";
    /// <summary>限用同一測試複本的 plan／verify。</summary>
    internal const string ReadOnlyOption = "13-readonly";

    /// <summary>資料環境線以專屬首批方式套用三表，其他路徑維持僅供規劃或讀回。</summary>
    internal const string FirstOption = "13-survey-first";
    /// <summary>本清單中每個欄位的固定階段，原一般 schema 最高版本保持不變。</summary>
    internal const int Number = 13;
    /// <summary>沒有加入任何普通組織路由的專屬檢視分組。</summary>
    internal const string ViewLayer = "goodshepherd-phase13";
    /// <summary>匿名答案正式邏輯表，具名資料放在其他表。</summary>
    internal const string Answer = "new_surveyanswer";
    /// <summary>問卷所屬教會的唯一權威父表，匿名及具名資料共用問卷識別但沒有單筆對應。</summary>
    internal const string Survey = "new_survey";
    /// <summary>具名舉手只保留此表中的教會、問卷及會友指派。</summary>
    internal const string Handraise = "new_surveyhandraise";

    /// <summary>問卷結構首批只認核定的三張表。不可由呼叫端擴充。</summary>
    internal static bool IsSurveyTable(string logicalName) => logicalName is Survey or Answer or Handraise;

    private static readonly string[] AnswerFields =
        ["new_name", "new_surveyid", "new_responsetoken", "new_weekkey", "new_groupbucket", "new_answers"];

    /// <summary>拒絕既有表、非本期元件及其他類型寫入。實際欄與檢視形狀由固定定義和重算計畫提供。</summary>
    internal static void RequireFirstAdditions(SchemaPlan plan, SchemaSnapshot before)
    {
        if (before.Organization != "goodshepherd20" || before.LanguageCode != 1028 ||
            plan.Organization != before.Organization || plan.OrganizationId != before.OrganizationId ||
            before.Entities.Any(entity => entity.LogicalName is Survey or Answer or Handraise) || plan.PendingKeys.Count != 0 ||
            plan.Operations.Where(operation => operation.Kind == "CreateEntity").Select(operation => operation.Entity)
                .Distinct(StringComparer.Ordinal).Count() != 3 ||
            plan.Operations.Count(operation => operation.Kind == "CreateEntity") != 3 ||
            plan.Operations.Count(operation => operation.Kind == "CreateKey") != 3 ||
            plan.Operations.Any(operation => operation.Entity is not (Survey or Answer or Handraise) || operation.Id != Guid.Empty ||
                operation.Kind is not ("CreateEntity" or "CreateAttribute" or "CreateLookup" or
                    "CreateKey" or "IncludeEntity" or "IncludeAttribute" or "IncludeKey")) ||
            plan.Ui is not { SolutionId: var solution, Changes: 9, Views.Count: 3, EntityShells.Count: 3, Forms: null } ui ||
            solution == Guid.Empty ||
            ui.Views.Any(view => view.Id != Guid.Empty || !view.NeedsWrite || view.Included) ||
            ui.EntityShells.Any(shell => !shell.NeedsInclude || shell.EntityId != Guid.Empty || shell.ComponentId != Guid.Empty))
            throw new InvalidDataException("G5 first plan permits only three new survey tables, keys, views and necessary components.");
    }

    /// <summary>
    /// 只接受原首批移除兩張已證明外殼各三項已完成操作後的原順序。兩張表的 UI 方案根仍須新增，
    /// 三份檢視保持原定義且皆尚未建立。呼叫端負責原送出標記、正式 SDK 身分與即時快照驗證。
    /// </summary>
    internal static void RequireResiduePlan(SchemaPlan first, SchemaPlan remaining,
        IReadOnlyCollection<G4PlatformNativeAdditions.CreatedTable> existing)
    {
        if (existing.Count != 2 || existing.Any(table => table.EntityId == Guid.Empty || table.ObjectTypeCode < 10_000) ||
            existing.Select(table => table.EntityId).Distinct().Count() != 2 ||
            existing.Select(table => table.ObjectTypeCode).Distinct().Count() != 2 ||
            !existing.Select(table => table.LogicalName).ToHashSet(StringComparer.Ordinal).SetEquals([Survey, Answer]) ||
            first.Organization != "goodshepherd20" || first.Organization != remaining.Organization ||
            first.OrganizationId != remaining.OrganizationId || first.PublisherId != remaining.PublisherId ||
            first.SchemaHash != remaining.SchemaHash || first.Operations.Count != 47 ||
            remaining.Operations.Count != 41 || remaining.PendingKeys.Count != 0 ||
            first.Ui is not { Changes: 9, Views.Count: 3, Forms: null } expectedUi ||
            remaining.Ui is not { Changes: 9, Views.Count: 3, EntityShells.Count: 3, Forms: null } currentUi ||
            currentUi.SolutionId != expectedUi.SolutionId || currentUi.Solution != expectedUi.Solution ||
            currentUi.Product != expectedUi.Product || currentUi.Version != expectedUi.Version ||
            SchemaFiles.HashValue(currentUi.Views) != SchemaFiles.HashValue(expectedUi.Views))
            throw new InvalidDataException("G5 residue plan no longer matches the original additions and three new views.");

        var known = existing.ToDictionary(table => table.LogicalName, table => table.EntityId, StringComparer.Ordinal);
        if (!remaining.Operations.SequenceEqual(first.Operations.Where(operation => !IsAlreadyCreated(operation))) ||
            !currentUi.EntityShells.Select(shell => shell.Entity).ToHashSet(StringComparer.Ordinal).SetEquals([Survey, Answer, Handraise]) ||
            currentUi.EntityShells.Any(shell => shell.ComponentId != Guid.Empty || shell.Behavior is not null ||
                shell.EntityId != known.GetValueOrDefault(shell.Entity)))
            throw new InvalidDataException("G5 residue plan cannot repeat, omit or redirect an original component.");

        // 每表的三筆依動詞與正式名稱認列。其餘任何舊操作、替代鍵與欄型都不從候選移除。
        bool IsAlreadyCreated(SchemaOperation operation) => known.ContainsKey(operation.Entity) &&
            (operation.Kind is "CreateEntity" or "IncludeEntity" ||
                operation.Kind == "IncludeAttribute" && operation.Name == "new_name");
    }

    /// <summary>G4 正式表名清單用於 G5 前置和 UI 既有根識別，沒有放寬其他批次的額外根。</summary>
    internal static bool IsG4Table(string entity) => entity is "new_billingperiod" or "new_billingcharge" or
        "new_billingcontact" or "new_paymentattempt" or "new_quotamonth" or "new_quotaledger" or "new_platformquotasnapshot";

    /// <summary>只有第 12 階段已知五個公用檢視根可保留在同一 UI 方案；其他平台表不取得此資格。</summary>
    internal static bool IsG4ViewRoot(string entity) => entity is "new_billingperiod" or "new_paymentattempt" or
        "new_platformquotasnapshot" or "new_billingcontact" or "new_quotamonth";

    /// <summary>先驗整份定義，再交共同規則檢查一般 schema 欄、鍵和檢視條件。</summary>
    internal static void RequireScope(SchemaDefinition definition)
    {
        if (definition.ActivePhase != Number || definition.Entities.Count != 3 ||
            definition.Entities.Any(entity => !entity.IsNew ||
                entity.LogicalName is not (Survey or Answer or Handraise) || entity.PrimaryName != "new_name") ||
            definition.Forms.Count != 0 || definition.Views is not { Count: 3 } ||
            definition.Views.Any(view => view is null || view.IsDefault ||
                view.Entity is not (Survey or Answer or Handraise)) ||
            definition.Views.Select(view => view.Entity).Distinct(StringComparer.Ordinal).Count() != 3)
            throw new InvalidDataException("G5 requires exactly three survey tables and three narrowly scoped views.");

        var survey = definition.Entities.Single(entity => entity.LogicalName == Survey);
        var answer = definition.Entities.Single(entity => entity.LogicalName == Answer);
        var handraise = definition.Entities.Single(entity => entity.LogicalName == Handraise);
        var answerView = definition.Views.Single(view => view.Entity == Answer);
        if (answer.OwnershipType != "OrganizationOwned" || answer.Audit ||
            !answer.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal).SetEquals(AnswerFields) ||
            !answer.Fields.Any(field => field is { LogicalName: "new_name", Type: "string", MaxLength: 100, Required: true }) ||
            !answer.Fields.Any(field => field is { LogicalName: "new_responsetoken", Type: "string", MaxLength: 64, Required: true, Secured: false }) ||
            !answer.Fields.Any(field => field is { LogicalName: "new_weekkey", Type: "string", MaxLength: 8 }) ||
            !answer.Fields.Any(field => field is { LogicalName: "new_groupbucket", Type: "string", MaxLength: 50 }) ||
            !answer.Fields.Any(field => field is { LogicalName: "new_answers", Type: "memo", MaxLength: 2000, Secured: true }) ||
            !HasRequiredLookup(answer, "new_surveyid", Survey, "NoCascade") ||
            !KeyUses(answer, "new_ak_surveyanswer", ["new_surveyid", "new_responsetoken"]) ||
            answerView.Columns is not ["new_surveyid"] || answerView.Filter.Count != 0 || answerView.Order.Count != 0 ||
            answerView.Conditions is not [{ Attribute: "statecode", Operator: "eq", Values: ["0"] }])
            throw new InvalidDataException("Survey answer definition would expose or link an anonymous response.");

        if (survey.OwnershipType != "UserOwned" || !survey.Audit || handraise.OwnershipType != "UserOwned" || !handraise.Audit ||
            !HasRequiredLookup(survey, "new_tenantid", "account", "Cascade") ||
            !HasRequiredLookup(handraise, "new_tenantid", "account", "Cascade") ||
            !HasRequiredLookup(handraise, "new_surveyid", Survey, "NoCascade") ||
            !HasRequiredLookup(handraise, "new_contactid", "contact", "Cascade") ||
            !survey.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal).SetEquals(
                ["new_name", "new_tenantid", "new_code", "new_surveystatus", "new_openson", "new_closeson", "new_minimumresponses"]) ||
            !handraise.Fields.Select(field => field.LogicalName).ToHashSet(StringComparer.Ordinal).SetEquals(
                ["new_name", "new_tenantid", "new_surveyid", "new_contactid", "new_item", "new_raisedon"]) ||
            !survey.Fields.Any(field => field is { LogicalName: "new_minimumresponses", Type: "integer", Minimum: 5, Maximum: int.MaxValue }) ||
            !KeyUses(survey, "new_ak_survey", ["new_tenantid", "new_code"]) ||
            !KeyUses(handraise, "new_ak_surveyhandraise", ["new_surveyid", "new_contactid", "new_item"]) ||
            definition.Entities.Where(entity => entity.LogicalName != Answer).Any(entity => entity.Fields.Any(field =>
                field.Target == Answer || field.LogicalName == "new_responsetoken")))
            throw new InvalidDataException("G5 survey or handraise scope would break the privacy boundary.");
    }

    /// <summary>檢查固定複本、上一階段與已發布匿名表。反向參照限同一複本七個既有 D365 系統欄。</summary>
    internal static void RequireBaseline(SchemaSnapshot snapshot)
    {
        G3ProductPhase.RequireBaseline(snapshot);
        var account = snapshot.Entities.Single(item => item.LogicalName == "account");
        var lifecycle = account.Fields.SingleOrDefault(field => field.LogicalName == "new_lifecyclestatus");
        if (snapshot.Entities.Count(entity => G3ProductPhase.IsNewTable(entity.LogicalName)) != 22 ||
            snapshot.Entities.Count(entity => IsG4Table(entity.LogicalName)) != 7 ||
            snapshot.Entities.Where(entity => IsG4Table(entity.LogicalName))
                .Any(entity => entity.Keys.Count == 0 || entity.Keys.Any(key => key.Status != "Active")) ||
            lifecycle is null || !lifecycle.Options.Contains(100000007) || !lifecycle.Options.Contains(100000008))
            throw new InvalidDataException("G5 requires the G3 and G4 structure and Active G4 keys.");

        var answer = snapshot.Entities.SingleOrDefault(entity => entity.LogicalName == Answer);
        if (snapshot.Entities.Where(entity => entity.LogicalName != Answer).Any(entity =>
            entity.Fields.Any(field => field.LogicalName == "new_responsetoken" ||
                field.Targets.Contains(Answer, StringComparer.Ordinal) && (answer is null || !IsNativeInboundLookup(entity, field)))))
            throw new InvalidDataException("A different table can link to an anonymous survey answer.");

        if (answer is null) return;

        var allowed = AnswerFields.ToHashSet(StringComparer.Ordinal);
        foreach (var field in answer.Fields)
        {
            if (!allowed.Contains(field.LogicalName) && !IsServerField(field) ||
                field.LogicalName == "new_surveyid" && field.Targets is not [Survey] ||
                field.LogicalName != "new_surveyid" && !IsServerField(field) &&
                    (field.Targets.Count != 0 || field.Type is "lookup" or "datetime") ||
                allowed.Contains(field.LogicalName) && field.Audit != false)
                throw new InvalidDataException("Published survey answers expose an identity or exact response time.");
        }
        if (answer.Keys.Any(key => key.LogicalName != "new_ak_surveyanswer"))
            throw new InvalidDataException("Published survey answers have an unexpected lookup key.");
    }

    /// <summary>
    /// 只接受 goodshepherd20 已驗的正式平台欄 ID，以及同時指向既有 UserOwned、OrganizationOwned 同級表的多型形狀。
    /// 套用端仍須以寫前對照、正式建表回應及雙端完整關聯證明當輪只追加核定三表。
    /// </summary>
    private static bool IsNativeInboundLookup(SchemaEntityState entity, SchemaFieldState field)
    {
        var (id, required, audited) = (entity.LogicalName, field.LogicalName) switch
        {
            ("asyncoperation", "regardingobjectid") => ("77987666-ceff-4d2a-91ef-87104bd0e8d7", "None", true),
            ("bulkdeletefailure", "regardingobjectid") => ("4861c672-77ae-4614-9d14-070d0d36ea44", "None", true),
            ("mailboxtrackingfolder", "regardingobjectid") => ("10735212-1df3-4f84-9c85-b4bd573c6127", "None", false),
            ("principalobjectattributeaccess", "objectid") => ("8fcb602f-2bcd-11df-80a6-00137299e1c2", "SystemRequired", true),
            ("processsession", "regardingobjectid") => ("0f83cda3-08e5-4436-a17f-22f56ab1f3ac", "None", true),
            ("syncerror", "regardingobjectid") => ("7de5b0cd-8ae5-4142-b605-7edc29d6fb8a", "None", true),
            ("userentityinstancedata", "objectid") => ("11bcce6f-507c-4b02-afbf-97ec98401788", "SystemRequired", true),
            _ => (null, null, false)
        };
        return id is not null && entity is { Managed: true } && entity.Id != Guid.Empty &&
            field.Id == new Guid(id) && field.Required == required && field.Audit == audited &&
            field is { Type: "lookup", Managed: true, Secured: false, Options.Count: 0, Targets.Count: >= 3 and <= 4096 } &&
            field.Targets.Contains("new_blockeddate", StringComparer.Ordinal) &&
            field.Targets.Contains("new_channelslot", StringComparer.Ordinal) &&
            field.Targets.Distinct(StringComparer.Ordinal).Count() == field.Targets.Count;
    }

    /// <summary>從 D365 組織擁有的新表內建欄位白名單區別平台維護資料和額外自訂資料。</summary>
    private static bool IsServerField(SchemaFieldState field) => field.LogicalName switch
    {
        "createdby" or "createdonbehalfby" or "modifiedby" or "modifiedonbehalfby" =>
            field is { Type: "lookup", Targets: ["systemuser"] },
        "organizationid" => field is { Type: "lookup", Targets: ["organization"] },
        "createdon" or "modifiedon" or "overriddencreatedon" => field is { Type: "datetime", Targets.Count: 0 },
        "createdbyname" or "createdbyyominame" or "createdonbehalfbyname" or "createdonbehalfbyyominame" or
        "modifiedbyname" or "modifiedbyyominame" or "modifiedonbehalfbyname" or "modifiedonbehalfbyyominame" or
        "organizationidname" => field is { Type: "string", Targets.Count: 0 },
        "importsequencenumber" or "timezoneruleversionnumber" or "utcconversiontimezonecode" =>
            field is { Type: "integer", Targets.Count: 0 },
        "statecode" => field is { Type: "State", Targets.Count: 0 },
        "statuscode" => field is { Type: "Status", Targets.Count: 0 },
        "statecodename" or "statuscodename" => field is { Type: "Virtual", Targets.Count: 0 },
        "versionnumber" => field is { Type: "BigInt", Targets.Count: 0 },
        "new_surveyanswerid" => field is { Type: "Uniqueidentifier", Targets.Count: 0 },
        "new_surveyidname" => field is { Type: "string", Targets.Count: 0 },
        _ => false
    };

    /// <summary>定位由清單明列的必要查閱目標及兩端合併策略。</summary>
    private static bool HasRequiredLookup(SchemaEntity entity, string fieldName, string target, string merge) =>
        entity.Fields.Any(field => field.LogicalName == fieldName && field.Type == "lookup" &&
            field.Target == target && field.Required && field.CascadeMerge == merge);

    /// <summary>只有完整定義的固定替代鍵欄可作資料庫持久化唯一性。</summary>
    private static bool KeyUses(SchemaEntity entity, string keyName, string[] columns) =>
        entity.Keys is [var key] && key.LogicalName == keyName &&
        key.Attributes.SequenceEqual(columns, StringComparer.Ordinal) &&
        columns.All(name => entity.Fields.Any(field => field.LogicalName == name && field.Required));
}
