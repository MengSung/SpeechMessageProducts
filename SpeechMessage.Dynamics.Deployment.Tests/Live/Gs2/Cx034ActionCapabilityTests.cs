/*
檔案整體說明
目的與定位：唯讀核對 goodshepherd20 對 CX-034 F12 父 Action 的中繼資料與訊息表。
主要流程：從固定部署組織及線 C 環境鎖取得唯讀 SDK 租約，讀既有 customapi、workflow 及 account
註冊系統欄，並逐一搜尋保留、建戶、確認、開始清理及完成清理五個父訊息和舊建戶別名的登錄狀態。
只輸出形狀與筆數，不讀帳戶、案件、權限名冊或設定值。
使用邊界與維護：不能以表欄的可建立旗標推定實際有效權限。事務、註冊及服務身分仍須各自取證。
單次案例同步執行並由通用部署讀回 owner 釋放連線、組態與鎖，不修改、啟用、發布或嘗試呼叫目標訊息。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// <summary>保留 metadata 定義的輸入欄與已有訊息數，部署寫入能力保持待驗。</summary>
    internal string CaptureF12RegistrationCapability()
    {
        var tables = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["customapi"] = ["uniquename", "name", "bindingtype", "isfunction", "allowedcustomprocessingsteptype",
                "executeprivilegename", "plugintypeid", "isprivate"],
            ["customapirequestparameter"] = ["customapiid", "uniquename", "type", "isoptional"],
            ["customapiresponseproperty"] = ["customapiid", "uniquename", "type"],
            ["workflow"] = ["uniquename", "name", "category", "mode", "type", "primaryentity", "xaml", "statecode", "statuscode"],
            ["sdkmessage"] = ["name", "isprivate", "ismanaged", "customizationlevel"],
        };
        var metadata = tables.Select(pair =>
        {
            var row = ReadMetadata(pair.Key);
            return new
            {
                Entity = pair.Key,
                row.PrimaryIdAttribute,
                Fields = pair.Value.Select(name =>
                {
                    var attribute = row.Attributes.SingleOrDefault(candidate => candidate.LogicalName == name);
                    return new { Name = name, Present = attribute is not null, Creatable = attribute?.IsValidForCreate,
                        Readable = attribute?.IsValidForRead, Kind = attribute?.AttributeType?.ToString() };
                }).ToArray()
            };
        }).ToArray();
        // 原建戶別名與五個目前父訊息分開盤點，避免把未知清理訊息或同名舊工作流程視為已獲准的入口。
        string[] names =
        [
            "F12CreateReservedAccount",
            "new_F12ReserveAccount",
            "new_F12CreateReservedAccount",
            "new_F12ConfirmReservedAccount",
            "new_F12BeginReservedCleanup",
            "new_F12FinishReservedCleanup"
        ];
        var messages = names.Select(name =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filter = new QueryExpression("sdkmessage") { TopCount = 2, ColumnSet = new ColumnSet("name", "isprivate", "ismanaged") };
            filter.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            var rows = service.RetrieveMultiple(filter);
            Require(!rows.MoreRecords && rows.Entities.Count < 2 && rows.Entities.All(row =>
                row.LogicalName == "sdkmessage" && row.Id != Guid.Empty &&
                string.Equals(row.GetAttributeValue<string>("name"), name, StringComparison.OrdinalIgnoreCase)),
                "F12 registration uniqueness");
            return new { Name = name, Count = rows.Entities.Count };
        }).ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-capability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return SchemaFiles.WriteNew(directory, "capability.json", new
        {
            Organization = OrganizationName,
            ObservedUtc = DateTimeOffset.UtcNow,
            Metadata = metadata,
            Messages = messages,
            ExecutePrivilegeProven = false,
            SynchronousTransactionProven = false,
        });
    }
}
