/*
檔案整體說明
目的與定位：唯讀核對 goodshepherd20 對 CX-034 F12 父 Action 的中繼資料與訊息表。
主要流程：從固定部署組織及線 C 環境鎖取得唯讀 SDK 租約。用 RetrieveAttribute 單欄查四份
已發布 OptionMetadata，再搜尋五個父訊息及舊建戶別名，只追查精確命中的 Custom API 指定權限和外掛類型。
只輸出核定名稱、正式識別、欄位選項證據和狀態，不輸出未核對標籤、權限原名、外掛設定、
使用者或角色、業務資料及 SDK 錯誤本文。
使用邊界與維護：找到權限或外掛列仍不能證明可有效執行、同步事務或同一服務身分。
新版回執引用舊欄位能力快照的 SHA-256，以單欄選項和精確組件讀回補足歷史回執。
單次案例同步執行並由通用部署讀回 owner 釋放連線、組態與鎖，不修改、啟用、發布或嘗試呼叫目標訊息。
*/
using System;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>針對固定專用 F12 註冊形狀取證。報告只能用於區分已知與待驗能力。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G1-7")]
public sealed class Cx034ActionCapabilityTests
{
    /// <summary>只執行測試組織的核准 metadata 與 SDK 登錄讀回。</summary>
    [Fact]
    public void CaptureF12RegistrationCapability() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureF12RegistrationCapability()), "G1-7");
}

internal sealed partial class Gs2ReadbackTestBase
{
    /// <summary>保存正式欄位選項及已登錄 Action 識別，執行權限、外掛能力和寫入保持待驗。</summary>
    internal string CaptureF12RegistrationCapability()
    {
        var options = Cx034ActionCapabilityProjection.Fields().Select(ReadF12OptionField).ToArray();
        var registrations = F12ParentActionDeployment.NamesToInspect().Select(ReadF12Action).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-capability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return SchemaFiles.WriteNew(directory, "capability.json", new
        {
            EvidenceVersion = 2,
            Organization = OrganizationName,
            OrganizationId = F12ParentActionDeployment.Candidate().OrganizationId,
            ObservedUtc = DateTimeOffset.UtcNow,
            HistoricalCapabilitySha256 = F12ParentActionDeployment.HistoricalSha256,
            Options = options,
            Messages = registrations,
            ExecutePrivilegeProven = false,
            SynchronousTransactionProven = false,
        });
    }

    /// <summary>只讀四個核定欄的正式發佈版本。有型別的 SDK 故障僅輸出數字，取消仍向外傳播。</summary>
    private Cx034ActionCapabilityProjection.ChoiceEvidence ReadF12OptionField(Cx034ActionCapabilityProjection.ChoiceField field)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = service.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = field.Entity,
                LogicalName = field.Attribute,
                RetrieveAsIfPublished = false
            }) as RetrieveAttributeResponse;
            cancellationToken.ThrowIfCancellationRequested();
            return Cx034ActionCapabilityProjection.Project(field, response?.AttributeMetadata);
        }
        catch (FaultException<OrganizationServiceFault> failure) when (failure.Detail is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Cx034ActionCapabilityProjection.SdkFault(field, failure.Detail.ErrorCode);
        }
    }

    /// <summary>分別查精確 SDK 訊息和 Custom API。函數、舊別名、錯名或歧義列不追查額外身分。</summary>
    private F12ActionEvidence ReadF12Action(string name)
    {
        var messages = QueryF12Evidence("sdkmessage", "name", name, new ColumnSet("name"));
        var apiRows = QueryF12Evidence("customapi", "uniquename", name,
            new ColumnSet("uniquename", "isfunction", "executeprivilegename", "plugintypeid"));
        var message = Cx034ActionCapabilityProjection.Identity(messages, "sdkmessage", "name", name);
        var api = Cx034ActionCapabilityProjection.Identity(apiRows, "customapi", "uniquename", name);
        const string oldAlias = "F12CreateReservedAccount";
        if (api.Id is null || name == oldAlias)
            return new(name, name == oldAlias, message, api, null, new("NotInspected"), new("NotInspected"));
        var row = apiRows.Entities[0];
        var isFunction = row.GetAttributeValue<bool?>("isfunction");
        if (isFunction is not false)
            return new(name, false, message, api, isFunction, new("NotInspected"), new("NotInspected"));
        return new(name, false, message, api, false, ReadF12Privilege(row), ReadF12PluginType(row));
    }

    /// <summary>只跟進同一 Action 已設定的精確權限名，證據省略原名，也不查角色或使用者。</summary>
    private F12ReferenceEvidence ReadF12Privilege(Entity row)
    {
        if (!row.Attributes.TryGetValue("executeprivilegename", out var value) || value is null)
            return new("NotConfigured");
        if (value is not string name || name.Length > 256 || name.Any(char.IsControl))
            return new("InvalidReference");
        if (string.IsNullOrWhiteSpace(name))
            return new("NotConfigured");
        var match = Cx034ActionCapabilityProjection.Identity(
            QueryF12Evidence("privilege", "name", name, new ColumnSet("name")), "privilege", "name", name);
        return new(match.State, match.Id);
    }

    /// <summary>只用同一 Action 的正式 plugintype 參照查存在性，不讀類型、方案本文或設定。</summary>
    private F12ReferenceEvidence ReadF12PluginType(Entity row)
    {
        if (!row.Attributes.TryGetValue("plugintypeid", out var value) || value is null)
            return new("NotConfigured");
        if (value is not EntityReference { LogicalName: "plugintype" } type || type.Id == Guid.Empty)
            return new("InvalidReference");
        var rows = QueryF12Evidence("plugintype", "plugintypeid", type.Id, new ColumnSet("plugintypeid"));
        if (rows.MoreRecords || rows.Entities.Count > 1) return new("Ambiguous");
        if (rows.Entities.Count == 0) return new("NotFound");
        var found = rows.Entities[0];
        return found.LogicalName == "plugintype" && found.Id == type.Id ? new("ExactIdentity", found.Id) : new("InvalidIdentity");
    }

    /// <summary>等值查詢與兩列上限固定，沒有分頁或寫入。取消時不回傳部分 SDK 集合。</summary>
    private EntityCollection QueryF12Evidence(string table, string key, object value, ColumnSet columns)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = columns };
        query.Criteria.AddCondition(key, ConditionOperator.Equal, value);
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>只保存已核對的正式關聯 ID 和診斷狀態。</summary>
    private sealed record F12ReferenceEvidence(string State, Guid? Id = null);

    /// <summary>五個正式名稱和舊別名的獨立唯讀結果，訊息與 Custom API 同名不代表兩者已連接。</summary>
    private sealed record F12ActionEvidence(string Name, bool IsLegacyAlias, Cx034ActionCapabilityProjection.RegistrationIdentity Message,
        Cx034ActionCapabilityProjection.RegistrationIdentity CustomApi, bool? IsFunction,
        F12ReferenceEvidence ExecutePrivilege, F12ReferenceEvidence PluginType);
}
