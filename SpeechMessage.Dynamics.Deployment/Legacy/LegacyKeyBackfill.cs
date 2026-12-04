/*
 * 檔案整體說明
 *
 * 目的與定位：為 G2-0 已存在的舊表補齊即將建立替代鍵所需的字串欄位。
 * 主要功能與流程：僅限 goodshepherd20，先驗證 SDK 實機身分及六個已發布鍵欄，再分頁讀取六表的鍵欄與列版本。
 * 唯讀模式回傳每表計數，套用模式先完整檢查六表的候選，遇到重複值時整批維持零寫入。
 * 只在值為 null 或空字串時補入 legacy: 與正式主鍵，所有更新都以原版本送條件式單欄寫入。
 * 衝突或傳輸失敗停止後續寫入，已成功的填值保留。重跑須重讀現況，已非空的值無須再更新。
 *
 * 使用邊界與維護：部署呼叫端應驗證寫入權限，依計畫持部署鎖，
 * 並獨占 SDK 租約直到同步呼叫返回。本檔只借用連線，不跨組織或命令保存資料或狀態。
 * 盤點總量受固定上限約束，非空原值只在單表盤點時暫存，回傳不含任何列 ID 或欄位值。
 * 取消在同步呼叫前後檢查。合成測試驗證精確寫入、衝突、組織隔離及重跑，實機鍵狀態須另讀。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Legacy;

/// <summary>對一次借入的部署 SDK 連線執行六組固定鍵欄的驗證與必要回填。</summary>
internal static class LegacyKeyBackfill
{
    internal const string Organization = G2KeyColumnPhase.Organization;
    private const int PageSize = 5000;
    private const int MaximumRows = 50_000;
    private const int MaximumPages = MaximumRows / PageSize;
    private const int GeneratedKeyLength = 39;


    /// <summary>
    /// 核對伺服器組織後完整讀取六表。套用遇到任一衝突時，回傳計數且無寫入。
    /// 寫入失敗或取消時保留 SDK 原故障，由操作端重新盤點確認已成功與剩餘筆數。
    /// </summary>
    /// <param name="service">部署命令獨占的已授權 SDK 服務，由外層負責釋放。</param>
    /// <param name="apply">true 允許條件式補值，false 僅統計現況。</param>
    /// <param name="cancellationToken">操作端取消訊號，於同步 SDK 邊界檢查。</param>
    /// <returns>六表的初始筆數、空值、衝突及本次成功補值數。</returns>
    internal static IReadOnlyList<LegacyKeyBackfillCount> Run(
        IOrganizationService service, bool apply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        var identity = service.Execute(new RetrieveCurrentOrganizationRequest { AccessType = EndpointAccessType.Default })
            as RetrieveCurrentOrganizationResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (identity?.Detail is not { } organization || organization.UniqueName != Organization ||
            organization.OrganizationId == Guid.Empty)
            throw new InvalidDataException("Legacy key backfill requires the goodshepherd20 organization.");

        foreach (var target in G2KeyColumnPhase.Columns)
            VerifyPublishedColumn(service, target.Entity, target.Field, target.MaximumLength, apply, cancellationToken);

        var reader = new LegacyRegistrationExporter.MetadataReader(service, PageSize, MaximumRows, MaximumPages, cancellationToken);
        var plans = G2KeyColumnPhase.Columns.Select(target => Inspect(reader, target.Entity, target.Field, target.MaximumLength, apply, cancellationToken)).ToArray();
        if (!apply || plans.Any(plan => plan.Count.Conflicts != 0))
            return Array.AsReadOnly(plans.Select(plan => plan.Count).ToArray());

        return Array.AsReadOnly(plans.Select(plan => Fill(service, plan.Count, plan.Missing, cancellationToken)).ToArray());
    }

    /// <summary>
    /// 在讀取任何業務列前確認六個已發布鍵欄均為可讀字串及核定長度。
    /// 寫入模式還要確認伺服器支援樂觀並行，禁止降級成無條件更新。
    /// </summary>
    private static void VerifyPublishedColumn(IOrganizationService service, string table, string field, int maximumLength,
        bool apply, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = table,
            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
            RetrieveAsIfPublished = false
        }) as RetrieveEntityResponse;
        cancellationToken.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        var matching = metadata?.Attributes?.Where(attribute => attribute.LogicalName == field).ToArray();
        if (metadata?.LogicalName != table || matching is not [StringAttributeMetadata attribute] ||
            attribute.IsValidForRead != true || attribute.MaxLength != maximumLength || maximumLength < GeneratedKeyLength ||
            apply && (attribute.IsValidForUpdate != true || metadata.IsOptimisticConcurrencyEnabled != true))
            throw new InvalidDataException($"Published legacy key column {table}.{field} is missing or incompatible.");
    }

    /// <summary>
    /// 以正式列 ID 分頁，獨立統計各表空值與衝突。空白字串保留原樣。
    /// 比對時保守地忽略 ASCII 尾端空格與大小寫，正式唯一性仍由 Dataverse 索引判定。
    /// </summary>
    private static (LegacyKeyBackfillCount Count, List<(Guid Id, string Version)> Missing) Inspect(
        LegacyRegistrationExporter.MetadataReader reader, string table, string field, int maximumLength, bool apply, CancellationToken cancellationToken)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<(Guid Id, string Version)>();
        var total = 0;
        var conflicts = 0;
        foreach (var row in reader.Read(table, [field, "versionnumber"]))
        {
            total++;
            row.Attributes.TryGetValue(field, out var raw);
            switch (raw)
            {
                case null or "":
                    missing.Add((row.Id, apply ? ReadVersion(row) : string.Empty));
                    break;
                case string value when value.Length <= maximumLength:
                    if (!existing.Add(value.TrimEnd(' '))) conflicts++;
                    break;
                default:
                    throw new InvalidDataException("Legacy key column returned an invalid value.");
            }
        }

        foreach (var row in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (existing.Contains(Key(row.Id))) conflicts++;
        }

        return (new LegacyKeyBackfillCount(table, field, total, missing.Count, conflicts, 0), missing);
    }

    /// <summary>
    /// 每次只送一個帶原列版本的更新。競態、回應遺失或取消時停止，重跑會以最新讀回結果保留既有非空值。
    /// </summary>
    private static LegacyKeyBackfillCount Fill(IOrganizationService service, LegacyKeyBackfillCount count,
        List<(Guid Id, string Version)> missing, CancellationToken cancellationToken)
    {
        foreach (var row in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var patch = new Entity(count.Entity, row.Id)
            {
                RowVersion = row.Version,
                [count.Field] = Key(row.Id)
            };
            if (service.Execute(new UpdateRequest { Target = patch, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches })
                is not UpdateResponse)
                throw new InvalidDataException("Legacy key update returned an unexpected response.");
            cancellationToken.ThrowIfCancellationRequested();
        }

        return count with { FilledRows = missing.Count };
    }

    /// <summary>依正式業務列 GUID 產生 39 字元固定鍵，符合收費單訂單編號字串上限 40。</summary>
    private static string Key(Guid id) => $"legacy:{id:N}";

    /// <summary>採用伺服器 RowVersion 或正式 versionnumber，無有效正整數版本即拒絕。</summary>
    private static string ReadVersion(Entity row)
    {
        if (long.TryParse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0)
            return row.RowVersion;
        if (row.RowVersion is null && row.GetAttributeValue<long?>("versionnumber") is > 0 and var number)
            return number.ToString(CultureInfo.InvariantCulture);

        throw new InvalidDataException("A legacy row does not have a valid concurrency version.");
    }
}

/// <summary>每個核准鍵欄的純計數投影，不保留組織業務資料或 SDK 物件。</summary>
/// <param name="Entity">固定目標實體邏輯名稱。</param>
/// <param name="Field">固定目標鍵欄邏輯名稱。</param>
/// <param name="TotalRows">盤點時讀取的全部筆數。</param>
/// <param name="EmptyRows">盤點時鍵欄為 null 或空字串的筆數。</param>
/// <param name="Conflicts">重複非空值的超出筆數與候選值碰撞數之和。</param>
/// <param name="FilledRows">本次完成確認的補值數，唯讀或有衝突時為零。</param>
internal sealed record LegacyKeyBackfillCount(string Entity, string Field, int TotalRows, int EmptyRows, int Conflicts, int FilledRows);
