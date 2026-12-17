/*
檔案整體說明
目的與定位：部署工具的好牧人 2.0 導覽入口，限制於已核定的 goodshepherd20 測試複本，沿用既有組織目錄及連線。
主要功能與流程：先驗證命令列與伺服器正式識別，盤點傳統導覽。套用另取兩個協作鎖及組織鎖，依快照指紋核定，
保存原文後僅新增圖示與尾端導覽。計畫綁定通過權限檢查的主體識別，先比對版本再條件更新，讀回候選符合才定向發布，
不接受外來網址、XML 或帳密。寫入前後的比對涵蓋其他應用的地圖指紋，無法約束不遵守協作鎖的外部發行者。
遇未決結果不重送，先獨立盤點。按連線、組織鎖、協作鎖的反序確定釋放，無常駐背景資源。
使用邊界與維護：每次命令一個 SDK 租約。五分鐘時限及外部取消在操作間生效，執行中的同步呼叫仍受 SDK 逾時約束。
租約及鎖歸還後由本方法釋放取消來源與計時器，例外交由 Program 的診斷入口處理。
不讀業務列或保留跨命令狀態，只輸出受限的結構摘要；離線語法、衝突測試另搭配獨立的測試組織讀回。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>以精確測試組織、固定模式與單次連線隔離導覽操作，不接受任意方案或實體。</summary>
internal static partial class Gs2Navigation
{
    /// <summary>與正式環境拒絕清單共用的唯一命令名，不經由一般 apply 分流。</summary>
    internal const string Command = "gs2-navigation";
    private const string Org = "goodshepherd20";

    /// <summary>拒絕額外旗標及非核定的組織，寫入另要求完整 SHA-256，不能把計畫視為可執行命令。</summary>
    internal static bool Valid(string[] args) =>
        args is [Command, "inspect" or "plan" or "verify", "--org", Org] ||
        args is [Command, "apply", "--org", Org, "--sha256", { Length: 64 } hash] && hash.All(char.IsAsciiHexDigitUpper);

    /// <summary>核對精確名稱與實機識別後才交付服務；拒絕時不回顯未受信輸入，所有離開路徑先歸還租約。</summary>
    internal static int Run(string[] args, OrganizationCatalog catalog, IOrganizationConnector connector, TextWriter output, CancellationToken ct)
    {
        if (!Valid(args))
        {
            output.WriteLine("Invalid navigation command or test target.");
            return 2;
        }
        var target = ProductionGuard.Authorize(args, catalog, null, ct).Organization;
        if (target.Name != Org || target.Kind != "test") return 2;
        try
        {
            var shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
            var writing = ProductionGuard.IsWrite(args);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            ct = deadline.Token;
            ct.ThrowIfCancellationRequested();
            using var primary = writing ? Reserve(Path.Combine(shared, "locks")) : null;
            using var lane = writing ? Reserve(Path.Combine(shared, "lanes", "gs2")) : null;
            var local = Path.Combine(DeploymentCli.FindRepositoryRoot(), "artifacts", "d365", Org);
            var host = DeploymentCli.GetSharedOrganizationLockDirectory();
            Schema.SchemaDeploymentCli.EnsureNoLinks(local);
            Schema.SchemaDeploymentCli.EnsureNoLinks(host);
            using var guard = writing ? OrganizationWriteLock.Acquire(local, TimeSpan.Zero, host, ct) : null;
            ct.ThrowIfCancellationRequested();
            using var lease = connector.Connect(Org);
            var service = lease.Service;
            ct.ThrowIfCancellationRequested();
            if (service.Execute(new RetrieveCurrentOrganizationRequest()) is not RetrieveCurrentOrganizationResponse identity ||
                identity.Detail?.UniqueName != Org || identity.Detail.OrganizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"))
                throw new InvalidDataException();
            ct.ThrowIfCancellationRequested();
            Process(service, output, args, Path.Combine(shared, "evidence", "gs2", "sitemap"), ct);
            return 0;
        }
        catch (Exception failure)
        {
            DeploymentCli.WriteSupplementalFailureDiagnostics(failure, output);
            throw;
        }
    }

    private static XElement Parse(string text)
    {
        using var input = new StringReader(text);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000
        });
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static void Process(IOrganizationService service, TextWriter output, string[] args, string folder, CancellationToken ct)
    {
        var catalog = Load();
        var before = ReadMap(service, ct);
        var merged = Merge(before.Xml, catalog);
        var resume = before.Draft != before.Xml;
        if (resume && before.Draft != merged) throw new InvalidDataException();
        var access = CheckAccess(service, catalog, ct);
        CheckViews(service, catalog, ct);
        var assets = CheckImages(service, catalog, ct);
        var active = before.Xml == merged;
        if ((active || resume) && assets.Count > 0) throw new InvalidDataException();
        var plan = Hash(string.Join("|", Org, MapId, before.Version, before.DraftVersion, Hash(before.Draft), before.Apps, Hash(before.Xml), Hash(merged), Manifest, access,
            string.Join(",", assets.Keys.Order(StringComparer.Ordinal))));
        if (args[1] == "apply" && plan != args[5]) throw new InvalidDataException();
        output.WriteLine(FormattableString.Invariant($"goodshepherd20 views=94 icons=94 create={assets.Count} append={!active && !resume} resume={resume} plan={plan}"));
        if (args[1] == "verify" && !active) throw new InvalidDataException();
        if (args[1] == "inspect") return;
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        Schema.SchemaDeploymentCli.EnsureNoLinks(path);
        Directory.CreateDirectory(path);
        Save(path, "current.xml", before.Xml);
        Save(path, "plan.txt", string.Join(Environment.NewLine, plan, before.Version, before.Apps, Hash(before.Xml), Hash(merged)));
        output.WriteLine("Evidence: " + path);
        if (active)
        {
            if (Hash(before.Xml) != "059CA9E89CD1D2E74034B06DCB07107B05600610E8B22F725E29075E0931FD95" ||
                before.Apps != "E059945EEC135DFF7AF9C181833F671E5C47CFF00FF1120BC179332D3D6809B8")
                throw new InvalidDataException();
            output.WriteLine("Verified 10 areas / 34 groups / 94 routes. No writes.");
            return;
        }
        Save(path, "candidate.xml", merged);
        if (args[1] != "apply") return;
        if (Hash(before.Xml) != "D5F5D1E10766B45E8F9B637CDBEA74CA189F878B7894CC634FEDB9DDE5CB4DFD" ||
            before.Apps != "E059945EEC135DFF7AF9C181833F671E5C47CFF00FF1120BC179332D3D6809B8")
            throw new InvalidDataException();
        CreateImages(service, assets, path, ct);
        if (CheckImages(service, catalog, ct).Count != 0) throw new InvalidDataException();
        output.WriteLine("All 104 images verified. Checking map version.");
        if (CheckAccess(service, catalog, ct) != access) throw new InvalidDataException();
        CheckViews(service, catalog, ct);
        if (ReadMap(service, ct) != before) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        var update = new UpdateRequest
        {
            Target = new Entity("sitemap", MapId) { RowVersion = before.Version, ["sitemapxml"] = merged },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
        };
        // 上次已寫入而未發布時，只能以新計畫核定同一候選；不可重送 Update 或夾帶其他工作中的 XML。
        if (!resume && service.Execute(update) is not UpdateResponse) throw new InvalidDataException();
        output.WriteLine("Checking pending map.");
        var pending = ReadMap(service, ct);
        Save(path, "pending.xml", pending.Draft);
        if (pending.Draft != merged || pending.Apps != before.Apps || (pending.Xml != before.Xml && pending.Xml != merged))
            throw new InvalidDataException();
        // 定向 PublishXml 不提供版本條件。落盤期間可能已有其他編輯，發布前再檢查兩份版本和其他應用，
        // 若平台已讓相同的候選生效則略過發布，避免把下一次草稿意外帶出。
        if (pending.Xml != merged)
        {
            if (CheckAccess(service, catalog, ct) != access || ReadMap(service, ct) != pending) throw new InvalidDataException();
            Publish(service, new XElement("sitemaps", new XElement("sitemap", MapId.ToString("B"))), ct);
        }
        var final = ReadMap(service, ct);
        Save(path, "published.xml", final.Xml);
        if (final.Xml != merged || final.Draft != merged || final.Apps != before.Apps) throw new InvalidDataException();
        output.WriteLine("Published map verified. Original nodes and other app maps preserved.");
    }
}
