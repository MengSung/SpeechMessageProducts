/*
檔案整體說明

目的與定位：線 C 在 goodshepherd20 每批套用後及第一輪結案時，留存 Core／UI 未受管理方案原件
與同輪已發布結構快照，供後續離線比對。檔案是組件與結構證據，不具 SQL 備份或資料列還原能力。
主要功能與流程：先驗固定複本正式識別及版本，讀一次已發布結構，再依固定順序取得兩份 SDK ZIP。
驗根層方案名稱及未受管理旗標，保存原始 bytes，最後以第二次已發布讀取確認快照等值。
同輪三個檔案逐一雜湊後寫回執，SDK 歸還且目錄完整才發布；沒有匯入、發布或其他 SDK 寫入路由。
使用邊界與維護：只接受 goodshepherd20、固定方案名稱和 ProgramData 子目錄，參數不能改方案或輸出。
原始 ZIP 可能包含自訂元件，內容只留於既有受限證據區，診斷只列固定狀態及數字故障碼。
資源與生命週期：同一命令獨占受限 SDK 租約、暫存目錄、ZIP／XML／檔案串流；每次只持一份 ZIP，
不解壓到磁碟。檢查同步程序取消，SDK 排空且 Dispose 後才發布。失敗清掉本案固定暫存檔，無背景重試。
*/
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>只負責固定測試複本的結構證據封存。現有 UI 匯入及 UI 工作目錄不經此命令。</summary>
internal static class Gs2SolutionBackupCli
{
    /// <summary>公開唯讀命令名稱；只有固定組織與完全匹配的參數形狀才可連線。</summary>
    internal const string Command = "export-gs2-solutions";
    private const string Organization = "goodshepherd20";
    private const string Core = "SpeechMessageCore";
    private const string Ui = "SpeechMessagePlatformUi";
    private const string MetadataFile = "metadata.json";
    private const string ReceiptFile = "receipt.json";
    private const int ZipBudget = 64 * 1024 * 1024;
    private const int ManifestBudget = 1024 * 1024;
    private static readonly Guid FixedOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly TimeSpan TaipeiOffset = TimeSpan.FromHours(8);

    /// <summary>只在證據目錄發布完整新封存。連線、磁碟或前後結構不符均回非零，原例外交共用回報。</summary>
    internal static int Run(string[] args, OrganizationDefinition target, IOrganizationConnector connector,
        TextWriter output, Action<Exception> report, string? artifactRoot, CancellationToken ct)
    {
        if (args is not [Command, "--org", Organization] || target is not { Name: Organization, Kind: "test" })
        {
            output.WriteLine("GS2 solution export requires the fixed test organization and exact options.");
            return 2;
        }

        var started = DateTimeOffset.UtcNow;
        var root = Path.GetFullPath(artifactRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "evidence", "gs2", "solutions"));
        var day = Path.Combine(root, started.ToOffset(TaipeiOffset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var stem = started.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        var pending = Path.Combine(day, "." + stem + ".pending");
        var destination = Path.Combine(day, stem);
        var ownsPending = false;

        try
        {
            ct.ThrowIfCancellationRequested();
            SchemaDeploymentCli.EnsureNoLinks(pending);
            Directory.CreateDirectory(day);
            if (Directory.Exists(pending)) throw new IOException("The GS2 evidence directory must be new.");
            Directory.CreateDirectory(pending);
            ownsPending = true;
            SchemaDeploymentCli.EnsureNoLinks(pending);

            Artifact core;
            Artifact ui;
            Artifact metadata;
            string serverVersion;
            using (var lease = connector.Connect(target.Name))
            {
                ProductionGuard.VerifyServer(lease.Service, target, ct);
                var before = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
                RequireFixedSnapshot(before);
                var fingerprint = SchemaFiles.HashValue(before);
                metadata = Describe(SchemaFiles.WriteNew(pending, MetadataFile, before), ct);
                serverVersion = before.Version;
                core = Export(lease.Service, pending, Core, ct);
                ui = Export(lease.Service, pending, Ui, ct);
                var after = SchemaMetadata.Read(lease.Service, target, ct, retrieveAsIfPublished: false);
                RequireFixedSnapshot(after);
                if (SchemaFiles.HashValue(after) != fingerprint)
                    throw new InvalidDataException("Published metadata changed during the GS2 solution export.");
            }

            ct.ThrowIfCancellationRequested();
            _ = SchemaFiles.WriteNew(pending, ReceiptFile, new
            {
                FormatVersion = 1, Organization, OrganizationId = FixedOrganizationId, ServerVersion = serverVersion,
                StartedUtc = started, ReadbackCompletedUtc = DateTimeOffset.UtcNow,
                PublishedSchemaBeforeAfterEqual = true,
                Artifacts = new[] { core, ui, metadata }
            });
            ct.ThrowIfCancellationRequested();
            SchemaDeploymentCli.EnsureNoLinks(destination);
            Directory.Move(pending, destination);
            ownsPending = false;
            output.WriteLine("Core and UI unmanaged solutions and the published schema snapshot were archived.");
            output.WriteLine(Path.Combine(destination, ReceiptFile));
            return 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            output.WriteLine("GS2 solution export cancelled.");
            return 130;
        }
        catch (Exception failure)
        {
            try { report(failure); }
            catch { Console.Error.WriteLine("GS2 solution export diagnostic reporting failed."); }
            DeploymentCli.WriteSupplementalFailureDiagnostics(failure, output);
            output.WriteLine($"GS2 solution export failed ({failure.GetType().Name}).");
            return 1;
        }
        finally
        {
            if (ownsPending)
            {
                try
                {
                    SchemaDeploymentCli.EnsureNoLinks(pending);
                    File.Delete(Path.Combine(pending, Core + ".zip"));
                    File.Delete(Path.Combine(pending, Ui + ".zip"));
                    File.Delete(Path.Combine(pending, MetadataFile));
                    File.Delete(Path.Combine(pending, ReceiptFile));
                    Directory.Delete(pending);
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // 清理不同於封存發布；保留原結束碼，殘存目錄仍是 .pending 且不能被當成成功回執。
                    output.WriteLine($"GS2 solution export staging cleanup failed ({failure.GetType().Name}).");
                }
            }
        }
    }

    /// <summary>只接受固定複本與同一已發布未受管理 Core 身分。失敗不會向 SDK 要求方案內容。</summary>
    private static void RequireFixedSnapshot(SchemaSnapshot snapshot)
    {
        if (snapshot.OrganizationId != FixedOrganizationId || snapshot.Organization != Organization ||
            !Version.TryParse(snapshot.Version, out var version) || version is not { Major: 9, Minor: 1 } ||
            snapshot.Solutions is not [ { Name: Core, Managed: false } solution ] || solution.Id == Guid.Empty)
            throw new InvalidDataException("The GS2 export identity or unmanaged Core solution is not authoritative.");
    }

    /// <summary>一次保留一份 SDK 原始 ZIP。驗方案識別後以 CreateNew 和 flush 落檔，從檔案重新取得雜湊。</summary>
    private static Artifact Export(IOrganizationService service, string directory, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var response = service.Execute(new OrganizationRequest("ExportSolution")
        {
            Parameters = { ["SolutionName"] = name, ["Managed"] = false }
        });
        ct.ThrowIfCancellationRequested();
        if (!response.Results.TryGetValue("ExportSolutionFile", out var value) ||
            value is not byte[] bytes || bytes.Length is <= 0 or > ZipBudget)
            throw new InvalidDataException("The SDK solution archive is missing or exceeds its budget.");
        ValidateManifest(bytes, name);
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(directory, name + ".zip");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var offset = 0;
            while (offset < bytes.Length)
            {
                ct.ThrowIfCancellationRequested();
                var length = Math.Min(64 * 1024, bytes.Length - offset);
                stream.Write(bytes.AsSpan(offset, length));
                offset += length;
            }
            stream.Flush(flushToDisk: true);
        }
        return Describe(path, ct);
    }

    /// <summary>只讀根層 solution.xml 的有界清單。保存 ZIP 原件，沒有解壓路徑或匯入資格判定。</summary>
    private static void ValidateManifest(byte[] bytes, string name)
    {
        using var buffer = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read);
        var entries = archive.Entries.Where(entry => string.Equals(entry.FullName, "solution.xml", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries is not [var entry] || entry.FullName != "solution.xml" || entry.Length is <= 0 or > ManifestBudget ||
            archive.Entries.Count(item => item.FullName == "customizations.xml") != 1)
            throw new InvalidDataException("The GS2 solution archive must contain unique root manifests.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ManifestBudget
        });
        var document = XDocument.Load(reader, LoadOptions.None);
        var manifests = document.Root?.Elements("SolutionManifest").ToArray();
        if (document.Root?.Name != "ImportExportXml" || manifests is not [var manifest] ||
            manifest.Elements("UniqueName").ToArray() is not [var unique] || unique.Value != name ||
            manifest.Elements("Managed").ToArray() is not [var managed] || managed.Value != "0")
            throw new InvalidDataException("The GS2 solution archive name or management flag is not expected.");
    }

    /// <summary>從已完成的本輪檔案讀取大小及 SHA-256，不將 ZIP 或 metadata 內容放入回執。</summary>
    private static Artifact Describe(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sha256 = Convert.ToHexString(SHA256.HashData(stream));
        ct.ThrowIfCancellationRequested();
        return new Artifact(Path.GetFileName(path), stream.Length, sha256);
    }

    /// <summary>本輪已落檔的純值指紋，沒有連線、原始資料或其他回合的路徑。</summary>
    private sealed record Artifact(string File, long Bytes, string Sha256);
}
