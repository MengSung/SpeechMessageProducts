/*
 * 檔案整體說明
 * 目的與定位：供 CR-A-007 在核定測試複本規劃綁定唯一鍵前，盤點既有會友綁定狀況。
 * 主要流程：檢查固定唯讀命令與組織名稱、GUID，先讀已明示 GoodShepherd2 的教會帳戶，
 * 再從正式 account 查閱分批讀取其會友。將空值、格式異常、同教會重複識別各自計數。
 * 使用邊界與維護：相同 LINE 識別得存在不同教會。含停用會友以免忽略唯一鍵衝突，
 * 無產品標記或不具教會旗標的舊 account 不在本次盤點。識別值僅供命令內比對，
 * 不寫檔、不輸出逐筆內容、不跨請求快取。分頁、筆數及查閱集合有上限。
 * 同步 SDK 租約由命令擁有，查詢回傳並檢查取消後才發布計數，失敗先歸還再告警。
 * 不產生結構 plan 或寫入資料；離線替身驗證資料範圍、結果區分、取消及全量失敗拒絕。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>部署工具的 CR-A-007 唯讀命令，既有寫入與結構入口仍由各自的解析器處理。</summary>
internal static partial class DeploymentCli
{
    private const string ContactBindingInventoryCommand = "inspect-contact-bindings";
    private const string ContactBindingOrganization = "goodshepherd20";
    private const string ContactBindingProduct = "GoodShepherd2";
    private static readonly Guid ContactBindingOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只從固定測試組織借單次 SDK 租約。錯誤及不完整來源不發布部分計數。</summary>
    private static int RunContactBindingInventory(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != ContactBindingOrganization ||
            args is not [ContactBindingInventoryCommand, "--org", ContactBindingOrganization])
        {
            output.WriteLine("Contact binding inventory requires the approved test organization and read-only syntax.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            string result;
            using (var lease = connector.Connect(target.Name))
                result = ReadContactBindings(lease.Service, ct);
            ct.ThrowIfCancellationRequested();
            output.WriteLine(result);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Contact binding inventory cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("Contact binding inventory diagnostic reporting failed."); } catch { } }
            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine($"Contact binding inventory failed ({exception.GetType().Name}).");
            return 1;
        }
    }

    /// <summary>
    /// 以已驗證教會 account 查閱分批讀會友。LINE 識別的十六進位大小寫共用比較鍵，
    /// 只在同教會內計重複；比較鍵不影響後續產品的身分驗證，亦不離開本操作。
    /// </summary>
    private static string ReadContactBindings(IOrganizationService service, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse
            { Detail: { UniqueName: ContactBindingOrganization } detail } || detail.OrganizationId != ContactBindingOrganizationId)
            throw new InvalidDataException("Contact binding inventory requires the approved organization identity.");

        var reader = new LegacyRegistrationExporter.MetadataReader(service, 500, 50_000, 100, ct);
        var churches = new HashSet<Guid>();
        foreach (var account in reader.Read("account", ["new_product", "new_istenant"], "new_product", [ContactBindingProduct]))
        {
            if (account.GetAttributeValue<string>("new_product") != ContactBindingProduct)
                throw new InvalidDataException("Contact binding inventory encountered an incompatible account scope.");
            if (account.GetAttributeValue<OptionSetValue>("new_istenant") is { Value: 100000001 })
                churches.Add(account.Id);
        }

        var bindings = new Dictionary<(Guid Church, Guid Subject), int>();
        var empty = 0;
        var invalid = 0;
        var canonical = 0;
        var duplicateGroups = 0;
        var duplicateRows = 0;
        foreach (var row in reader.Related("contact", ["parentcustomerid", "new_lineid"], "parentcustomerid", churches))
        {
            if (row.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } parent ||
                !churches.Contains(parent.Id))
                throw new InvalidDataException("Contact binding inventory encountered an incompatible contact scope.");

            if (!row.Attributes.TryGetValue("new_lineid", out var value) || value is null || value is string { Length: 0 })
            {
                empty++;
                continue;
            }

            // 33 字元的既有 LINE 識別只有固定 U 與 32 位十六進位可以比較，不推定其他歷史格式。
            if (value is not string { Length: 33 } line || line[0] != 'U' ||
                !Guid.TryParseExact(line.AsSpan(1), "N", out var subject))
            {
                invalid++;
                continue;
            }

            canonical++;
            var key = (parent.Id, subject);
            var prior = bindings.GetValueOrDefault(key);
            bindings[key] = prior + 1;
            if (prior > 0) duplicateRows++;
            if (prior == 1) duplicateGroups++;
        }

        return JsonSerializer.Serialize(new
        {
            organization = ContactBindingOrganization,
            churches = churches.Count,
            contacts = empty + invalid + canonical,
            empty,
            invalid,
            canonical,
            duplicateGroups,
            duplicateRows
        });
    }
}
