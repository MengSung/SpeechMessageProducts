/*
檔案整體說明
目的與定位：線B F7／F9實機入口在任何Secrets與連線之前的三資源鎖owner，不能借用線A的F5或其他工作包授權。
主要功能與流程：固定機器目錄，依D365→SQL→LINE讀取既有鎖，逐檔確認精確lane=B、指定F7或F9及round-trip時間，再移交三個唯讀handle。
使用邊界與維護：鎖不代替組織與Channel驗證；每檔最大四KiB、拒絕link與舊單鎖，不自行建立、改寫或刪除外部鎖。部分取得失敗反序清理，成功後外層全部工作排空才Dispose；無SDK、Session、快取、timer或背景工作。
失敗與驗證：所有格式拒絕使用固定錯誤，不回顯路徑或本文；合成Temp測試覆蓋錯owner、第三鎖失敗、容量與三handle排空。此檔本身不表示已有實機驗收。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>同輪三把外部資源鎖的唯讀租約，不修改鎖文字；由外層全部遠端工作排空後唯一Dispose。</summary>
internal sealed class BProductLiveLockLease : IDisposable
{
    private static readonly string[] Resources = ["d365", "sql", "line"];
    private FileStream[]? streams;

    /// <summary>只接管三個完整驗證的handle，建構前仍由取得流程唯一擁有。</summary>
    private BProductLiveLockLease(FileStream[] streams) => this.streams = streams;

    /// <summary>正式入口只選固定ProgramData目錄，不接受caller任意位置；本方法不建立缺失的鎖。</summary>
    internal static BProductLiveLockLease Acquire(string package) => AcquireFromDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage", "locks"), package);

    /// <summary>離線接縫只注入單案根目錄；拒絕link、舊單鎖及錯owner，任何部分取得失敗都反序關閉已持有handle。</summary>
    internal static BProductLiveLockLease AcquireFromDirectory(string directory, string package)
    {
        RequirePackage(package); ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        directory = Path.GetFullPath(directory); SchemaDeploymentCli.EnsureNoLinks(directory);
        string legacy = Path.Combine(directory, "test-env.lock"); SchemaDeploymentCli.EnsureNoLinks(legacy);
        if (File.Exists(legacy)) throw Rejected();
        var opened = new List<FileStream>(3);
        try
        {
            foreach (string resource in Resources) opened.Add(Open(Path.Combine(directory, "test-env-" + resource + ".lock"), package));
            return new BProductLiveLockLease(opened.ToArray());
        }
        catch (Exception primary)
        {
            try { Close(opened.ToArray()); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>本文必須完整唯一且精確屬於指定B工作包，不能以substring或最後一值覆蓋放行；沒有新增到期規則。</summary>
    internal static void RequireOwner(string text, string package)
    {
        RequirePackage(package);
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) throw Rejected();
        bool lane = false, wp = false, start = false;
        foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!lane && token == "lane=B") lane = true;
            else if (!wp && token == "wp=" + package) wp = true;
            else if (!start && token.StartsWith("start=", StringComparison.Ordinal) && DateTimeOffset.TryParseExact(token[6..], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) start = true;
            else throw Rejected();
        }
        if (!lane || !wp || !start) throw Rejected();
    }

    /// <summary>read-only且禁止其他writer／replacement；至多四KiB嚴格UTF-8，舊PS5 BOM只在文字開頭剝除一次。</summary>
    private static FileStream Open(string path, string package)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > 4096) throw Rejected();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true);
            string text = reader.ReadToEnd(); RequireOwner(text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text, package);
            return stream;
        }
        catch (Exception primary)
        {
            try { stream.Dispose(); } catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>只允許B接管的兩個工作包，不能借本helper宣稱A的F5或其他包授權。</summary>
    private static void RequirePackage(string package) { if (package is not ("F7" or "F9")) throw Rejected(); }
    /// <summary>格式錯誤不回顯路徑、鎖本文或輸入；真正I/O與decoder故障由外層共用診斷保留。</summary>
    private static InvalidDataException Rejected() => new("B product live lock preflight failed.");

    /// <summary>所有handle均嘗試反序釋放，不因某一Dispose失敗而跳過其餘；不刪除外部鎖。</summary>
    private static void Close(FileStream[] values)
    {
        List<Exception>? failures = null;
        for (int i = values.Length - 1; i >= 0; i--)
            try { values[i].Dispose(); } catch (Exception failure) { (failures ??= []).Add(failure); }
        if (failures is not null) throw new AggregateException(failures);
    }

    /// <summary>外層排空後以Interlocked唯一轉移三handle，可重複或併行關閉；後續呼叫不重新碰鎖檔。</summary>
    public void Dispose()
    {
        FileStream[]? owned = Interlocked.Exchange(ref streams, null);
        if (owned is not null) Close(owned);
    }
}
