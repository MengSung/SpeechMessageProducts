/*
檔案整體說明
目的與定位：組成匿名資料表規劃的最小合成快照，以營運規劃中具名欄、鍵與讀回狀態
測試真正的結構規劃器。正式規劃 def 與測試權威欄位形狀分開宣告，避免同源斷言。
主要功能與流程：單期測試沿用最小前置形狀。整套離線重播把各期實際定義合成同一測試快照，
問卷沿用獨立形狀。正向確認規劃器順序和接線，反向逐期移除元件或索引狀態驗拒絕。
使用邊界與維護：每次呼叫獨立分配正式形狀 ID、collection 與資料合成物件；沒有真實
資料列、SDK、連線或資源，完全不執行資料庫新增。測試 owner 不共享或保存本次清單。
*/
using System;
using System.Collections.Generic;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>第 13 階段合成零變更與首次加入驗證用的完整範圍模型。</summary>
internal static class G5ReplayFixture
{
    /// <summary>依 G5 各表的獨立合成規格建快照。故意不把正式候選欄位投影成自己的 oracle。</summary>
    internal static SchemaSnapshot Create(bool includeSurvey)
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var g3 = SchemaFiles.LoadG3ProductPhase(root);
        var g2 = SchemaFiles.LoadG2ProductPhase(root);
        var publisher = Guid.NewGuid();
        var solution = Guid.NewGuid();
        var lifecycle = Field("new_lifecyclestatus", "choice", audit: false,
            options: Enumerable.Range(100000000, 9).ToArray());
        var rows = new List<SchemaEntityState>
        {
            Table("account", "OrganizationOwned", false, [lifecycle], []),
            Table("contact", "OrganizationOwned", false, [], []),
            Table("list", "OrganizationOwned", false, [], []),
            Table("new_approval", "OrganizationOwned", false, [], [])
        };
        rows.AddRange(g2.Entities.Select(table =>
            Table(table.LogicalName, table.OwnershipType ?? "OrganizationOwned", table.Audit,
                table.Fields.Select(field => Field(field.LogicalName, field.Type, table.Audit,
                    field.MaxLength == 0 ? null : field.MaxLength, field.Required)).ToArray(),
                table.Keys.Select(key => Key(key.LogicalName, key.Attributes)).ToArray())));
        rows.AddRange(g3.Entities.Select(table => Table(table.LogicalName, table.OwnershipType!, true, [], [])));
        string[] g4 = ["new_billingperiod", "new_billingcharge", "new_billingcontact", "new_paymentattempt",
            "new_quotamonth", "new_quotaledger", "new_platformquotasnapshot"];
        foreach (var name in g4)
            rows.Add(Table(name, "OrganizationOwned", false, [], [Key("fixture_only", ["fixture_key"])]));

        if (includeSurvey)
        {
            rows.Add(Table("new_survey", "UserOwned", true,
                [Field("new_name", "string", true, 100, true), Lookup("new_tenantid", "account", true),
                 Field("new_code", "string", true, 50, true),
                 Field("new_surveystatus", "choice", true, options: [100000000, 100000001, 100000002]),
                 Field("new_openson", "datetime", true), Field("new_closeson", "datetime", true),
                 Field("new_minimumresponses", "integer", true) with { Minimum = 5, Maximum = int.MaxValue }],
                [Key("new_ak_survey", ["new_tenantid", "new_code"])]));
            rows.Add(Table("new_surveyanswer", "OrganizationOwned", false,
                [Field("new_name", "string", false, 100, true), Lookup("new_surveyid", "new_survey", false),
                 Field("new_responsetoken", "string", false, 64, true), Field("new_weekkey", "string", false, 8),
                 Field("new_groupbucket", "string", false, 50), Field("new_answers", "memo", false, 2000) with { Secured = true },
                 Field("createdon", "datetime", false), Lookup("createdby", "systemuser", false)],
                [Key("new_ak_surveyanswer", ["new_surveyid", "new_responsetoken"])]));
            rows.Add(Table("new_surveyhandraise", "UserOwned", true,
                [Field("new_name", "string", true, 100, true), Lookup("new_tenantid", "account", true),
                 Lookup("new_surveyid", "new_survey", true), Lookup("new_contactid", "contact", true),
                 Field("new_item", "choice", true, required: true, options: [100000000, 100000001, 100000002, 100000003]),
                 Field("new_raisedon", "datetime", true)],
                [Key("new_ak_surveyhandraise", ["new_surveyid", "new_contactid", "new_item"])]));
        }

        return new SchemaSnapshot
        {
            Organization = "goodshepherd20",
            OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Version = "9.1.45.11", LanguageCode = 1028,
            Publishers = [new SchemaPublisherState(publisher, "SpeechMessagePublisher", "new")],
            Solutions = [new SchemaSolutionState(solution, "SpeechMessageCore", false, publisher)],
            Entities = rows.ToArray(),
            Components = rows.Select(entity => new SchemaComponentState(Guid.NewGuid(), 1, entity.Id)
            {
                RootBehavior = 0
            }).ToArray()
        };
    }

    /// <summary>獨立載入本基底的十個版本化階段，供完整離線重播核對順序和雜湊。</summary>
    internal static IReadOnlyList<SchemaDefinition> Definitions(string root)
    {
        const string organization = "goodshepherd20";
        var first = SchemaFiles.LoadForOrganization(root, organization);
        var second = SchemaFiles.LoadG1SecondBatch(root);
        var trial = G1SecondBatch.ExtendTrialStage(second);
        return [
            first, second, trial, G1BindingInvitePhase.Extend(trial),
            G2KeyColumnPhase.Create(), SchemaFiles.LoadG2ProductPhase(root),
            SchemaFiles.LoadG3ProductPhase(root),
            SchemaFiles.LoadG4PlatformPhase(root, organization), SchemaFiles.LoadG4LifecyclePhase(root, organization),
            SchemaFiles.LoadG5ProductPhase(root)
        ];
    }

    /// <summary>依前期候選建立同一份包含 Active 索引的合成快照，保留問卷使用獨立欄位形狀。</summary>
    internal static SchemaSnapshot CreateComplete(IReadOnlyList<SchemaDefinition> definitions)
    {
        var survey = Create(includeSurvey: true);
        var rows = definitions.Take(definitions.Count - 1)
            .SelectMany(stage => stage.Entities.Select(entity => (Entity: entity, stage.ActivePhase)))
            .GroupBy(item => item.Entity.LogicalName, StringComparer.Ordinal)
            .Select(group =>
            {
                var expected = group.Select(item => item.Entity).FirstOrDefault(entity => entity.IsNew) ?? group.First().Entity;
                var fields = group.SelectMany(item => item.Entity.Fields.Where(field => field.Phase <= item.ActivePhase))
                    .GroupBy(field => field.LogicalName, StringComparer.Ordinal)
                    .Select(field => ProjectField(field.Last(), expected.Audit)).ToArray();
                var keys = group.SelectMany(item => item.Entity.Keys)
                    .DistinctBy(key => key.LogicalName, StringComparer.Ordinal)
                    .Select(key => Key(key.LogicalName, key.Attributes)).ToArray();

                var (id, owner) = expected.LogicalName switch
                {
                    "new_localizedtext" => (new Guid("f417a3e7-d3d9-f111-8cca-00155d007916"), "OrganizationOwned"),
                    "new_offeringcategory" => (new Guid("8407cdf5-d3d9-f111-8cca-00155d007916"), "OrganizationOwned"),
                    "new_paymentintent" => (new Guid("f1af6102-49f0-f111-8cd3-00155d007916"), "UserOwned"),
                    "contact" => (new Guid("608861bc-50a4-4c5f-a02c-21fe1943e2cf"), "OrganizationOwned"),
                    "new_memberinvite" => (new Guid("ee61bfa7-b2ef-f111-8cd2-00155d007916"), "UserOwned"),
                    "new_linechannel" => (new Guid("28fee595-d3d9-f111-8cca-00155d007916"), "OrganizationOwned"),
                    _ => (Guid.NewGuid(), expected.OwnershipType ?? "OrganizationOwned")
                };

                return new SchemaEntityState(id, expected.LogicalName, expected.LogicalName + "id",
                    expected.PrimaryName, owner, expected.Audit || expected.LogicalName == "contact", expected.OptimisticConcurrency ?? true,
                    false, fields, keys);
            })
            .Concat(survey.Entities.Where(entity => entity.LogicalName.StartsWith("new_survey", StringComparison.Ordinal)))
            .ToArray();
        return survey with
        {
            Entities = rows,
            Components = rows.Select(entity => new SchemaComponentState(Guid.NewGuid(), 1, entity.Id)
            {
                RootBehavior = 0
            }).ToArray()
        };
    }

    /// <summary>以合成 Metadata 標記保留欄位限制及 local choice。實機稽核仍須用獨立讀回匯出。</summary>
    private static SchemaFieldState ProjectField(SchemaField field, bool audit) =>
        new(Guid.NewGuid(), field.LogicalName, field.Type, field.MaxLength == 0 ? null : field.MaxLength,
            field.Required ? "ApplicationRequired" : "None", field.Secured,
            field.Target.Length == 0 ? [] : [field.Target], field.Behavior, field.Format,
            field.Options.Select(option => option.Value).ToArray(), false, audit || field.RequiresAudit)
        {
            ChoiceIsGlobal = field.Type == "choice" ? false : null,
            Minimum = field.Minimum,
            Maximum = field.Maximum
        };

    /// <summary>未受管理新表的純值，合成 ID 只屬目前測試所需的關聯。</summary>
    private static SchemaEntityState Table(string name, string ownership, bool audit,
        IReadOnlyList<SchemaFieldState> fields, IReadOnlyList<SchemaKeyState> keys) =>
        new(Guid.NewGuid(), name, name + "id", "new_name", ownership, audit, true, false, fields, keys);

    /// <summary>獨立列出欄位型別、日期與選項，以滿足規劃器真實對照契約。</summary>
    private static SchemaFieldState Field(string name, string type, bool audit, int? length = null,
        bool required = false, int[]? options = null) =>
        new(Guid.NewGuid(), name, type, length, required ? "ApplicationRequired" : "None", false, [],
            type == "datetime" ? "UserLocal" : "", type == "datetime" ? "DateAndTime" : "", options ?? [], false, audit)
        {
            ChoiceIsGlobal = type == "choice" ? false : null
        };

    /// <summary>建立正式單目標的純查閱，以便注入錯誤聯絡人或反向查閱。</summary>
    private static SchemaFieldState Lookup(string name, string target, bool audit) =>
        Field(name, "lookup", audit, required: true) with { Targets = [target] };

    /// <summary>測試用 Active 替代索引，僅證明零計畫判斷。</summary>
    private static SchemaKeyState Key(string name, IReadOnlyList<string> columns) =>
        new(Guid.NewGuid(), name, columns, "Active");
}
