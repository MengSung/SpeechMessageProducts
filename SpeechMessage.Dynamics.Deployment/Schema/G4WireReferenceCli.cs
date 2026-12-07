/*
檔案整體說明
目的與定位：供線 C 唯讀取得 G4 平台層需要的六個既有結構參照及可重驗的 SHA-256 收據。
主要功能與流程：只接受固定 goodshepherd20 測試組織與命令形狀，先以共同守門驗伺服器，
再核對固定組織 ID 和 9.1 版本。以同一租約逐表比對已發布與工作來源，保留欄位、選項及關聯純值。
使用邊界與維護：SDK 租約由當次命令持有，同步讀取排空並完成 Dispose 後才保存原始純值及證據收據。
資源只存活於單次呼叫，不查業務列、不保存憑證。來源異動、取消或原件雜湊錯誤皆停止，不發布成功收據。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>固定測試組織的 G4 唯讀參照匯出，沿用既有雙來源完整純值投影。</summary>
internal static class G4WireReferenceCli
{
    /// <summary>只許以指定組織執行的唯讀命令；其他選項一律由本入口拒絕。</summary>
    internal const string Command = "export-g4-wire-references";

    private const string OrganizationName = "goodshepherd20";
    private const string EvidenceFile = "g4-wire-references.json";
    private const string ReceiptFile = "g4-wire-references.sha256.json";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly IReadOnlyList<string> ReferenceEntities = Array.AsReadOnly<string>(
        ["new_channelslot", "new_importjob", "new_linechannel", "new_menuset", "new_slotrequest", "new_verse"]);

    /// <summary>
    /// 先驗參數及目的地，再讀已核定的正式組織和固定參照。兩來源等值且租約成功歸還才寫原件。
    /// 原件經 SHA-256 重新讀回才發布收據；失敗只回安全診斷，原例外交由既有通知管道。
    /// </summary>
    internal static int Run(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string? artifactRoot, CancellationToken ct)
    {
        if (args is not [Command, "--org", OrganizationName] || target is not { Name: OrganizationName, Kind: "test" })
        {
            output.WriteLine("G4 wire reference arguments are invalid or not allowlisted.");
            return 2;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var artifacts = Path.GetFullPath(artifactRoot ?? Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts", "d365"));
            var destination = Path.Combine(artifacts, OrganizationName);
            SchemaDeploymentCli.EnsureNoLinks(destination);
            var (snapshot, serverVersion) = Capture(target, connector, ct);
            var values = new SortedDictionary<string, UiMetadataPublicationGuard.Scalar>(StringComparer.Ordinal);
            foreach (var pair in snapshot.Values)
            {
                ct.ThrowIfCancellationRequested();
                values.Add(pair.Key, pair.Value);
            }

            var evidence = new
            {
                FormatVersion = 1, Organization = OrganizationName, OrganizationId, ServerVersion = serverVersion,
                Entities = ReferenceEntities, ObservedUtc = DateTimeOffset.UtcNow, PublishedAndUnpublishedEquivalent = true,
                snapshot.CapturedBytes, Values = values
            };
            var sha256 = G3SamplingExecution.EvidenceHash(evidence);
            ct.ThrowIfCancellationRequested();
            SchemaDeploymentCli.EnsureNoLinks(destination);
            var operationRoot = DeploymentCli.CreateOperationDirectory(destination);
            SchemaDeploymentCli.EnsureNoLinks(operationRoot);
            var evidencePath = SchemaFiles.WriteNew(operationRoot, EvidenceFile, evidence);
            UiMetadataBaselineFile.VerifySha256(evidencePath, sha256, ct);
            ct.ThrowIfCancellationRequested();
            var receipt = SchemaFiles.WriteNew(operationRoot, ReceiptFile, new
            {
                evidence.Organization, evidence.OrganizationId, evidence.ServerVersion, evidence.ObservedUtc,
                evidence.Entities, EvidenceFile, BaselineSha256 = sha256, NodeCount = values.Count
            });
            output.WriteLine("G4 wire references captured from equal published and working metadata.");
            output.WriteLine(receipt);
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("Schema command cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            try { report(exception); }
            catch { try { Console.Error.WriteLine("Schema diagnostic reporting failed."); } catch { } }
            DeploymentCli.WriteSupplementalFailureDiagnostics(exception, output);
            output.WriteLine("Schema command failed (" + exception.GetType().Name + "). Sensitive details are not shown.");
            return 1;
        }
    }

    /// <summary>
    /// 同一唯讀租約上先執行共同伺服器護欄，再讀固定參照組織 ID 與版本。
    /// 成功只回脫離 SDK 的純值和版本，取消或身分錯誤不得讀取實體。
    /// </summary>
    private static (UiMetadataPublicationGuard.Snapshot Wire, string ServerVersion) Capture(OrganizationDefinition target,
        IOrganizationConnector connector, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var lease = connector.Connect(target.Name);
        ProductionGuard.VerifyServer(lease.Service, target, ct);
        ct.ThrowIfCancellationRequested();
        var identity = lease.Service.Execute(new RetrieveCurrentOrganizationRequest());
        ct.ThrowIfCancellationRequested();
        if (identity is not RetrieveCurrentOrganizationResponse { Detail: { } detail } ||
            detail.OrganizationId != OrganizationId || detail.UniqueName != OrganizationName ||
            !Version.TryParse(detail.OrganizationVersion, out var version) || version is not { Major: 9, Minor: 1 })
            throw new InvalidDataException("G4 wire references require the approved D365 9.1 test organization.");

        return (UiMetadataPublicationGuard.Check(lease.Service, ReferenceEntities, ct), detail.OrganizationVersion);
    }
}
