/*
檔案整體說明
目的與定位：CX-034 父動作 V2 的 SDK 新增及逐列讀回。只接受部署端在同一鎖內取得的觀察及核准。
主要功能與流程：重建預檢圖並以實際服務的組織識別、版本和 WhoAmI 核對獨立部署者。五個主操作以外掛類型繫結父列，
請求及回應只引用本輪正式父識別。首寫前同一租約重讀核准 ExecutePrivilege 的唯一正式列，並核原操作者與拒絕對照的當次權限結果；不保存其他權限。
再讀專屬組件內容、原父型別及兩個啟用的 account 同步守門，確認沒有漏註冊或錯綁。每次送出前落檔，逐列驗證成功後才處理下一筆。
失敗處理：保留中斷時的意圖與已知正式識別，任何不確定回應均交外層重新盤點，禁止自動重送。
使用邊界與維護：呼叫端擁有 SDK 租約、操作目錄、寫鎖與取消時限。同步等待 SDK 返回後檢查取消，
本輪最多保留 121 個元件識別。合成 SDK 測試涵蓋身份錯置、子列讀回漂移、重複識別與回覆遺失。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Preflight = SpeechMessage.Dynamics.Deployment.Schema.F12ParentDeploymentPreflight;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>把可信部署端重驗的固定五個動作轉成同一測試組織的新增請求，逐筆保全正式身分。</summary>
internal static class F12ParentRegistration
{
    /// <summary>完整預檢後才可首寫。子欄位只連結本輪父列，任一故障立即停止且保留原始例外。</summary>
    internal static void Apply(IOrganizationService service, string directory, ReadOnlyMemory<byte> wire,
        Preflight.ApprovedRuntime approval, Preflight.Observation observation, Guid expectedDeploymentUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var plan = Preflight.Build(wire, approval, observation);
        // 部署者來自受控租約，與日後呼叫父動作的操作者及外掛執行者分開比對。
        if (expectedDeploymentUserId == Guid.Empty ||
            approval.Plugin.TypeName != F12AccountGuardReadback.ParentTypeName)
            throw Invalid();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
            detail.UniqueName != plan.Target.Organization || detail.OrganizationId != plan.Target.OrganizationId ||
            detail.OrganizationVersion != plan.Target.ServerVersion.ToString())
            throw Invalid();
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse caller ||
            caller.OrganizationId != plan.Target.OrganizationId || caller.UserId != expectedDeploymentUserId)
            throw Invalid();
        var access = observation.Access;
        RequireExecutePrivilege(service, approval.Privilege, approval.OperatorId, access.DeniedPrincipalId, ct);
        var accessVerifiedUtc = DateTimeOffset.UtcNow;
        var guardReadback = F12AccountGuardReadback.Read(service, approval.Plugin, ct);
        ct.ThrowIfCancellationRequested();
        SchemaFiles.WriteNew(directory, "f12-execute-privilege.json",
            new { plan.Target.ObservationId, VerifiedUtc = accessVerifiedUtc, approval.Privilege, approval.OperatorId,
                access.DeniedPrincipalId, OperatorHasPrivilege = true, DeniedPrincipalHasPrivilege = false });
        SchemaFiles.WriteNew(directory, "f12-account-guards.json",
            new { plan.Target.ObservationId, approval.Plugin.AssemblyId, approval.Plugin.AssemblySha256,
                guardReadback.Assembly, guardReadback.Guards });
        var identities = new HashSet<Guid>();
        var receipts = new List<Component>(121);
        SchemaFiles.WriteNew(directory, "f12-plan.json", plan);
        foreach (var parent in plan.Parents)
        {
            var parentId = Create(() => new Entity(parent.Table)
            {
                ["name"] = parent.UniqueName,
                ["uniquename"] = parent.UniqueName,
                ["bindingtype"] = new OptionSetValue(parent.BindingType),
                ["isfunction"] = parent.IsFunction,
                ["allowedcustomprocessingsteptype"] = new OptionSetValue(parent.AllowedCustomProcessingStepType),
                ["plugintypeid"] = new EntityReference("plugintype", parent.PluginTypeId),
                ["executeprivilegename"] = parent.ExecutePrivilegeName
            }, null);
            foreach (var child in parent.Children)
                Create(() => ChildRow(child, parentId), parentId);
        }
        ct.ThrowIfCancellationRequested();
        SchemaFiles.WriteNew(directory, "f12-components.json", receipts);

        // SDK 可改寫 Target，故以獨立建立的第二份純候選核對回應，避免採信送出後的可變來源。
        Guid Create(Func<Entity> build, Guid? parentId)
        {
            ct.ThrowIfCancellationRequested();
            var expected = build();
            var number = receipts.Count + 1;
            var prefix = FormattableString.Invariant($"f12-{number:D3}");
            var name = expected.GetAttributeValue<string>("uniquename");
            SchemaFiles.WriteNew(directory, prefix + "-intent.json",
                new { plan.Target.ObservationId, expected.LogicalName, Name = name, ParentId = parentId });
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new CreateRequest
                { Target = build(), Parameters = { ["SolutionUniqueName"] = "SpeechMessageCore" } })
                is not CreateResponse created || created.id == Guid.Empty || !identities.Add(created.id))
                throw Invalid();
            var receipt = new Component(expected.LogicalName, name, parentId, created.id);
            SchemaFiles.WriteNew(directory, prefix + "-created.json", receipt);
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new RetrieveRequest
            {
                Target = new EntityReference(expected.LogicalName, created.id),
                ColumnSet = new ColumnSet(expected.Attributes.Keys.ToArray())
            }) is not RetrieveResponse { Entity: { } actual } || actual.Id != created.id ||
                actual.LogicalName != expected.LogicalName ||
                expected.Attributes.Any(pair => !actual.Attributes.TryGetValue(pair.Key, out var value) ||
                    !Matches(pair.Value, value)))
                throw Invalid();
            ct.ThrowIfCancellationRequested();
            receipts.Add(receipt);
            return created.id;
        }
    }

    /// <summary>
    /// 從同一組織租約讀原有 ExecutePrivilege 的唯一正式列，再依正式主體核對 SDK 各自回傳的權限。
    /// 此讀回只驗入口權限差異。外掛執行者的資料列權限、權威時鐘與回滾仍由各自的前置證據驗證。
    /// </summary>
    private static void RequireExecutePrivilege(IOrganizationService service, Preflight.PrivilegeIdentity privilege,
        Guid operatorId, Guid deniedPrincipalId, CancellationToken ct)
    {
        var query = new QueryExpression("privilege")
        {
            ColumnSet = new ColumnSet("name"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 2 }
        };
        query.Criteria.AddCondition("name", ConditionOperator.Equal, privilege.Name);
        ct.ThrowIfCancellationRequested();
        var rows = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is null || rows.MoreRecords || rows.Entities.Count != 1 ||
            rows.Entities[0] is not { LogicalName: "privilege" } row || row.Id != privilege.Id ||
            row.GetAttributeValue<string>("name") != privilege.Name ||
            !HasPrivilege(operatorId) || HasPrivilege(deniedPrincipalId))
            throw Invalid();

        // 查詢由已驗部署者發出，目標只採原核准與對照 ID。回應缺值不得推論為沒有權限。
        bool HasPrivilege(Guid subjectId)
        {
            ct.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveUserPrivilegesRequest { UserId = subjectId });
            ct.ThrowIfCancellationRequested();
            if (response is not RetrieveUserPrivilegesResponse privileges ||
                !privileges.Results.TryGetValue("RolePrivileges", out var value) ||
                value is not RolePrivilege[] { Length: <= 50_000 } observed)
                throw Invalid();

            bool found = false;
            foreach (var item in observed)
            {
                if (item is null || item.PrivilegeId == Guid.Empty)
                    throw Invalid();
                found |= item.PrivilegeId == privilege.Id;
            }
            return found;
        }
    }

    /// <summary>子元件必填旗標僅適用請求，實體參照的目標名稱來自傳輸清冊。</summary>
    private static Entity ChildRow(Preflight.Child child, Guid parentId)
    {
        var row = new Entity(child.Table)
        {
            ["customapiid"] = new EntityReference("customapi", parentId),
            ["name"] = child.Field.Name,
            ["uniquename"] = child.Field.Name,
            ["type"] = new OptionSetValue(child.Field.WireType)
        };
        if (child.IsOptional.HasValue) row["isoptional"] = child.IsOptional.Value;
        if (child.Field.ReferenceTarget is { } target) row["entitylogicalname"] = target;
        return row;
    }

    /// <summary>精確比較正式參照與選項值，顯示標籤由伺服器決定，不能作為身分。</summary>
    private static bool Matches(object expected, object actual) => (expected, actual) switch
    {
        (EntityReference a, EntityReference b) => a.Id == b.Id && a.LogicalName == b.LogicalName,
        (OptionSetValue a, OptionSetValue b) => a.Value == b.Value,
        _ => expected.Equals(actual)
    };

    /// <summary>記錄部署順序與正式父子識別，供中斷後核對，沒有帳戶資料或憑證。</summary>
    private sealed record Component(string Table, string Name, Guid? ParentId, Guid Id);

    private static InvalidDataException Invalid() => new("F12 parent registration identity or readback mismatch.");
}
