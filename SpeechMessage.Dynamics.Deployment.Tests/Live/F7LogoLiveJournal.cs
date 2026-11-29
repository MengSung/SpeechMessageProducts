/*
檔案整體說明
目的與定位：本檔保存 F7 c123 單輪實機驗收的公開檔案與發送證據，供遇到結果不明時核對本輪資料。
主要功能與流程：寫入順序為租戶建立前、已確認租戶、圖片發布前、已確認公開圖片與帳戶 Logo 欄位、發送前、已確認發送、清理前及已確認清理。
每階段先限制記錄大小、寫入並沖刷，再更新程序內階段。發送前經外層確認可安全補償時，清冊另記清理前及驗回後。故障會保留既有內容並拒絕後續階段。
使用邊界與維護：唯一 FileStream 隨單輪同步存續，Dispose 確定關閉。清冊只含本輪正式識別、公開 PNG 雜湊、正式發送紀錄及固定階段，不包含憑證、會員或私有圖片。
*/
using System;
using System.IO;
using System.Text.Json;
using SpeechMessage.Assets;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>固定 c123 的八階段寫前及讀回清冊。清冊不是對遠端環境或資料的授權。</summary>
internal sealed class F7LogoLiveJournal : IDisposable
{
    private static readonly string[] Stages = [
        "create-started", "tenant-confirmed", "publish-started", "publish-confirmed",
        "send-started", "send-confirmed", "cleanup-started", "cleanup-confirmed"
    ];

    private readonly Guid run;
    private readonly FileStream stream;
    private int stage;
    private Guid tenant;
    private string? file;
    private string? sha;
    private Guid sent;
    private bool unusable;
    private bool compensating;

    /// <summary>借用核定外部根，建檔先於任何遠端動作。重複識別或已有檔案直接拒絕。</summary>
    internal F7LogoLiveJournal(Guid run)
    {
        if (run == Guid.Empty) throw Invalid();
        this.run = run;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SpeechMessage", "artifacts", "f7-live");
        SchemaDeploymentCli.EnsureNoLinks(root);
        Directory.CreateDirectory(root);
        SchemaDeploymentCli.EnsureNoLinks(root);
        stream = new FileStream(Path.Combine(root, run.ToString("N") + ".jsonl"), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read, 4096, FileOptions.WriteThrough);
        try { Advance(0); }
        catch (Exception primary)
        {
            try { stream.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>同一輪固定的 F5 關聯值，只由伺服器產生的回合識別衍生。</summary>
    internal string CorrelationId => "f7-live-" + run.ToString("N");

    /// <summary>F12 持久化並回讀後寫入 c123 主鍵。</summary>
    internal void BindTenant(Guid id)
    {
        RequireStage(1);
        if (id == Guid.Empty) throw Invalid();
        tenant = id;
        Advance(1);
    }

    /// <summary>遠端發布前記下經過校驗的正式路徑與公開內容 SHA-256。</summary>
    internal void BeginPublication(PublicAsset asset)
    {
        RequireStage(2);
        file = F7PublicLogoProbe.RequirePublishedPath(asset, tenant);
        sha = asset.Sha256;
        Advance(2);
    }

    /// <summary>公開 PNG 及權威帳戶以各自實機讀回成功為前提。</summary>
    internal void ConfirmPublication() => Advance(3);

    /// <summary>唯一 F5 發送入場前先持久化事件，未知結果不另生事件重送。</summary>
    internal void BeginSend() => Advance(4);

    /// <summary>HTTP 200 及正式 F5 持久化批次都成功後寫入正式紀錄 ID。</summary>
    internal void ConfirmSend(Guid id)
    {
        RequireStage(5);
        if (id == Guid.Empty || id == tenant) throw Invalid();
        sent = id;
        Advance(5);
    }

    /// <summary>最後一次確認的發送後才開始檔案、租戶及發送列的清理。</summary>
    internal void BeginCleanup() => Advance(6);

    /// <summary>只在獨立核對復原後標記清理成功。</summary>
    internal void ConfirmCleanup() => Advance(7);

    /// <summary>補償由外層確認已知結果後入場，任何遠端清理必須先持久化本次意圖。</summary>
    internal void BeginCompensation(Guid? rejectedRecord)
    {
        if (unusable || compensating || stage is < 2 or > 5 || (stage == 5) != rejectedRecord.HasValue ||
            (rejectedRecord.HasValue && rejectedRecord.Value == tenant)) throw Invalid();
        sent = rejectedRecord.GetValueOrDefault();
        Write("compensation-started");
        compensating = true;
    }

    /// <summary>只在租戶及其他已確認的資料驗回後標記補償成功。</summary>
    internal void ConfirmCompensation()
    {
        if (!compensating || unusable) throw Invalid();
        Write("compensation-confirmed");
        unusable = true;
    }

    /// <summary>只接受呼叫次序，寫入失敗後永久停止本清冊。</summary>
    private void RequireStage(int expected)
    {
        if (unusable || compensating || stage != expected) throw Invalid();
    }

    /// <summary>同步寫入小型安全資料及 CRLF，成功沖刷才前進。</summary>
    private void Advance(int expected)
    {
        RequireStage(expected);
        Write(Stages[expected]);
        stage++;
    }

    /// <summary>原地添加一筆有界、安全的清冊內容，任何寫入失敗都停止本輪。</summary>
    private void Write(string currentStage)
    {
        try
        {
            byte[] row = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1, run, organization = "goodshepherd20", tenantCode = "c123", tenant, file, sha,
                sent, correlation = CorrelationId, stage = currentStage, utc = DateTimeOffset.UtcNow
            });
            if (row.Length > 1022) throw Invalid();
            stream.Write(row);
            stream.Write("\r\n"u8);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            unusable = true;
            throw;
        }
    }

    /// <summary>清冊本身保留供人工核銷，釋放本次 FileStream。</summary>
    public void Dispose()
    {
        unusable = true;
        stream.Dispose();
    }

    /// <summary>固定輸出分類，避免把租戶或錯誤輸入帶進日誌。</summary>
    private static InvalidDataException Invalid() => new("F7 live journal state is invalid.");
}
