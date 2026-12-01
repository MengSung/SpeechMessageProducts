/*
檔案整體說明
目的與定位：部署測試套件 F8 資料案例的本機寫前清冊。呼叫端先核對組織、環境鎖、測試資料及完整權限範圍；清冊只綁定既已核對的組織 GUID 與固定 c298／c299，不提供遠端授權或 SDK。
主要功能與流程：在受控的本機 evidence 根先以唯一 claim 保留案例，將 T01 通道與完整名額快照發布並讀回，再將 SHA-256 綁到不可改寫的開場標記。固定槽先以 CreateNew 寫入並 Flush(true)，再於同目錄不覆蓋發布，逐位元組讀回成功才交付票據。結果獨立記錄已確認的正式 ID 或未知，不回寫意圖；僅可為已確認的普通稽核安排一次完全相同識別的重播驗證。
使用邊界與維護：呼叫端只可傳已驗證的測試通道／名額投影或合成 fixture 識別，不得傳 LINE 使用者識別、真實聯絡人資料、秘密或連線。由外層鎖與 artifact 根的存取控制防止外部並行替換，本類另拒絕既有 reparse 路徑；沒有跨呼叫端授權轉移，票據只在建立它的清冊有效。
資源與失敗：每個清冊只在當輪記憶體保留固定槽及有界的正式名額快照，基準與後續漂移另落盤供歸責，每個檔案流由該次同步操作獨立擁有並立即關閉，無背景工作。只在開始 I/O 前觀察取消；I/O 失敗、讀回缺失或有差異立即停止後續操作。已存在或未確定的證據留存到外層明確核銷，不自動重試、刪除或推論遠端未送出。離線測試驗證此行為，不代表實機通過。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>單一已核對的 F8 資料案例清冊；同一 evidence 根不允許以其他組織或新一輪 ID 重開。</summary>
internal sealed class F8AccessLiveJournal
{
    /// <summary>新舊證據根共用的固定案例名，舊版未核銷清冊仍會阻止正式資料驗收。</summary>
    internal const string CaseName = "f8-access-data-c298-c299";
    private const string MarkerName = "case.json";
    private const string BaselineName = "baseline.json";
    private const int MaximumRecordBytes = 1024;
    private const int MaximumBaselineBytes = 8192;
    private static readonly string[] FixtureCodes = ["c298", "c299"];
    private static readonly JsonSerializerOptions OmitAbsent = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly object gate = new();
    private readonly Dictionary<(Fixture, Operation), Entry> entries = [];
    private readonly string caseDirectory;
    private readonly Guid organizationId;
    private readonly Guid runId = Guid.NewGuid();
    private readonly F8AccessLiveFixture.Pool baseline;
    private readonly byte[] baselineBytes;
    private readonly byte[] markerBytes;
    private bool faulted;

    /// <summary>只允許核定的兩個測試代碼，與租戶的正式資料庫 GUID 不同。</summary>
    internal enum Fixture
    {
        /// <summary>核定第一個候選 c298。</summary>
        C298 = 1,
        /// <summary>核定第二個候選 c299。</summary>
        C299
    }

    /// <summary>寫入前必須使用固定槽；每個槽至多一個不可變意圖和一個不可變結果。</summary>
    internal enum Operation
    {
        /// <summary>由 F12 預先保存正式候選主鍵後建立測試租戶。</summary>
        TenantCreate = 1,
        /// <summary>第一筆權限候選。</summary>
        Permission1,
        /// <summary>第二筆權限候選。</summary>
        Permission2,
        /// <summary>第三筆權限候選。</summary>
        Permission3,
        /// <summary>第四筆權限候選。</summary>
        Permission4,
        /// <summary>一般欄位異動稽核。</summary>
        AuditPlain,
        /// <summary>要求由稽核服務驗證遮罩的事件，清冊不接受欄位本文。</summary>
        AuditSensitive,
        /// <summary>內容相同但事件 ID 不同的稽核。</summary>
        AuditSameContentDistinct,
        /// <summary>只由已確認的普通事件證據衍生唯一一次重播驗證。</summary>
        AuditReplay,
        /// <summary>撤銷本輪已確認的固定角色指派。</summary>
        RevokeAssignment,
        /// <summary>按已核銷的正式 ID 清理；外層須另證明整個範圍皆屬當輪。</summary>
        Cleanup
    }

    /// <summary>只用參考身分比對的當輪票據；無 GUID、帳號、路徑或資源供外部修改。</summary>
    internal sealed class Evidence;

    /// <summary>組織 GUID 已由入口驗證；建構體先完成固定標記，不會在證據成功以前發布給呼叫端。</summary>
    private F8AccessLiveJournal(string caseDirectory, Guid organizationId, F8AccessLiveFixture.Pool baseline)
    {
        this.caseDirectory = caseDirectory;
        this.organizationId = organizationId;
        this.baseline = baseline;
        baselineBytes = EncodePool(baseline);
        BaselineSha256 = Convert.ToHexString(SHA256.HashData(baselineBytes));
        markerBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            caseId = CaseName, organizationId, runId, fixtureCodes = FixtureCodes,
            baselineSha256 = BaselineSha256, baselineBytes = baselineBytes.Length, utc = DateTimeOffset.UtcNow
        });
    }

    /// <summary>只有開場基準已經完成落盤及逐位元組讀回，才可由呼叫端回報此雜湊。</summary>
    internal string BaselineSha256 { get; }

    /// <summary>綁定單一已驗證組織並以固定路徑原子發布開場證據，任何既有案例檔案或目錄都保留並拒絕。</summary>
    /// <param name="evidenceRoot">外層固定的 repo 外證據根，由驗收擁有者控管；離線測試只使用自己的隨機 Temp。</param>
    /// <param name="organizationId">獨立程式入口已核對的非空正式測試組織 ID；不接受呼叫端輸入當授權。</param>
    /// <param name="baseline">同輪已驗證的固定通道與全量名額欄位；複製後保留，呼叫端不得變更清冊。</param>
    /// <param name="cancellationToken">只在開始建立路徑及保留案例前觀察，不撤銷已寫入的證據。</param>
    /// <returns>只有開場證據已經不覆寫發布並讀回完全一致才返回清冊。</returns>
    internal static F8AccessLiveJournal Begin(string evidenceRoot, Guid organizationId, F8AccessLiveFixture.Pool baseline,
        CancellationToken cancellationToken = default)
    {
        if (organizationId == Guid.Empty || string.IsNullOrEmpty(evidenceRoot) || !Path.IsPathFullyQualified(evidenceRoot)) throw Rejected();
        cancellationToken.ThrowIfCancellationRequested();
        if (baseline.Id == Guid.Empty || baseline.ChannelKey != F8AccessLiveFixture.Channel || baseline.Product != "GoodShepherd2" ||
            baseline.State != 100000001 || baseline.Capacity != 20 || baseline.Slots is not { Length: 20 })
            throw new InvalidDataException("F8 pre-write baseline has an invalid new_linechannel or slot count.");
        // 固定二十筆後才複製。將驗證、序列化及後續比對綁在同一份簽收資料，避免借入可被替換的陣列。
        baseline = baseline with { Slots = [.. baseline.Slots] };
        if (!baseline.Slots.Select(slot => slot.Number).SequenceEqual(Enumerable.Range(1, baseline.Capacity)) ||
            baseline.Slots.Any(slot => slot.Id == Guid.Empty || slot.Tenant == Guid.Empty || slot.Menus < 0) ||
            baseline.Slots.Select(slot => slot.Id).Distinct().Count() != baseline.Capacity)
            throw new InvalidDataException("F8 pre-write baseline has invalid new_channelslot identity, order or menu count.");

        string root = Path.GetFullPath(evidenceRoot);
        string directory = Path.Combine(root, CaseName);
        SchemaDeploymentCli.EnsureNoLinks(directory);
        RejectExisting(directory);
        Directory.CreateDirectory(directory);
        SchemaDeploymentCli.EnsureNoLinks(directory);

        // CreateDirectory 可同時成功；保留固定 CreateNew 票根，避免另一程序在發布 marker 後重用暫存檔名取得所有權。
        string claim = Path.Combine(directory, "case.claim");
        SchemaDeploymentCli.EnsureNoLinks(claim);
        WriteNew(claim, "F8 write-ahead reservation\n"u8);
        var journal = new F8AccessLiveJournal(directory, organizationId, baseline);
        Publish(Path.Combine(directory, BaselineName), journal.baselineBytes, MaximumBaselineBytes);
        // 先完成快照，再發布其 digest。兩者之間中斷仍保留 claim，下一輪不能覆蓋或重送。
        Publish(Path.Combine(directory, MarkerName), journal.markerBytes);
        return journal;
    }

    /// <summary>與同輪資料庫重讀比對。漂移時持久化觀察值並關閉寫前票據入口，供依正式資料列定位差異。</summary>
    internal void RequireUnchangedPool(F8AccessLiveFixture.Pool observed, bool beforeWrite, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            CheckAvailable(cancellationToken);
            if (baseline.Matches(observed)) return;
            string phase = beforeWrite ? "pre-write" : "after-cleanup";
            PerformIo(() => Publish(Path.Combine(caseDirectory, phase + "-pool-drift.json"), EncodePool(observed), MaximumBaselineBytes));
            faulted = true;
            throw new InvalidDataException("F8 " + phase + " new_linechannel/new_channelslot readback differs from its baseline.");
        }
    }

    /// <summary>以明確欄位清單記錄 20 筆已核對名額；不序列化 SDK 實體、憑證、聯絡人或 LINE 使用者識別。</summary>
    private byte[] EncodePool(F8AccessLiveFixture.Pool pool) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, caseId = CaseName, organization = "goodshepherd20", organizationId, runId, utc = DateTimeOffset.UtcNow,
        channel = new
        {
            new_linechannelid = pool.Id, new_channelid = pool.ChannelKey, new_product = pool.Product,
            new_channelstatus = pool.State, new_capacity = pool.Capacity
        },
        slotCount = pool.Slots.Length,
        slots = pool.Slots.Select(slot => new
        {
            new_channelslotid = slot.Id, new_channel = pool.Id, new_slotnumber = slot.Number, new_slotstatus = slot.State,
            new_tenant = slot.Tenant, new_usedrichmenus = slot.Menus
        })
    });

    /// <summary>為固定權限、撤銷或清理開始持久化意圖；不接受稽核槽、不允許替換已開始的操作。</summary>
    /// <remarks>TenantCreate 不預測正式 ID，只記錄代碼；下層 F12 對各候選另有自己的正式 ID 寫前清單。</remarks>
    internal Evidence Start(Operation operation, Fixture fixture, Guid recordId = default, CancellationToken cancellationToken = default)
    {
        _ = FixtureCode(fixture);
        if (operation == Operation.TenantCreate ? recordId != Guid.Empty :
            operation is not (Operation.Permission1 or Operation.Permission2 or Operation.Permission3 or Operation.Permission4 or
                Operation.RevokeAssignment or Operation.Cleanup) || recordId == Guid.Empty) throw Rejected();
        lock (gate)
        {
            CheckAvailable(cancellationToken);
            return StartUnsafe(new Intent(fixture, operation, recordId == Guid.Empty ? null : recordId), cancellationToken);
        }
    }

    /// <summary>保存稽核的合成租戶、事件、當事者、目標正式 ID 及關聯碼，欄位內容與稽核資料庫主鍵不由此入口提供。</summary>
    /// <remarks>同一租戶事件不能改用其他槽再發，只有已確認的普通事件可走專用重播入口。</remarks>
    internal Evidence StartAudit(Operation operation, Fixture fixture, Guid tenantId, Guid eventId, Guid actorId, Guid recordId,
        Guid correlationId, CancellationToken cancellationToken = default)
    {
        _ = FixtureCode(fixture);
        if (operation is not (Operation.AuditPlain or Operation.AuditSensitive or Operation.AuditSameContentDistinct) ||
            tenantId == Guid.Empty || eventId == Guid.Empty || actorId == Guid.Empty || recordId == Guid.Empty ||
            correlationId == Guid.Empty) throw Rejected();
        lock (gate)
        {
            CheckAvailable(cancellationToken);
            foreach (var entry in entries.Values)
                if (entry.Intent.Audit is { } previous && previous.TenantId == tenantId && previous.EventId == eventId)
                    throw Rejected();
            return StartUnsafe(new Intent(fixture, operation, recordId, new AuditIds(tenantId, eventId, actorId, correlationId)),
                cancellationToken);
        }
    }

    /// <summary>僅在原始普通稽核已由呼叫端確認正式 ID，且兩張本機證據仍吻合時，安排一次同事件的驗證重播。</summary>
    /// <remarks>未知結果或重複重播一律拒絕。呼叫端仍須以原事件內容、同作用域及新的有效 SDK 連線執行驗證。</remarks>
    internal Evidence StartAuditReplay(Evidence first, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            CheckAvailable(cancellationToken);
            var original = Find(first);
            if (original.Intent.Operation != Operation.AuditPlain || original.ConfirmedId is not { } formalId ||
                original.Outcome is not { } outcome ||
                entries.ContainsKey((Fixture.C298, Operation.AuditReplay)) ||
                entries.ContainsKey((Fixture.C299, Operation.AuditReplay))) throw Rejected();

            PerformIo(() =>
            {
                Verify(RecordPath(original.Intent, "started"), original.Started);
                Verify(RecordPath(original.Intent, "outcome"), outcome);
            });
            return StartUnsafe(original.Intent with { Operation = Operation.AuditReplay, OriginalAuditId = formalId }, cancellationToken);
        }
    }

    /// <summary>在外層讀回並確認正式資料庫 ID 後保存結果；預知主鍵或驗證重播都不得換用別的正式 ID。</summary>
    internal void Confirm(Evidence evidence, Guid formalId, CancellationToken cancellationToken = default)
    {
        if (formalId == Guid.Empty) throw Rejected();
        Complete(evidence, formalId, cancellationToken);
    }

    /// <summary>記錄提交結果不明；不得當作未送出、清理安全或可以換新 ID 盲重試的依據。</summary>
    internal void Uncertain(Evidence evidence, CancellationToken cancellationToken = default) => Complete(evidence, null, cancellationToken);

    /// <summary>鎖內寫前發布；任何既存結果、意圖、暫存衝突或位元組不合都不可產生票據。</summary>
    private Evidence StartUnsafe(Intent intent, CancellationToken cancellationToken)
    {
        var key = (intent.Fixture, intent.Operation);
        if (entries.ContainsKey(key)) throw Rejected();
        cancellationToken.ThrowIfCancellationRequested();
        var entry = new Entry(intent, Encode(intent, "started", formalId: null));
        PerformIo(() =>
        {
            VerifyCase();
            RejectExisting(RecordPath(intent, "outcome"));
            Publish(RecordPath(intent, "started"), entry.Started);
        });
        entries.Add(key, entry);
        return entry.Ticket;
    }

    /// <summary>鎖內重新核對開場及對應寫前位元組，單一結果發布才改變當輪狀態；查無或錯誤不可冒充回滾。</summary>
    private void Complete(Evidence ticket, Guid? formalId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            CheckAvailable(cancellationToken);
            var entry = Find(ticket);
            if (entry.Outcome is not null ||
                formalId.HasValue && (entry.Intent.OriginalAuditId ?? (entry.Intent.Audit is null ? entry.Intent.RecordId : null))
                is { } expected && formalId != expected) throw Rejected();

            var outcome = Encode(entry.Intent, formalId.HasValue ? "confirmed" : "uncertain", formalId);
            PerformIo(() =>
            {
                VerifyCase();
                Verify(RecordPath(entry.Intent, "started"), entry.Started);
                Publish(RecordPath(entry.Intent, "outcome"), outcome);
            });
            entry.Outcome = outcome;
            entry.ConfirmedId = formalId;
        }
    }

    /// <summary>只辨識同一清冊已持久化的票據參考；枚舉最多兩候選乘固定作業數，不接觸磁碟查找或其他回合。</summary>
    private Entry Find(Evidence ticket)
    {
        foreach (var entry in entries.Values)
            if (ReferenceEquals(entry.Ticket, ticket)) return entry;
        throw Rejected();
    }

    /// <summary>只有未發生 I/O 故障且尚未取消的本輪清冊可開始新檔案操作。</summary>
    private void CheckAvailable(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (faulted) throw new InvalidOperationException("F8 live journal requires reconciliation.");
    }

    /// <summary>鎖內的同步檔案邊界；保留原例外，不執行自動回復或授權下次再試。</summary>
    private void PerformIo(Action action)
    {
        try { action(); }
        catch { faulted = true; throw; }
    }

    /// <summary>由封閉字面值與型別安全的識別組成記錄，沒有字串本文、原始例外或遠端回應輸入。</summary>
    private byte[] Encode(Intent intent, string state, Guid? formalId) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        caseId = CaseName, organizationId, runId, fixtureCode = FixtureCode(intent.Fixture), operation = intent.Operation.ToString(),
        state, recordId = intent.RecordId, tenantId = intent.Audit?.TenantId, eventId = intent.Audit?.EventId,
        actorId = intent.Audit?.ActorId, correlationId = intent.Audit?.CorrelationId, originalAuditId = intent.OriginalAuditId,
        formalId, utc = DateTimeOffset.UtcNow
    }, OmitAbsent);

    /// <summary>作業與狀態均由已核定的字面值組合，不接受呼叫端提供檔名或路徑片段。</summary>
    private string RecordPath(Intent intent, string kind) =>
        Path.Combine(caseDirectory, $"{FixtureCode(intent.Fixture)}-{intent.Operation}.{kind}.json");

    /// <summary>每次正式操作的意圖與結果都依賴開場標記和名額基準，兩檔必須逐位元組存在且不變。</summary>
    private void VerifyCase()
    {
        Verify(Path.Combine(caseDirectory, MarkerName), markerBytes);
        Verify(Path.Combine(caseDirectory, BaselineName), baselineBytes);
    }

    /// <summary>先寫全量及 flush 到磁碟、釋放 writer，再在同目錄不覆蓋發布；最後讀回完全相同的有界位元組。</summary>
    private static void Publish(string path, byte[] bytes, int maximumBytes = MaximumRecordBytes)
    {
        if (bytes.Length <= 0 || bytes.Length > maximumBytes) throw Rejected();
        string pending = path + ".pending";
        SchemaDeploymentCli.EnsureNoLinks(path);
        SchemaDeploymentCli.EnsureNoLinks(pending);
        RejectExisting(path);
        WriteNew(pending, bytes);
        SchemaDeploymentCli.EnsureNoLinks(pending);
        SchemaDeploymentCli.EnsureNoLinks(path);
        File.Move(pending, path, overwrite: false);
        Verify(path, bytes);
        // 任何失敗路徑保留既有證據和可能不完整的 .pending；它不是已發布的 .json。
    }

    /// <summary>只擁有當次的新寫入檔案；若寫入或 flush 拋出，writer 一樣關閉，且不刪證據。</summary>
    private static void WriteNew(string path, ReadOnlySpan<byte> bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>驗證讀取的是原先發布的精確位元組；以已知上限配額配置，並在任何失敗時釋放 reader。</summary>
    private static void Verify(string path, byte[] expected)
    {
        SchemaDeploymentCli.EnsureNoLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != expected.Length) throw new IOException("F8 live journal evidence size changed.");
        Span<byte> actual = expected.Length <= MaximumRecordBytes ? stackalloc byte[expected.Length] : new byte[expected.Length];
        stream.ReadExactly(actual);
        if (!actual.SequenceEqual(expected) || stream.ReadByte() != -1)
            throw new IOException("F8 live journal evidence does not match.");
    }

    /// <summary>既有檔案、目錄或可讀取屬性的 dangling link 都拒絕；只有明確未找到才可嘗試建立。</summary>
    private static void RejectExisting(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw new IOException("F8 live journal path already holds evidence.");
    }

    /// <summary>僅允許將二個核可的候選代碼帶入檔名和記錄。</summary>
    private static string FixtureCode(Fixture fixture) => fixture switch
    {
        Fixture.C298 => "c298",
        Fixture.C299 => "c299",
        _ => throw Rejected()
    };

    /// <summary>共同範圍及狀態診斷不含資料輸入、秘密、路徑或原始回應本文。</summary>
    private static InvalidDataException Rejected() => new("F8 live journal scope or transition is invalid.");

    /// <summary>僅本輪合成資料的強型別稽核身分，不保存變更值，也不擁有任何遠端資源。</summary>
    private readonly record struct AuditIds(Guid TenantId, Guid EventId, Guid ActorId, Guid CorrelationId);

    /// <summary>單一候選的固定作業輸入；RecordId 是權限／指派／清理正式主鍵或稽核目標，不可當成稽核列主鍵。</summary>
    private sealed record Intent(Fixture Fixture, Operation Operation, Guid? RecordId, AuditIds? Audit = null, Guid? OriginalAuditId = null);

    /// <summary>由清冊鎖獨佔的本輪小型快照與票據；僅用來驗證已發布的寫前及結果位元組。</summary>
    private sealed class Entry(Intent intent, byte[] started)
    {
        /// <summary>不可變固定槽及正式識別。</summary>
        internal Intent Intent { get; } = intent;
        /// <summary>綁定本物件的票據，不能跨清冊複製或變更擁有者。</summary>
        internal Evidence Ticket { get; } = new();
        /// <summary>開始記錄的有界位元組，不交給呼叫端修改。</summary>
        internal byte[] Started { get; } = started;
        /// <summary>結果正式發布並讀回後設定一次，空值僅表示本物件尚未保存結果，不代表未送出。</summary>
        internal byte[]? Outcome { get; set; }
        /// <summary>唯有清冊記錄了已確認的正式 ID 才有值；未知結果不可用於重播。</summary>
        internal Guid? ConfirmedId { get; set; }
    }
}
