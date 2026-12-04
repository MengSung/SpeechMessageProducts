/*
 * 檔案整體說明
 * 目的與定位：供 CR-A-004、C-032 在建立案件替代鍵前盤點核准的好牧人測試複本。
 * 主要功能與流程：核對正式組織與已發布 Lookup，再以正式帳戶主鍵順序讀取單欄，分類空值、
 * 非空值及重複案件，並回報索引狀態。缺少索引且無重複只代表可規劃，仍須實際查索引為 Active。
 * 使用邊界與維護：同步借用單次 SDK 租約，不持有連線所有權。暫存識別限制在五萬筆內，
 * 只活在同一操作，不輸出 ID、案件、教會資料或秘密。取消及錯誤中止盤點，不輸出部分計數。
 * 合成測試驗證讀取範圍、重複及現有索引。此程式不修欄位、不建索引、不變更業務資料。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>保存唯讀盤點的純計數與歸納結果，不保存查閱內容。</summary>
/// <param name="Total">已完整掃描的帳戶筆數。</param>
/// <param name="Empty">沒有開通案件查閱的帳戶筆數。</param>
/// <param name="Populated">有合法案件查閱的帳戶筆數。</param>
/// <param name="Duplicates">超過同一案件第一個帳戶的列數。</param>
/// <param name="IndexStatus">已發布的索引狀態，缺少時為 Missing。</param>
/// <param name="Decision">可規劃 Lookup 鍵、Lookup 鍵已啟用或使用字串備案。</param>
internal sealed record ApplicationKeyInspection(int Total, int Empty, int Populated, int Duplicates, string IndexStatus, string Decision);

/// <summary>只讀取固定好牧人 2.0 複本的帳戶開通案件查閱。</summary>
internal static class ApplicationKeyReadiness
{
    internal const string Organization = "goodshepherd20";
    internal const string Command = "inspect-application-key";
    private const string Account = "account";
    private const string Application = "new_tenantapplication";
    private const string Column = "new_applicationid";
    private const string Key = "new_ak_tenantapplication";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>在盤點前核身與讀已發布中繼資料，SDK 所有權與同步釋放均交由呼叫端。</summary>
    internal static ApplicationKeyInspection Inspect(IOrganizationService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest { AccessType = EndpointAccessType.Default })
            is not RetrieveCurrentOrganizationResponse { Detail: { } identity } ||
            identity.UniqueName != Organization || identity.OrganizationId != OrganizationId)
            throw new InvalidDataException("Application key inspection requires the approved test organization.");

        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = Account,
            EntityFilters = EntityFilters.All,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var entity = response?.EntityMetadata;
        if (entity?.LogicalName != Account || entity.Attributes?.Where(attribute => attribute.LogicalName == Column).ToArray()
            is not [LookupAttributeMetadata { IsValidForRead: true, Targets: [Application] }])
            throw new InvalidDataException("The published application lookup does not match its approved target.");

        // 無索引陣列代表已發布 metadata 尚無可見索引。既有同名鍵必須精確比對，不得覆蓋。
        var sameNameKeys = (entity.Keys ?? []).Where(key => key.LogicalName == Key).ToArray();
        if (sameNameKeys.Length > 1 || sameNameKeys is [var key] && (key.KeyAttributes is not [Column] || key.MetadataId is null || key.MetadataId == Guid.Empty))
            throw new InvalidDataException("The existing application lookup key has an incompatible identity.");
        var index = sameNameKeys.SingleOrDefault()?.EntityKeyIndexStatus;

        var reader = new LegacyRegistrationExporter.MetadataReader(service, 5000, 50_000, 10, ct);
        var distinct = new HashSet<Guid>();
        var empty = 0;
        var populated = 0;
        foreach (var row in reader.Read(Account, [Column]))
        {
            if (!row.Attributes.TryGetValue(Column, out var value) || value is null)
            {
                empty++;
                continue;
            }

            if (value is not EntityReference { LogicalName: Application } application || application.Id == Guid.Empty)
                throw new InvalidDataException("An account uses an invalid application lookup.");

            populated++;
            distinct.Add(application.Id);
        }

        var duplicates = populated - distinct.Count;
        var decision = duplicates > 0 ? "UseStringFallback" : index switch
        {
            null => "PlanLookupKey",
            EntityKeyIndexStatus.Active => "LookupKeyActive",
            _ => "UseStringFallback"
        };
        return new ApplicationKeyInspection(empty + populated, empty, populated, duplicates, index?.ToString() ?? "Missing", decision);
    }
}
