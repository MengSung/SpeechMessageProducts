/*
檔案整體說明
目的與定位：M1 好管家預演的 F12 前置讀回。只接受核定 construction 中 b001 和 b002 對應的兩個已配置測試租戶。
主要功能與流程：載入兩份已確認建立的清冊，拒絕重用正式租戶或聯絡人。以短命租約核對實際組織、兩筆啟用的父租戶、各自名額與 Channel，以及同一核定手機在兩個租戶下的不同正式聯絡人。關閉租約後才進入寫前與發送流程。
使用邊界與維護：呼叫端提供核定目標、特定手機與 Channel，須先取得計畫指定資源鎖、完成站台及實機前置。此檔僅以唯讀 SDK 查證。送出與其獨立讀回委派由外層擁有，不在本檔讀密鑰、發出清理命令或寫入 D365。
資源與隔離：租約由本檔單獨擁有，不和發送共用。聯絡人值只在當次驗證的記憶體內比較，清冊只含正式鍵。取消及故障在進入寫前流程前必須完成 SDK 呼叫及關閉，不殘留背景工作。SDK 呼叫的連線及傳輸逾時由核定 connector 提供。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.TestTenants;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>在第二個測試租戶及兩個正式會友均已確認後，才開放 M1 寫前與送出。</summary>
internal static class M1GoodButlerAllocatedRun
{
    private const string Organization = "construction";

    /// <summary>
    /// 以核定組織及同一 Channel 的兩個完整租戶配置進入寫前流程。發送之前已釋放驗證租約。
    /// 只有可信的 M1 組合入口可用此方法，連線前須在固定資源鎖內確認兩份清冊屬本輪。
    /// </summary>
    internal static async Task<DeleteRequest[]> RunAsync(string evidenceRoot, string tenantArtifactRoot, Guid run,
        OrganizationDefinition target, Guid organization, string channel, string member, IOrganizationConnector connector,
        Func<M1GoodButlerPushOperation, CancellationToken, Task<M1GoodButlerSendEvidence>> sendAndReadback, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(sendAndReadback);
        ct.ThrowIfCancellationRequested();
        if (target is not { Name: Organization, Kind: "test" } || string.IsNullOrWhiteSpace(target.Host) ||
            organization == Guid.Empty || run == Guid.Empty ||
            channel is not { Length: 10 } || !channel.All(char.IsAsciiDigit) ||
            member is not { Length: 33 } || member[0] != 'U' || !member.Skip(1).All(char.IsAsciiHexDigitLower) ||
            !Path.IsPathFullyQualified(evidenceRoot) || !Path.IsPathFullyQualified(tenantArtifactRoot))
            throw Rejected();

        SchemaDeploymentCli.EnsureNoLinks(Path.Combine(tenantArtifactRoot, "test-tenants"));
        var first = ReadConfirmedManifest(tenantArtifactRoot, "b001");
        var second = ReadConfirmedManifest(tenantArtifactRoot, "b002");
        if (first.Tenant == second.Tenant || first.Contact == second.Contact) throw Rejected();

        ct.ThrowIfCancellationRequested();
        using (var lease = connector.Connect(Organization))
        {
            var service = lease.Service;
            ProductionGuard.VerifyServer(service, target, ct);
            if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse identity || identity.OrganizationId != organization)
                throw Rejected();

            var tenants = new TestTenantService(service, Organization, M1GoodButlerSendProof.Product, tenantArtifactRoot);
            VerifyTenantMember(service, tenants, "b001", first, channel, member, ct);
            VerifyTenantMember(service, tenants, "b002", second, channel, member, ct);
        }

        return await M1GoodButlerPushRun.RunAsync(evidenceRoot, run, organization, channel, first.Tenant, second.Tenant,
            sendAndReadback, ct).ConfigureAwait(false);
    }

    /// <summary>只讀 F12 已確認清冊的正式主鍵。單一預演租戶只接受一個清冊會員，避免交錯身份或測試延伸。</summary>
    private static (Guid Tenant, Guid Contact) ReadConfirmedManifest(string artifactRoot, string code)
    {
        var manifest = TestTenantManifest.Load(artifactRoot, Organization, code);
        if (manifest.Product != M1GoodButlerSendProof.Product || manifest.CreationOutcome != TestTenantCreationOutcome.Confirmed)
            throw Rejected();

        var contact = manifest.Records.Where(record => record.EntityLogicalName == "contact").Take(2).ToArray();
        if (contact.Length != 1) throw Rejected();
        return (manifest.TenantId, contact[0].Id);
    }

    /// <summary>讀回完整分配鍵與確切會員，確保代碼、啟用狀態及資料庫父 lookup 均對應寫前租戶。</summary>
    private static void VerifyTenantMember(IOrganizationService service, TestTenantService tenants, string code,
        (Guid Tenant, Guid Contact) allocation, string channel, string member, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var account = service.Retrieve("account", allocation.Tenant, new ColumnSet("accountid", "new_tenantcode", "statecode"));
        if (account.LogicalName != "account" || account.Id != allocation.Tenant ||
            account.GetAttributeValue<Guid>("accountid") != allocation.Tenant || account.GetAttributeValue<string>("new_tenantcode") != code ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || tenants.ReadChannelKey(code, ct) != channel)
            throw Rejected();

        ct.ThrowIfCancellationRequested();
        var contact = service.Retrieve("contact", allocation.Contact, new ColumnSet("contactid", "statecode", "parentcustomerid", "new_lineid"));
        ct.ThrowIfCancellationRequested();
        if (contact.LogicalName != "contact" || contact.Id != allocation.Contact ||
            contact.GetAttributeValue<Guid>("contactid") != allocation.Contact ||
            contact.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            contact.GetAttributeValue<EntityReference>("parentcustomerid") is not { LogicalName: "account" } parent ||
            parent.Id != allocation.Tenant || contact.GetAttributeValue<string>("new_lineid") != member)
            throw Rejected();
    }

    /// <summary>固定拒絕分類，避免證據或輸出包含 LINE 識別值、租戶或組織資料。</summary>
    private static InvalidDataException Rejected() => new("M1 GoodButler allocation verification rejected.");
}
