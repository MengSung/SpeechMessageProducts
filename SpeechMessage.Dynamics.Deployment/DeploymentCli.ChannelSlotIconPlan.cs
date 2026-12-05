/*
檔案整體說明
目的與定位：C-016／C-017 首批的 Channel 名額圖示唯讀計畫，屬 SpeechMessage.Dynamics.Deployment。
輸入與依賴：只接受 goodshepherd20 測試複本，從版控的固定三個原創圖檔取得長度與 SHA-256，
再由當次部署 SDK 租約查驗 SpeechMessageCore 方案、正式實體、三個圖示屬性及 Web 資源。
主要功能與流程：有界比較已／未發布的三個屬性與同名 Web 資源。只允許使用符合內容與方案歸屬的資源，
或規劃全新資源。既存圖示若不是本次目標值則停止，避免取代其他維運成果。輸出僅為計畫純值，不授權寫入。
使用邊界與維護：圖檔路徑不從操作者或 SDK 取得，拒絕轉接並於同一 FileStream 確定性釋放；SDK 每次讀取前後檢查取消，
由唯一租約在結果發布或告警前歸還。沒有跨組織資料共享、業務資料查詢、背景工作或寫入。離線測試驗證 CLI、拒絕與釋放，
不把定向圖示讀回當成整張實體可發布的證據。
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
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>固定第一批圖示計畫，與其他組織、圖檔及一般結構套用命令隔離。</summary>
internal static partial class DeploymentCli
{
    internal const string ChannelSlotIconPlanCommand = "plan-gs2-channel-slot-icons";
    internal const string ChannelSlotIconVerifyCommand = "verify-gs2-channel-slot-icons";
    private const string ChannelSlotIconOrganization = "goodshepherd20";
    private const string ChannelSlotIconEntity = "new_channelslot";
    private const string ChannelSlotIconSolution = "SpeechMessageCore";
    private const string ChannelSlotIconResourcePrefix = "new_/icons/";
    private const int ChannelSlotIconMaximumBytes = 10 * 1024;
    private static readonly JsonSerializerOptions ChannelSlotIconJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Guid ChannelSlotIconOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>驗證指令與核定組織；整份計畫建好並歸還租約前不輸出部分結果。</summary>
    private static int RunChannelSlotIconPlan(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string? artifactRoot, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != ChannelSlotIconOrganization ||
            args is not [ChannelSlotIconPlanCommand or ChannelSlotIconVerifyCommand, "--org", ChannelSlotIconOrganization])
        {
            output.WriteLine("Channel slot icon planning requires the approved test organization and read-only syntax.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var root = FindRepositoryRoot();
            var expected = LoadChannelSlotIconSpecs(root, ct);
            string result;
            using (var lease = connector.Connect(target.Name))
            {
                var plan = CaptureChannelSlotIconPlan(lease.Service, expected, ct);
                result = args[0] == ChannelSlotIconVerifyCommand
                    ? VerifyCurrentChannelSlotIcons(lease.Service, plan, root, artifactRoot, ct)
                    : SerializeChannelSlotIconPlan(plan);
            }
            ct.ThrowIfCancellationRequested();
            output.WriteLine(result);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Channel slot icon planning cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("Channel slot icon planning diagnostic reporting failed."); } catch { } }
            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine($"Channel slot icon planning failed ({exception.GetType().Name}).");
            return 1;
        }
    }

    /// <summary>獨立只讀驗證三個發布圖示及完整已／未發布結構相等。只寫本機證據，供比對原寫前基準。</summary>
    private static string VerifyCurrentChannelSlotIcons(IOrganizationService service, ChannelSlotIconPlan plan, string root,
        string? artifactRoot, CancellationToken ct)
    {
        if (plan.Icons.Any(change => change.CreateResource || change.SetProperty))
            throw new InvalidDataException("Published channel slot icons do not fully match the approved assets.");
        string[] scope = [ChannelSlotIconEntity];
        var fullMetadata = UiMetadataPublicationGuard.Check(service, scope, ct);
        CheckChannelSlotIconUi(service, scope, ct);
        var directory = Path.GetFullPath(Path.Combine(artifactRoot ?? Path.Combine(root, "artifacts", "d365"), plan.Organization));
        Schema.SchemaDeploymentCli.EnsureNoLinks(directory);
        var operationRoot = CreateOperationDirectory(directory);
        _ = Schema.SchemaFiles.WriteNew(operationRoot, "verified-icon-plan.json", plan);
        _ = Schema.SchemaFiles.WriteNew(operationRoot, "verified-icon-metadata.json", fullMetadata.Values);
        return "Channel slot icons independently verified; receipt=" + Path.GetFileName(operationRoot);
    }

    /// <summary>三個核定檔名、類型及屬性共用於 plan 與 apply，避免執行端重新選擇來源。</summary>
    private static ChannelSlotIconSpec[] LoadChannelSlotIconSpecs(string root, CancellationToken ct) =>
    [
        ReadChannelSlotIcon(root, nameof(EntityMetadata.IconVectorName), "new_channelslot.svg", 11, ct),
        ReadChannelSlotIcon(root, nameof(EntityMetadata.IconSmallName), "new_channelslot_16.png", 5, ct),
        ReadChannelSlotIcon(root, nameof(EntityMetadata.IconMediumName), "new_channelslot_32.png", 5, ct)
    ];

    /// <summary>固定 camelCase 欄名及順序，保持 C-016 第一份只讀計畫的位元組契約。</summary>
    private static string SerializeChannelSlotIconPlan(ChannelSlotIconPlan plan) =>
        JsonSerializer.Serialize(plan, ChannelSlotIconJson);

    /// <summary>使用固定檔案路徑、同一 handle 與十 KiB 上限；圖檔 bytes 只活在本次命令。</summary>
    private static ChannelSlotIconSpec ReadChannelSlotIcon(string root, string property, string fileName, int resourceType, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(root, "d365", "webresources", "new_", "icons", fileName);
        Schema.SchemaDeploymentCli.EnsureNoLinks(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = file.Length;
        if (length is <= 0 or > ChannelSlotIconMaximumBytes)
            throw new InvalidDataException("Channel slot icon input length is invalid.");
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1)
            throw new InvalidDataException("Channel slot icon input changed while being read.");
        ct.ThrowIfCancellationRequested();
        return new ChannelSlotIconSpec(property, ChannelSlotIconResourcePrefix + fileName, resourceType, bytes,
            Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>同一 SDK 先核身，再查方案、正式實體與固定圖檔名稱，全部符合才產生唯讀計畫。</summary>
    private static ChannelSlotIconPlan CaptureChannelSlotIconPlan(IOrganizationService service, ChannelSlotIconSpec[] expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var identity = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
        ct.ThrowIfCancellationRequested();
        if (identity?.Detail?.UniqueName != ChannelSlotIconOrganization ||
            identity.Detail.OrganizationId != ChannelSlotIconOrganizationId)
            throw new InvalidDataException("Channel slot icon planning requires the approved organization identity.");

        var solutionQuery = new QueryExpression("solution")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("uniquename", "ismanaged"),
            Criteria = { Conditions = { new ConditionExpression("uniquename", ConditionOperator.Equal, ChannelSlotIconSolution) } }
        };
        var solution = ReadUniqueChannelSlotIconRow(service, solutionQuery, false, ct);
        if (solution?.GetAttributeValue<string>("uniquename") != ChannelSlotIconSolution ||
            solution.GetAttributeValue<bool?>("ismanaged") is not false)
            throw new InvalidDataException("Channel slot icon solution must exist and be unmanaged.");

        var published = ReadChannelSlotIconMetadata(service, false, ct);
        var pending = ReadChannelSlotIconMetadata(service, true, ct);
        if (published != pending)
            throw new InvalidDataException("Channel slot icon metadata already has an unpublished difference.");
        RequireChannelSlotIconComponent(service, solution.Id, published.Id, 1, ct);

        string?[] before = [published.Vector, published.Small, published.Medium];
        var icons = expected.Select((icon, index) => PlanChannelSlotIcon(service, solution.Id, icon, before[index], ct)).ToArray();
        return new ChannelSlotIconPlan(ChannelSlotIconOrganization, ChannelSlotIconOrganizationId, ChannelSlotIconEntity,
            published.Id, ChannelSlotIconSolution, solution.Id, icons);
    }

    /// <summary>限制為固定實體，讀回僅保留正式主鍵及三個屬性的純值。</summary>
    private static ChannelSlotIconMetadata ReadChannelSlotIconMetadata(IOrganizationService service, bool unpublished, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new RetrieveEntityRequest
        {
            LogicalName = ChannelSlotIconEntity,
            EntityFilters = EntityFilters.Entity,
            RetrieveAsIfPublished = unpublished
        }) as RetrieveEntityResponse;
        ct.ThrowIfCancellationRequested();
        var metadata = response?.EntityMetadata;
        if (metadata?.LogicalName != ChannelSlotIconEntity || metadata.MetadataId is not { } id || id == Guid.Empty || metadata.IsManaged == true)
            throw new InvalidDataException("Channel slot icon entity identity or ownership is invalid.");
        return new ChannelSlotIconMetadata(id, metadata.IconVectorName, metadata.IconSmallName, metadata.IconMediumName);
    }

    /// <summary>同名資源只能精確相符並已在同一方案；現有不同圖示或未發布差異會阻擋計畫。</summary>
    private static ChannelSlotIconChange PlanChannelSlotIcon(IOrganizationService service, Guid solutionId, ChannelSlotIconSpec icon, string? current, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(current) && current != icon.Name)
            throw new InvalidDataException("Channel slot icon metadata refers to a different resource.");

        var query = new QueryExpression("webresource")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("name", "webresourcetype", "content"),
            Criteria = { Conditions = { new ConditionExpression("name", ConditionOperator.Equal, icon.Name) } }
        };
        var published = ReadChannelSlotIconResource(service, query, icon, false, ct);
        var unpublished = ReadChannelSlotIconResource(service, query, icon, true, ct);
        if (published != unpublished)
            throw new InvalidDataException("Channel slot icon web resource already has an unpublished difference.");
        if (published is { } id)
            RequireChannelSlotIconComponent(service, solutionId, id, 61, ct);
        else if (!string.IsNullOrEmpty(current))
            throw new InvalidDataException("Channel slot icon metadata points to a missing resource.");

        return new ChannelSlotIconChange(icon.Property, icon.Name, icon.ResourceType, icon.Content.Length, icon.Sha256,
            current, published, published is null, current != icon.Name);
    }

    /// <summary>僅驗固定名稱、型別與完整內容雜湊，拒絕大小寫碰撞與超出圖檔預算的回應。</summary>
    private static Guid? ReadChannelSlotIconResource(IOrganizationService service, QueryExpression query, ChannelSlotIconSpec icon,
        bool unpublished, CancellationToken ct)
    {
        var row = ReadUniqueChannelSlotIconRow(service, query, unpublished, ct);
        if (row is null) return null;
        if (row.GetAttributeValue<string>("name") != icon.Name ||
            row.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value != icon.ResourceType ||
            row.GetAttributeValue<string>("content") is not { } content || content.Length > (ChannelSlotIconMaximumBytes + 2) / 3 * 4)
            throw new InvalidDataException("An incompatible resource occupies the channel slot icon name.");
        var bytes = Convert.FromBase64String(content);
        if (bytes.Length != icon.Content.Length || Convert.ToHexString(SHA256.HashData(bytes)) != icon.Sha256)
            throw new InvalidDataException("The channel slot icon web resource differs from the approved image.");
        ct.ThrowIfCancellationRequested();
        return row.Id;
    }

    /// <summary>依方案、正式物件與元件類型核對唯一歸屬；同名資源位於別的方案不能沿用。</summary>
    private static void RequireChannelSlotIconComponent(IOrganizationService service, Guid solutionId, Guid componentId, int type, CancellationToken ct)
    {
        var query = new QueryExpression("solutioncomponent")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("solutioncomponentid"),
            Criteria =
            {
                Conditions =
                {
                    new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId),
                    new ConditionExpression("objectid", ConditionOperator.Equal, componentId),
                    new ConditionExpression("componenttype", ConditionOperator.Equal, type)
                }
            }
        };
        if (ReadUniqueChannelSlotIconRow(service, query, false, ct) is null)
            throw new InvalidDataException("The channel slot icon target is not included in the approved solution.");
    }

    /// <summary>固定最多兩列的 SDK 查詢，空結果可表示尚未建立；不容許截斷、重複或查錯資料表。</summary>
    private static Entity? ReadUniqueChannelSlotIconRow(IOrganizationService service, QueryExpression query, bool unpublished, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var source = unpublished
            ? (service.Execute(new RetrieveUnpublishedMultipleRequest { Query = query }) as RetrieveUnpublishedMultipleResponse)?.EntityCollection
            : service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (source is null || source.MoreRecords || source.Entities.Count > 1 ||
            source.Entities.Any(row => row.Id == Guid.Empty || row.LogicalName != query.EntityName))
            throw new InvalidDataException("Channel slot icon planning encountered an incomplete or nonunique lookup.");
        return source.Entities.SingleOrDefault();
    }

    /// <summary>此批固定圖檔與屬性的純值描述，不持有檔案或 SDK 資源。</summary>
    private sealed record ChannelSlotIconSpec(string Property, string Name, int ResourceType, byte[] Content, string Sha256);

    /// <summary>當次已驗證的命令純值，不持有 SDK、圖檔 bytes 或其他操作資源。</summary>
    private sealed record ChannelSlotIconPlan(string Organization, Guid OrganizationId, string Entity, Guid EntityId,
        string Solution, Guid SolutionId, ChannelSlotIconChange[] Icons);

    /// <summary>單一圖示的預期名稱、來源摘要和寫前讀回，屬性名不可由命令參數覆寫。</summary>
    private sealed record ChannelSlotIconChange(string Property, string Name, int Type, int Size, string Sha256,
        string? Before, Guid? ResourceId, bool CreateResource, bool SetProperty);

    /// <summary>僅比較目標圖示屬性，正式實體身分同樣不得在兩份讀回中改變。</summary>
    private sealed record ChannelSlotIconMetadata(Guid Id, string? Vector, string? Small, string? Medium);
}
