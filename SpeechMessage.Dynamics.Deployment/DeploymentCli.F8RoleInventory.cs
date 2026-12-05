/*
 * 檔案整體說明
 * 目的與定位：為 C-038 在選擇小組長角色種子前，提供測試組織 F8 角色代碼唯讀盤點。
 * 主要流程：驗證固定命令及 goodshepherd20 組織 GUID，借用一個部署 SDK 租約。
 * 只分頁讀角色的代碼、教會查閱與狀態。按正式教會及角色代碼核對唯一性，再輸出排序後的代碼及狀態計數。
 * 使用邊界與維護：角色盤點不代表某會友有指派或權限。查閱 ID 只用於本命令內的唯一性檢查；
 * 不讀名稱、會友或指派，也不把 ID 納入輸出。查詢設列與頁上限，取消或來源不完整時中止，
 * 完整驗證且 SDK 租約釋放後才輸出結果。無資料寫入、長期快取、背景工作或跨組織狀態。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment;

internal static partial class DeploymentCli
{
    private const string F8RoleInventoryCommand = "inspect-f8-roles";
    private static readonly Guid F8RoleInventoryOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只有固定測試複本與唯讀語法可進入盤點，租約於輸出與所有錯誤回報前歸還。</summary>
    private static int RunF8RoleInventory(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20" ||
            args is not [F8RoleInventoryCommand, "--org", "goodshepherd20"])
        {
            output.WriteLine("F8 role inventory requires the approved test organization and read-only syntax.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            string summary;
            using (var lease = connector.Connect(target.Name))
                summary = ReadF8RoleInventory(lease.Service, ct);
            ct.ThrowIfCancellationRequested();
            output.WriteLine(summary);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("F8 role inventory cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("F8 role inventory diagnostic reporting failed."); } catch { } }
            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine($"F8 role inventory failed ({exception.GetType().Name}).");
            return 1;
        }
    }

    /// <summary>
    /// 以單次有界分頁檢查相同教會內的代碼唯一性；不同教會同代碼完整保留並計數。
    /// 只有代碼、啟用與停用筆數離開盤點。借入服務仍由 CLI 擁有及釋放。
    /// </summary>
    private static string ReadF8RoleInventory(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse
            { Detail: { UniqueName: "goodshepherd20" } detail } || detail.OrganizationId != F8RoleInventoryOrganizationId)
            throw new InvalidDataException("F8 role inventory requires the approved organization identity.");

        var reader = new LegacyRegistrationExporter.MetadataReader(service, 500, 10_000, 20, ct);
        var known = new HashSet<(Guid Tenant, string Code)>();
        var counts = new SortedDictionary<string, (int Active, int Inactive)>(StringComparer.Ordinal);
        foreach (var row in reader.Read("new_role", ["new_code", "new_tenantid", "statecode"]))
        {
            var code = row.GetAttributeValue<string>("new_code");
            if (string.IsNullOrWhiteSpace(code) || code.Length > 64 || code != code.Trim() || code.Any(char.IsControl) ||
                row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
                tenant.Id == Guid.Empty || row.GetAttributeValue<OptionSetValue>("statecode") is not { Value: 0 or 1 } state ||
                !known.Add((tenant.Id, code.ToUpperInvariant())))
                throw new InvalidDataException("F8 role inventory encountered an invalid or repeated role.");

            var count = counts.GetValueOrDefault(code);
            counts[code] = state.Value == 0 ? (count.Active + 1, count.Inactive) : (count.Active, count.Inactive + 1);
        }

        return JsonSerializer.Serialize(new
        {
            organization = "goodshepherd20",
            roleCount = known.Count,
            codes = counts.Select(pair => new { code = pair.Key, active = pair.Value.Active, inactive = pair.Value.Inactive })
        });
    }
}
