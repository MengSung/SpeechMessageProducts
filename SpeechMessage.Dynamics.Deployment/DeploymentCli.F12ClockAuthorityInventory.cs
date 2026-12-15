/*
檔案整體說明

目的與定位：提供 F12 父 Action 首次註冊前的固定 goodshepherd20 時鐘錨點唯讀盤點，補充已發布 schema 與主機檔案搜尋，讓部署者能直接核對錨點列的正式識別、作者、更新者、版本及有效期間。
主要流程：命令先拒絕非測試 goodshepherd20、額外旗標與非受限證據路徑，再借用單一 SDK 租約核實複本與執行者，以唯一名稱 D365APP01 查詢最多兩列。零列會明確輸出不存在，唯一且欄型完整的列輸出帳本欄位與建立／更新者 systemuserid，重複列或不完整回應拒絕發布；證據以新檔原子語意保存並只將路徑與 SHA-256 寫至一般摘要。
使用邊界與維護：本命令只讀，不建立、更新、刪除或延長錨點。createdby、modifiedby、modifiedonbehalfby 只辨識資料列的 Dataverse 身分，不能證明該身分是獨立維運服務，也不能證明外部時鐘同步、高水位 writer 或本輪新鮮度。輸出不含密碼、token、顯示名稱或任意 SDK fault 本文，且限定 ACL 封閉的協作證據目錄。
生命週期及失敗處理：每次命令只借用一個 OrganizationLease，讀取及序列化集合有固定上限，完成或失敗均立即 Dispose；不建立快取、重試、背景工作或靜態可變狀態。錯複本、錯 caller、欄位型別不符、重複資料、續頁或 SDK fault 均不輸出部分回執，真實例外由共用診斷入口接收。
驗證方式：合成 SDK 測試驗證查詢只指向固定實體與名稱、欄位及稽核作者讀回、零列與重複列處理、錯組織拒絕、SDK 寫入零次及完整故障下不產生部分結果。離線測試不代表 goodshepherd20 已有錨點列或獨立 writer 已核實。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment;

internal static partial class DeploymentCli
{
    internal const string F12ClockAuthorityInventoryCommand = "inspect-f12-clock-authority";
    private static readonly Guid F12ClockAuthorityInventoryOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string F12ClockAuthorityInventoryNode = "D365APP01";
    private const int F12ClockAuthorityInventoryMaximumRows = 2;
    private static readonly string[] F12ClockAuthorityInventoryColumns =
    [
        "createdby", "createdon", "modifiedby", "modifiedon", "modifiedonbehalfby", "new_anchorticks",
        "new_anchorutc", "new_bootidentity", "new_epoch", "new_highwaterutc", "new_host", "new_maxwallskewms",
        "new_name", "new_tickfrequency", "new_validthroughutc", "versionnumber"
    ];

    /// <summary>固定命令於租約釋放後寫入唯一受限新檔，摘要不輸出錨點列或人員識別。</summary>
    private static int RunF12ClockAuthorityInventory(string[] args, OrganizationDefinition target,
        IOrganizationConnector connector, TextWriter output, Action<Exception> report, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != "goodshepherd20" ||
            args.Length != 5 || args[0] != F12ClockAuthorityInventoryCommand ||
            args[1] != "--org" || args[2] != "goodshepherd20" ||
            args[3] != "--output" || !TryValidateEvidencePath(args[4], out var outputPath) ||
            !Path.GetFileName(outputPath).StartsWith("clock-authority-", StringComparison.Ordinal))
        {
            output.WriteLine("F12 clock authority inventory requires goodshepherd20 and a protected evidence path.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            string inventory;
            using (var lease = connector.Connect(target.Name))
                inventory = ReadF12ClockAuthorityInventory(lease.Service, ct);
            ct.ThrowIfCancellationRequested();

            var bytes = new System.Text.UTF8Encoding(false).GetBytes(inventory + Environment.NewLine);
            using (var stream = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            using var document = JsonDocument.Parse(inventory);
            output.WriteLine(JsonSerializer.Serialize(new
            {
                organization = "goodshepherd20",
                exists = document.RootElement.GetProperty("exists").GetBoolean(),
                path = outputPath,
                sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                authorityConclusion = "ReadbackOnly_IndependentWriterNotVerified"
            }));
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("F12 clock authority inventory cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            if (exception is System.ServiceModel.FaultException<OrganizationServiceFault> fault)
                SaveProtectedFault(outputPath, fault);
            try { report(exception); }
            catch { try { Console.Error.WriteLine("F12 clock authority diagnostic reporting failed."); } catch { } }
            output.WriteLine($"F12 clock authority inventory failed ({exception.GetType().Name}).");
            return 1;
        }
    }

    /// <summary>核實固定複本、呼叫者及唯一已提交錨點列，拒絕不完整欄位或任一續頁。</summary>
    /// <param name="service">本次命令擁有的固定組織 SDK 服務。</param>
    /// <param name="ct">呼叫端取消訊號。</param>
    /// <returns>完整 JSON 回執；零列仍是有效且明確的唯讀觀察。</returns>
    internal static string ReadF12ClockAuthorityInventory(IOrganizationService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(service);
        ct.ThrowIfCancellationRequested();
        if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse
            { Detail: { } detail } || detail.UniqueName != "goodshepherd20" ||
            detail.OrganizationId != F12ClockAuthorityInventoryOrganizationId)
            throw new InvalidDataException("F12 clock authority organization identity was invalid.");

        ct.ThrowIfCancellationRequested();
        if (service.Execute(new WhoAmIRequest()) is not WhoAmIResponse caller ||
            caller.OrganizationId != F12ClockAuthorityInventoryOrganizationId || caller.UserId == Guid.Empty)
            throw new InvalidDataException("F12 clock authority caller identity was incomplete.");

        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression("new_f12clockauthority")
        {
            TopCount = F12ClockAuthorityInventoryMaximumRows,
            ColumnSet = new ColumnSet(F12ClockAuthorityInventoryColumns)
        };
        query.Criteria.AddCondition("new_name", ConditionOperator.Equal, F12ClockAuthorityInventoryNode);
        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is null || result.MoreRecords || result.Entities.Count > F12ClockAuthorityInventoryMaximumRows ||
            result.Entities.Any(row => row is null || row.LogicalName != "new_f12clockauthority" || row.Id == Guid.Empty) ||
            result.Entities.Select(row => row.Id).Distinct().Count() != result.Entities.Count || result.Entities.Count > 1)
            throw new InvalidDataException("F12 clock authority readback was duplicated or incomplete.");

        var observedUtc = DateTimeOffset.UtcNow;
        if (result.Entities.Count == 0)
            return JsonSerializer.Serialize(new
            {
                organization = "goodshepherd20",
                organizationId = F12ClockAuthorityInventoryOrganizationId,
                collectorUserId = caller.UserId,
                observedUtc,
                exists = false,
                rows = Array.Empty<object>(),
                authorityConclusion = "ReadbackOnly_IndependentWriterNotVerified"
            }, JsonOptions);

        var row = result.Entities[0];
        var createdBy = ReadF12AuthorityUser(row, "createdby", required: true);
        var modifiedBy = ReadF12AuthorityUser(row, "modifiedby", required: true);
        var modifiedOnBehalfBy = ReadF12AuthorityUser(row, "modifiedonbehalfby", required: false);
        var name = ReadF12AuthorityValue<string>(row, "new_name");
        var host = ReadF12AuthorityValue<string>(row, "new_host");
        var boot = ReadF12AuthorityValue<string>(row, "new_bootidentity");
        var epoch = ReadF12AuthorityValue<int>(row, "new_epoch");
        var anchorUtc = ReadF12AuthorityValue<DateTime>(row, "new_anchorutc");
        var anchorTicks = ReadF12AuthorityCounter(row, "new_anchorticks");
        var frequency = ReadF12AuthorityCounter(row, "new_tickfrequency");
        var highWaterUtc = ReadF12AuthorityValue<DateTime>(row, "new_highwaterutc");
        var validThroughUtc = ReadF12AuthorityValue<DateTime>(row, "new_validthroughutc");
        var maximumSkewMs = ReadF12AuthorityValue<int>(row, "new_maxwallskewms");
        var createdOn = ReadF12AuthorityValue<DateTime>(row, "createdon");
        var modifiedOn = ReadF12AuthorityValue<DateTime>(row, "modifiedon");
        var version = ReadF12AuthorityValue<long>(row, "versionnumber");
        if (name != F12ClockAuthorityInventoryNode || host != F12ClockAuthorityInventoryNode ||
            !Guid.TryParseExact(boot, "D", out var bootId) || bootId == Guid.Empty || bootId.ToString("D") != boot ||
            epoch <= 0 || anchorTicks < 0 || frequency <= 0 || maximumSkewMs <= 0 || version <= 0 ||
            anchorUtc.Kind != DateTimeKind.Utc || highWaterUtc.Kind != DateTimeKind.Utc ||
            validThroughUtc.Kind != DateTimeKind.Utc ||
            highWaterUtc < anchorUtc || highWaterUtc >= validThroughUtc)
            throw new InvalidDataException("F12 clock authority row contained invalid or noncanonical values.");

        return JsonSerializer.Serialize(new
        {
            organization = "goodshepherd20",
            organizationId = F12ClockAuthorityInventoryOrganizationId,
            collectorUserId = caller.UserId,
            observedUtc,
            exists = true,
            rows = new[]
            {
                new
                {
                    rowId = row.Id,
                    name,
                    host,
                    bootIdentity = boot,
                    epoch,
                    anchorUtc,
                    anchorTicks,
                    tickFrequency = frequency,
                    committedHighWaterUtc = highWaterUtc,
                    validThroughUtc,
                    maximumWallSkewMs = maximumSkewMs,
                    createdOn,
                    createdOnKind = createdOn.Kind.ToString(),
                    createdBy,
                    modifiedOn,
                    modifiedOnKind = modifiedOn.Kind.ToString(),
                    modifiedBy,
                    modifiedOnBehalfBy,
                    versionNumber = version
                }
            },
            authorityConclusion = "ReadbackOnly_IndependentWriterNotVerified"
        }, JsonOptions);
    }

    /// <summary>讀取必備的 Dataverse 使用者參照；選擇性代辦欄只接受缺省或有效 systemuser。</summary>
    private static Guid? ReadF12AuthorityUser(Entity row, string column, bool required)
    {
        if (!row.Attributes.TryGetValue(column, out var value) || value is null)
            return required ? throw new InvalidDataException("F12 clock authority user identity was missing.") : null;
        if (value is not EntityReference { LogicalName: "systemuser", Id: var id } || id == Guid.Empty)
            throw new InvalidDataException("F12 clock authority user identity was invalid.");
        return id;
    }

    /// <summary>欄位缺失或SDK型別漂移時不以預設值補齊。</summary>
    private static T ReadF12AuthorityValue<T>(Entity row, string name) =>
        row.Attributes.TryGetValue(name, out var value) && value is T typed
            ? typed
            : throw new InvalidDataException("F12 clock authority field was missing or had an invalid type.");

    /// <summary>計數欄以規範十進位字串讀回，拒絕空白、正負號與溢位。</summary>
    private static long ReadF12AuthorityCounter(Entity row, string name)
    {
        var text = ReadF12AuthorityValue<string>(row, name);
        return long.TryParse(text, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var value) &&
            value.ToString(System.Globalization.CultureInfo.InvariantCulture) == text
            ? value
            : throw new InvalidDataException("F12 clock authority counter was not canonical.");
    }
}
