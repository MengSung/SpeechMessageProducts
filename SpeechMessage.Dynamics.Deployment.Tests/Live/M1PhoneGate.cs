/*
檔案整體說明
目的與定位：M1 手機窗口的本機唯讀入場，落實 02 §8 的前置條件。
主要功能與流程：在固定 ProgramData 驗線 B 獨立完成狀態，或在提前模式驗同輪維護承諾與時窗；外層原雜湊兩種模式都必須相符。另核對原成功且基線已還原的機器回合。入口不發 QR、不改線 B 狀態。
使用邊界與維護：不追蹤連結、不讀秘密。每次有界讀取後即關閉，允許線 B 原子撤回；逾時、變動及讀取錯誤均拒絕。程序內監看者只取消手機階段，不替代原鎖、組織核身或獨立清理預算。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>手機前置只信已確認的機器回合，以及固定來源的線 B 完成狀態或本輪維護承諾。</summary>
internal static class M1PhoneGate
{
    /// <summary>手機回復與成功證據必須完全吻合原 scope，不接受未知或缺失欄位。</summary>
    private static readonly JsonSerializerOptions StrictReceipt = new(SchemaFiles.Json)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>在手機寫入前核對 1.3 相依、原始機器回復及外層快照；兩種入場模式不互相後備。</summary>
    internal static FreezeApproval RequireReady(string repository, Guid machineRun, Guid run, string? expectedSha, bool laneBCompleted)
    {
        M1MachineGate.RequireDependencies(repository);
        if (machineRun == Guid.Empty || run == Guid.Empty || run == machineRun ||
            expectedSha is not { Length: 64 }) throw Rejected();
        var application = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SpeechMessage");
        var history = Path.Combine(application, "evidence", "m1-machine-runs");
        M1MachineGate.RequireNoOutstandingMachineRuns(history);
        M1MachineRun.RequireClosedMachineRun(Path.Combine(history, machineRun.ToString("N")), machineRun);
        FreezeApproval approval;
        if (laneBCompleted)
            approval = ReadCompletedLane(Path.Combine(application, "lanes", "lane-B.md"), run);
        else
        {
            var freezeRoot = Path.Combine(application, "evidence", "m1-phone-freezes");
            M1PhonePrivateDirectory.RequireCurrentOwner(freezeRoot);
            approval = ReadFreeze(Path.Combine(freezeRoot, $"m1-phone-freeze-{run:N}.txt"),
                run, TimeProvider.System.GetUtcNow(), TimeSpan.FromMinutes(40));
        }
        if (!string.Equals(approval.Sha, expectedSha, StringComparison.Ordinal)) throw Rejected();
        return approval;
    }

    /// <summary>原 §8 已完成路徑只借用本機線 B 自己的八欄狀態快照；不能以其他文字、承諾或記憶體值補缺。</summary>
    internal static FreezeApproval ReadCompletedLane(string path, Guid run)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (run == Guid.Empty || stream.Length is <= 0 or > 4096) throw Rejected();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Rejected();
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
        else if (text.EndsWith('\n')) text = text[..^1];
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        ReadOnlySpan<string> fields = ["更新：", "工作包：", "本包起點：", "步驟：", "預計修改的既有檔案：", "狀態：", "最後合併：", "下一步："];
        if (lines.Length != fields.Length || lines[5] != "狀態：完成") throw Rejected();
        for (var i = 0; i < fields.Length; i++)
        {
            if (lines[i].Length <= fields[i].Length || !lines[i].StartsWith(fields[i], StringComparison.Ordinal) ||
                lines[i].Contains('\r', StringComparison.Ordinal)) throw Rejected();
        }
        return new(path, run, Convert.ToHexString(SHA256.HashData(bytes)), DateTimeOffset.MaxValue, IsCompletedLane: true);
    }

    /// <summary>固定小檔只借用一次讀取；同輪原字元雜湊與外層程序傳入證據一致才允許開始。</summary>
    private static FreezeApproval ReadFreeze(string path, Guid run, DateTimeOffset now, TimeSpan minimum)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length is <= 0 or > 192) throw Rejected();
        Span<byte> bytes = stackalloc byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw Rejected();
        var until = RequireFreeze(new UTF8Encoding(false, true).GetString(bytes), run, now, minimum);
        return new(path, run, Convert.ToHexString(SHA256.HashData(bytes)), until);
    }

    /// <summary>只接受單筆 v1 紀錄、同輪及標準 UTC；過期、未生效與不足保留時間都拒絕。</summary>
    internal static DateTimeOffset RequireFreeze(string text, Guid run, DateTimeOffset now, TimeSpan minimum)
    {
        if (text is not { Length: > 0 and <= 192 } || run == Guid.Empty || minimum < TimeSpan.Zero) throw Rejected();
        if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text[..^2];
        else if (text.EndsWith('\n')) text = text[..^1];
        var fields = text.Split('|');
        if (fields.Length != 7 || fields[0] != "m1-phone-freeze-v1" || fields[1] != "B" ||
            fields[2] != run.ToString("N") || fields[5] != "no-deploy" || fields[6] != "no-restart" ||
            !Time(fields[3], out var from) || !Time(fields[4], out var until) ||
            from > now || until <= now || until - from > TimeSpan.FromMinutes(90) || until - now < minimum) throw Rejected();
        return until;

        static bool Time(string value, out DateTimeOffset parsed) =>
            DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed);
    }

    /// <summary>可注入時鐘的唯一監看工作；任何無法確認、撤回或時鐘回撥均停止手機 token，清理不讀此 token。</summary>
    internal static async Task MonitorFreezeAsync(FreezeApproval approval, TimeProvider clock,
        CancellationTokenSource phone, CancellationToken shutdown)
    {
        var started = clock.GetTimestamp();
        var budget = approval.Until - clock.GetUtcNow();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(shutdown).ConfigureAwait(false))
            {
                if (clock.GetElapsedTime(started) < budget && FreezeStillActive(approval, clock.GetUtcNow())) continue;
                await phone.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    }

    /// <summary>同一路徑、完整位元組與原期限必須相同；缺檔、存取錯誤或換檔一律視為撤回。</summary>
    internal static bool FreezeStillActive(FreezeApproval approval, DateTimeOffset now)
    {
        try
        {
            return (approval.IsCompletedLane ? ReadCompletedLane(approval.Path, approval.Run) :
                ReadFreeze(approval.Path, approval.Run, now, TimeSpan.Zero)) == approval;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        { return false; }
    }

    /// <summary>只保留本輪固定檔位置、非秘密摘要與期限；沒有開啟中的串流或可變共享資料。</summary>
    internal sealed record FreezeApproval(string Path, Guid Run, string Sha, DateTimeOffset Until, bool IsCompletedLane = false);
    /// <summary>已持外側三鎖才巡檢，最多 64 個回合；未確認回復不能開新回合。</summary>
    internal static void RequireNoUnrestoredPhoneRuns(string history)
    {
        if (!M1MachineGate.EvidenceDirectoryExists(history)) return;
        var count = 0;
        foreach (var directory in Directory.EnumerateFileSystemEntries(history))
        {
            if (++count > 64 || !M1MachineGate.EvidenceDirectoryExists(directory)) throw Rejected();
            var run = M1MachineGate.RequireMachineRunId(Path.GetFileName(directory));
            using var contents = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            if (contents.MoveNext()) RequirePhoneRestored(directory, run, requireAccepted: false);
        }
    }

    /// <summary>只有整輪清理收據吻合，才可對已結束的手機回合放行；清理不等同人工驗收。</summary>
    internal static void RequirePhoneRestored(string root, Guid run, bool requireAccepted, bool continuation = false)
    {
        var original = ReadScope("phone-intent.json");
        if (original.Run != run || original.Run == Guid.Empty || original.MachineRun == Guid.Empty ||
            original.MachineRun == run || original.Shepherd == Guid.Empty || original.Butler == Guid.Empty ||
            original.Shepherd == original.Butler || ReadScope("phone-cleanup-intent.json") != original ||
            ReadScope("phone-cleanup-confirmed.json") != original ||
            !M1TenantCleanupBinding.Exists(Path.Combine(root, $"{run:N}.f12-cleanup-after.json")) ||
            (requireAccepted && (Read<PhoneReceipt>(continuation ? "phone-continuation-confirmed.json" : "phone-confirmed.json") != original ||
                !CorrelationMatches(Read<PhoneCorrelationReceipt>("phone-f11-correlation-confirmed.json"))))) throw Rejected();

        bool CorrelationMatches(PhoneCorrelationReceipt proof) => proof.Scope == original &&
            proof.CorrelationSha256 is { Length: 64 } hash &&
            System.Linq.Enumerable.All(hash, static character => character is >= '0' and <= '9' or >= 'A' and <= 'F');

        PhoneReceipt ReadScope(string name) => Read<PhoneReceipt>(name);

        T Read<T>(string name) where T : class
        {
            var path = Path.Combine(root, name);
            if (!M1TenantCleanupBinding.Exists(path)) throw Rejected();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > 1024) throw Rejected();
                using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 3, AllowDuplicateProperties = false });
                return json.RootElement.Deserialize<T>(StrictReceipt) ?? throw Rejected();
            }
            catch (JsonException) { throw Rejected(); }
        }
    }

    /// <summary>只保存回合、原機器回合與兩個正式測試組織的純值，不含人員或 QR。</summary>
    internal sealed record PhoneReceipt(Guid Run, Guid MachineRun, Guid Shepherd, Guid Butler);

    /// <summary>同輪跨資料源佐證，只留不可逆摘要，不保存原始事件或人員識別。</summary>
    internal sealed record PhoneCorrelationReceipt(PhoneReceipt Scope, string CorrelationSha256);

    /// <summary>固定拒絕文字，不回顯承諾或證據檔內容。</summary>
    private static InvalidDataException Rejected() => new("M1 phone acceptance requires a restored machine run and the original valid lane B admission proof.");
}
