/*
檔案整體說明
目的與定位：C-016／C-017 首批 Channel 名額圖示的獨立套用入口，隸屬部署工具。
主要功能與流程：固定核定複本、實體與方案，持組織鎖重算只讀計畫，與操作者提供的 SHA-256 一致才受理。
寫前保存計畫與完整欄位純值，檢查待發布 UI；僅新增核定 Web 資源並按正式 ID 發布和讀回，再精確更新三個圖示屬性。
實體定向發布前後，分別核對兩來源的完整 metadata 與固定 UI 範圍。獨立讀回章節只有核對成功才保存。
使用邊界與維護：透過合作環境鎖隔離其他線，由命令持共用組織鎖和單次 SDK 租約；固定本機檔案與回執根均拒絕轉接點。
資源與取消：輸出文件及 SDK 同步完成才續做；取消或故障立即結束，依序歸還連線與鎖。失敗保留已成功伺服器操作與確定 ID，
不自動重送或清除。本檔不保存業務資料、憑證和跨次 SDK 狀態。合成測試獨立驗證前置拒絕、出錯時停止及寫入請求的精確範圍。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>獨立套用圖示批次，與一般只新增的 schema 引擎及其他組織隔離。</summary>
internal static partial class DeploymentCli
{
    internal const string ChannelSlotIconApplyCommand = "apply-gs2-channel-slot-icons";

    /// <summary>只讀固定組織與十六進位核定計畫值；關閉單一租約與鎖後才輸出結果或診斷故障。</summary>
    private static int RunChannelSlotIconApply(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string? artifactRoot, string sharedLockDirectory,
        TimeSpan? writeLockTimeout, CancellationToken ct)
    {
        if (target.Kind != "test" || target.Name != ChannelSlotIconOrganization ||
            args is not [ChannelSlotIconApplyCommand, "--org", ChannelSlotIconOrganization, "--plan-sha256", var approved] ||
            approved.Length != 64 || !approved.All(char.IsAsciiHexDigit))
        {
            output.WriteLine("Channel slot icon apply requires the approved test organization and plan SHA-256.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var root = FindRepositoryRoot();
            var expected = LoadChannelSlotIconSpecs(root, ct);
            var directory = Path.GetFullPath(Path.Combine(artifactRoot ?? Path.Combine(root, "artifacts", "d365"), target.Name));
            Schema.SchemaDeploymentCli.EnsureNoLinks(directory);
            Schema.SchemaDeploymentCli.EnsureNoLinks(sharedLockDirectory);

            string receipt;
            using (OrganizationWriteLock.Acquire(directory, writeLockTimeout ?? TimeSpan.FromMinutes(5), sharedLockDirectory, ct))
            using (var lease = connector.Connect(target.Name))
                receipt = ApplyChannelSlotIcons(lease.Service, expected, approved, directory, ct);

            output.WriteLine(receipt);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Channel slot icon apply cancelled; retained evidence must be reconciled before retry.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("Channel slot icon apply diagnostic reporting failed."); } catch { } }
            WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine($"Channel slot icon apply stopped ({exception.GetType().Name}); check retained receipts before retry.");
            return 1;
        }
    }

    /// <summary>
    /// 寫入順序固定為新增獨立資源、局部發布並讀回、只修改三個屬性、局部發布並完整讀回。
    /// 如果資源建立或發布先發生不確定失敗，無後續實體設定，原計畫及已確定 ID 留在當次回執。
    /// </summary>
    private static string ApplyChannelSlotIcons(IOrganizationService service, ChannelSlotIconSpec[] expected,
        string approved, string artifactRoot, CancellationToken ct)
    {
        var plan = CaptureChannelSlotIconPlan(service, expected, ct);
        var planText = SerializeChannelSlotIconPlan(plan);
        var actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(planText + "\r\n")));
        if (!string.Equals(actual, approved, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Channel slot icon plan does not match the current state and approved SHA-256.");

        string[] scope = [ChannelSlotIconEntity];
        var baseline = UiMetadataPublicationGuard.Check(service, scope, ct);
        CheckChannelSlotIconUi(service, scope, ct);
        if (plan.Icons.All(change => !change.CreateResource && !change.SetProperty))
            return "Channel slot icons already match; SDK writes=0.";

        var directory = CreateOperationDirectory(artifactRoot);
        WriteDocumentContent(directory, "approved-icon-plan.json", planText);
        _ = Schema.SchemaFiles.WriteNew(directory, "before-icon-apply.json", baseline.Values);
        var created = CreateChannelSlotIconResources(service, plan, expected, directory, ct);
        if (created.Length != 0)
        {
            var xml = new XElement("importexportxml",
                new XElement("webresources", created.Select(id => new XElement("webresource", id.ToString("B")))));
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new PublishXmlRequest { ParameterXml = xml.ToString(SaveOptions.DisableFormatting) }) is not PublishXmlResponse)
                throw new InvalidDataException("Channel slot icon resource publication was not acknowledged.");
            ct.ThrowIfCancellationRequested();
        }

        var resourcesReady = CaptureChannelSlotIconPlan(service, expected, ct);
        if (resourcesReady.Icons.Any(change => change.CreateResource) ||
            !resourcesReady.Icons.Where((_, index) => plan.Icons[index].CreateResource)
                .Select(change => change.ResourceId.GetValueOrDefault()).SequenceEqual(created) ||
            plan.Icons.Where(change => !change.CreateResource)
                .Any(change => resourcesReady.Icons.Single(actual => actual.Name == change.Name).ResourceId != change.ResourceId) ||
            !resourcesReady.Icons.Select(change => change.Before).SequenceEqual(plan.Icons.Select(change => change.Before)) ||
            resourcesReady.EntityId != plan.EntityId || resourcesReady.SolutionId != plan.SolutionId)
            throw new InvalidDataException("Channel slot icon resource publication was not read back in the original scope.");
        _ = Schema.SchemaFiles.WriteNew(directory, "published-icon-resources.json", resourcesReady);

        // 此處仍維持寫前完整 metadata 等值；不可讓資源建立時的其他變動流入實體的發布範圍。
        _ = UiMetadataPublicationGuard.Check(service, scope, ct, baseline);
        CheckChannelSlotIconUi(service, scope, ct);
        var values = new EntityMetadata
        {
            LogicalName = plan.Entity,
            MetadataId = plan.EntityId,
            IconVectorName = plan.Icons[0].Name,
            IconSmallName = plan.Icons[1].Name,
            IconMediumName = plan.Icons[2].Name
        };
        ct.ThrowIfCancellationRequested();
        var updateStartedUtc = DateTime.UtcNow;
        if (service.Execute(new UpdateEntityRequest { Entity = values, MergeLabels = true, SolutionUniqueName = plan.Solution })
            is not UpdateEntityResponse)
            throw new InvalidDataException("Channel slot icon metadata update was not acknowledged.");
        ct.ThrowIfCancellationRequested();

        var alreadyPublished = UiMetadataPublicationGuard.VerifyChannelSlotIcons(service, baseline, values, false, updateStartedUtc, ct);
        CheckChannelSlotIconUi(service, scope, ct);
        if (!alreadyPublished) UiPublishScope.Publish(service, scope, ct);

        UiMetadataPublicationGuard.VerifyChannelSlotIcons(service, baseline, values, true, updateStartedUtc, ct);
        CheckChannelSlotIconUi(service, scope, ct);
        var done = CaptureChannelSlotIconPlan(service, expected, ct);
        if (done.EntityId != plan.EntityId || done.SolutionId != plan.SolutionId ||
            done.Icons.Any(change => change.CreateResource || change.SetProperty) ||
            !done.Icons.Select(change => change.ResourceId).SequenceEqual(resourcesReady.Icons.Select(change => change.ResourceId)))
            throw new InvalidDataException("Channel slot icon after-state verification failed.");
        _ = Schema.SchemaFiles.WriteNew(directory, "after-icon-apply.json", done);
        return "Channel slot icons published and read back; receipt=" + Path.GetFileName(directory);
    }

    /// <summary>每個 Create 只包含白名單屬性，正式 ID 每筆同步落檔。沒有重送、更新或自動刪除路徑。</summary>
    private static Guid[] CreateChannelSlotIconResources(IOrganizationService service, ChannelSlotIconPlan plan,
        ChannelSlotIconSpec[] expected, string directory, CancellationToken ct)
    {
        var ids = new System.Collections.Generic.List<Guid>(expected.Length);
        foreach (var pair in plan.Icons.Zip(expected))
        {
            if (!pair.First.CreateResource) continue;
            ct.ThrowIfCancellationRequested();
            var data = new Entity("webresource")
            {
                ["name"] = pair.Second.Name,
                ["displayname"] = pair.Second.Name,
                ["webresourcetype"] = new OptionSetValue(pair.Second.ResourceType),
                ["content"] = Convert.ToBase64String(pair.Second.Content)
            };
            var response = service.Execute(new CreateRequest
            {
                Target = data,
                Parameters = { ["SolutionUniqueName"] = plan.Solution }
            }) as CreateResponse;
            if (response?.id is not { } id || id == Guid.Empty || ids.Contains(id))
                throw new InvalidDataException("Channel slot icon create response requires a unique formal ID.");
            ids.Add(id);
            _ = Schema.SchemaFiles.WriteNew(directory, $"created-icon-{ids.Count}.json", new { pair.Second.Name, Id = id });
            ct.ThrowIfCancellationRequested();
        }
        return ids.ToArray();
    }

    /// <summary>保護本次實體發布的表單及檢視；沒有任何 UI 元件變更受本命令授權。</summary>
    private static void CheckChannelSlotIconUi(IOrganizationService service, string[] scope, CancellationToken ct) =>
        UiPublishScope.Check(UiPublishScope.ReadPendingComponentIds(service, scope, ct), Array.Empty<Guid>());
}
