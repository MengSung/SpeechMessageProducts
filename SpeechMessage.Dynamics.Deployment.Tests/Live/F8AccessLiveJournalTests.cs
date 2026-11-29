/*
檔案整體說明
目的與定位：離線驗證部署測試套件 F8 資料案例的寫前清冊，保護固定測試範圍內的證據與禁止盲目重送的契約。
主要功能與流程：在獨立的真實 Temp 目錄呼叫清冊，讀取發布後的 JSON 核對案例與合成正式 GUID，並驗證同一候選代碼的不同作業及不同候選代碼的同名作業不互相覆寫。
使用邊界與維護：以重複入場、競爭入場、取消、刪除寫前檔案與置入衝突檔案注入故障。確認未知的結果不能成為重送依據、錯誤不偽造確認，且失敗前的檔案位元組維持不變。
資源與隔離：每個測試擁有單一隨機 Temp 目錄，等待所有內部作業結束後清理，檔案流在單次使用後關閉；不讀取憑證或個資，也不建立任何 SDK、LINE 或 SQL 連線，不構成實機驗收。
*/
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using JournalFixture = SpeechMessage.Dynamics.Deployment.Tests.Live.F8AccessLiveJournal.Fixture;
using Operation = SpeechMessage.Dynamics.Deployment.Tests.Live.F8AccessLiveJournal.Operation;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>使用真檔案與合成識別驗證寫前證據，不參照遠端狀態判斷是否送出。</summary>
public sealed class F8AccessLiveJournalTests
{
    /// <summary>同一作業在兩個候選代碼各有獨立檔案，開始與確認保有不同內容且不覆寫原始意圖。</summary>
    [Fact]
    public void StartAndConfirm_PersistIndependentImmutableEvidence()
    {
        using var artifacts = new Artifacts();
        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = journal.Start(Operation.Permission1, JournalFixture.C298, firstId);
        var second = journal.Start(Operation.Permission1, JournalFixture.C299, secondId);
        string[] starts = Directory.GetFiles(artifacts.CasePath, "*.started.json");
        Assert.Equal(2, starts.Length);
        var records = starts.ToDictionary(path => path, File.ReadAllBytes);
        journal.Confirm(first, firstId);
        journal.Confirm(second, secondId);
        foreach (var record in records)
            Assert.Equal(record.Value, File.ReadAllBytes(record.Key));

        VerifyRecord("c298", firstId);
        VerifyRecord("c299", secondId);
        Assert.All(Directory.GetFiles(artifacts.CasePath, "*.json"),
            path => Assert.InRange(new FileInfo(path).Length, 1, 1024));

        void VerifyRecord(string code, Guid id)
        {
            using var intent = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(artifacts.CasePath, $"{code}-Permission1.started.json")));
            Assert.Equal("started", intent.RootElement.GetProperty("state").GetString());
            Assert.Equal(artifacts.OrganizationId, intent.RootElement.GetProperty("organizationId").GetGuid());
            Assert.Equal(code, intent.RootElement.GetProperty("fixtureCode").GetString());
            Assert.Equal(id, intent.RootElement.GetProperty("recordId").GetGuid());
            Assert.False(intent.RootElement.TryGetProperty("formalId", out _));
            using var outcome = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(artifacts.CasePath, $"{code}-Permission1.outcome.json")));
            Assert.Equal("confirmed", outcome.RootElement.GetProperty("state").GetString());
            Assert.Equal(id, outcome.RootElement.GetProperty("formalId").GetGuid());
        }
    }

    /// <summary>固定案例保留標記，重啟或改傳不同組織 ID 不能另開一輪，已存證據不被覆蓋。</summary>
    [Fact]
    public void Begin_RejectsPreviousEvidenceEvenForAnotherOrganization()
    {
        using var artifacts = new Artifacts();
        F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        string marker = Path.Combine(artifacts.CasePath, "case.json");
        byte[] original = File.ReadAllBytes(marker);

        Assert.ThrowsAny<IOException>(() => F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId));
        Assert.ThrowsAny<IOException>(() => F8AccessLiveJournal.Begin(artifacts.Root, Guid.NewGuid()));
        Assert.Equal(original, File.ReadAllBytes(marker));
        using var json = JsonDocument.Parse(original);
        Assert.Equal("f8-access-data-c298-c299", json.RootElement.GetProperty("caseId").GetString());
        Assert.Equal(artifacts.OrganizationId, json.RootElement.GetProperty("organizationId").GetGuid());
    }

    /// <summary>不帶有效身分、不在白名單或已取消的事項不得產生證據，更不可提供可送出的寫前票據。</summary>
    [Fact]
    public void Start_RejectsUnknownScopeIdsAndPreCancellation()
    {
        using var artifacts = new Artifacts();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId, cancellation.Token));
        Assert.Throws<InvalidDataException>(() => F8AccessLiveJournal.Begin(artifacts.Root, Guid.Empty));
        Assert.False(Directory.Exists(artifacts.CasePath));

        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        var id = Guid.NewGuid();
        Assert.Throws<InvalidDataException>(() => journal.Start((Operation)99, JournalFixture.C298, id));
        Assert.Throws<InvalidDataException>(() => journal.Start(Operation.Permission1, (JournalFixture)99, id));
        Assert.Throws<InvalidDataException>(() => journal.Start(Operation.Permission1, JournalFixture.C298));
        Assert.Throws<InvalidDataException>(() => journal.Start(Operation.TenantCreate, JournalFixture.C298, id));
        Assert.Throws<InvalidDataException>(() => journal.Start(Operation.AuditPlain, JournalFixture.C298, id));
        Assert.Throws<InvalidDataException>(
            () => journal.StartAudit(Operation.AuditReplay, JournalFixture.C298, id, id, id, id, id));
        Assert.Throws<InvalidDataException>(
            () => journal.StartAudit(Operation.AuditPlain, JournalFixture.C298, id, Guid.Empty, id, id, id));
        Assert.ThrowsAny<OperationCanceledException>(() => journal.Start(Operation.Permission1, JournalFixture.C298, id, cancellation.Token));
        Assert.Empty(Directory.GetFiles(artifacts.CasePath, "*.started.json"));

        var create = journal.Start(Operation.TenantCreate, JournalFixture.C298);
        journal.Confirm(create, id);
        var actual = journal.Start(Operation.Permission1, JournalFixture.C298, id);
        Assert.Throws<InvalidDataException>(() => journal.Confirm(actual, Guid.NewGuid()));
        Assert.True(File.Exists(Path.Combine(artifacts.CasePath, "c298-TenantCreate.outcome.json")));
        Assert.False(File.Exists(Path.Combine(artifacts.CasePath, "c298-Permission1.outcome.json")));
    }

    /// <summary>已知正式稽核列才可安排唯一一次同事件驗證；不確定事件與另一清冊的票據都不能被用來重送。</summary>
    [Fact]
    public void Replay_RequiresConfirmedOriginalAndPreservesSameTypedIdentity()
    {
        using var artifacts = new Artifacts();
        using var otherArtifacts = new Artifacts();
        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        var other = F8AccessLiveJournal.Begin(otherArtifacts.Root, otherArtifacts.OrganizationId);
        Guid tenant = Guid.NewGuid(), eventId = Guid.NewGuid(), actor = Guid.NewGuid(), record = Guid.NewGuid();
        Guid correlation = Guid.NewGuid(), formal = Guid.NewGuid();
        var original = journal.StartAudit(Operation.AuditPlain, JournalFixture.C298, tenant, eventId, actor, record, correlation);
        var uncertain = journal.StartAudit(Operation.AuditPlain, JournalFixture.C299, Guid.NewGuid(), Guid.NewGuid(), actor, record, correlation);

        Assert.Throws<InvalidDataException>(() => journal.StartAudit(
            Operation.AuditSameContentDistinct, JournalFixture.C298, tenant, eventId, actor, record, correlation));
        Assert.Throws<InvalidDataException>(() => journal.StartAuditReplay(original));
        Assert.Throws<InvalidDataException>(() => other.Confirm(original, formal));
        Assert.Throws<InvalidDataException>(() => other.StartAuditReplay(original));
        journal.Uncertain(uncertain);
        var unknown = Path.Combine(artifacts.CasePath, "c299-AuditPlain.outcome.json");
        var unknownBytes = File.ReadAllBytes(unknown);
        using (var json = JsonDocument.Parse(unknownBytes))
        {
            Assert.Equal("uncertain", json.RootElement.GetProperty("state").GetString());
            Assert.False(json.RootElement.TryGetProperty("formalId", out _));
        }
        Assert.Throws<InvalidDataException>(() => journal.Confirm(uncertain, formal));
        Assert.Throws<InvalidDataException>(() => journal.StartAuditReplay(uncertain));
        Assert.Equal(unknownBytes, File.ReadAllBytes(unknown));

        journal.Confirm(original, formal);
        var replay = journal.StartAuditReplay(original);
        Assert.Throws<InvalidDataException>(() => journal.StartAuditReplay(original));
        Assert.Throws<InvalidDataException>(() => journal.Confirm(replay, Guid.NewGuid()));
        journal.Confirm(replay, formal);
        using var replayRecord = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(artifacts.CasePath, "c298-AuditReplay.started.json")));
        var payload = replayRecord.RootElement;
        Assert.Equal(tenant, payload.GetProperty("tenantId").GetGuid());
        Assert.Equal(eventId, payload.GetProperty("eventId").GetGuid());
        Assert.Equal(actor, payload.GetProperty("actorId").GetGuid());
        Assert.Equal(record, payload.GetProperty("recordId").GetGuid());
        Assert.Equal(correlation, payload.GetProperty("correlationId").GetGuid());
        Assert.Equal(formal, payload.GetProperty("originalAuditId").GetGuid());
    }

    /// <summary>同一作業已開始而無結果時，改用不同正式 GUID 也不可再發票，且原意圖保留。</summary>
    [Fact]
    public void Start_RejectsAnotherAttemptWhileOriginalRemainsUnresolved()
    {
        using var artifacts = new Artifacts();
        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        journal.Start(Operation.Permission2, JournalFixture.C299, Guid.NewGuid());
        string path = Path.Combine(artifacts.CasePath, "c299-Permission2.started.json");
        var original = File.ReadAllBytes(path);

        Assert.Throws<InvalidDataException>(() => journal.Start(Operation.Permission2, JournalFixture.C299, Guid.NewGuid()));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(artifacts.CasePath, "c299-Permission2.outcome.json")));
    }

    /// <summary>碰到既存的結果檔案不能覆寫，碰撞後同一清冊停止，防止在本機證據不可靠時產生新票據。</summary>
    [Fact]
    public void Outcome_CollisionDoesNotOverwriteAndPreventsMoreStarts()
    {
        using var artifacts = new Artifacts();
        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        var formalId = Guid.NewGuid();
        var attempt = journal.Start(Operation.Permission1, JournalFixture.C298, formalId);
        string path = Path.Combine(artifacts.CasePath, "c298-Permission1.outcome.json");
        byte[] collision = [42, 43];
        File.WriteAllBytes(path, collision);

        Assert.ThrowsAny<IOException>(() => journal.Confirm(attempt, formalId));
        Assert.Equal(collision, File.ReadAllBytes(path));
        Assert.Throws<InvalidOperationException>(() => journal.Start(Operation.Permission2, JournalFixture.C298, Guid.NewGuid()));
        Assert.False(File.Exists(Path.Combine(artifacts.CasePath, "c298-Permission2.started.json")));
    }

    /// <summary>意圖檔案遺失時，不可推論未送出或產生新確認，案例標記也不允許另開一輪。</summary>
    [Fact]
    public void Outcome_MissingStartIsNeverTreatedAsNotSubmitted()
    {
        using var artifacts = new Artifacts();
        var journal = F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId);
        var id = Guid.NewGuid();
        var attempt = journal.Start(Operation.Permission1, JournalFixture.C298, id);
        File.Delete(Path.Combine(artifacts.CasePath, "c298-Permission1.started.json"));

        Assert.ThrowsAny<IOException>(() => journal.Confirm(attempt, id));
        Assert.False(File.Exists(Path.Combine(artifacts.CasePath, "c298-Permission1.outcome.json")));
        Assert.Throws<InvalidOperationException>(() => journal.Start(Operation.Permission1, JournalFixture.C298, id));
        Assert.ThrowsAny<IOException>(() => F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId));
    }

    /// <summary>起點競爭時只有一個案例 owner 能拿到授權後才可使用的本機票據入口。</summary>
    [Fact]
    public async Task Begin_OnlyOneConcurrentCallerGetsAnOwner()
    {
        using var artifacts = new Artifacts();
        var contenders = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            Record.Exception(() => F8AccessLiveJournal.Begin(artifacts.Root, artifacts.OrganizationId)))).ToArray();
        var completed = await Task.WhenAll(contenders);
        Assert.Single(completed, error => error is null);
        Assert.All(completed.OfType<Exception>(), error => Assert.IsAssignableFrom<IOException>(error));
        using var marker = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(artifacts.CasePath, "case.json")));
        Assert.Equal(artifacts.OrganizationId, marker.RootElement.GetProperty("organizationId").GetGuid());
    }

    /// <summary>個別測試擁有機率上獨立的暫存路徑，並負責等待使用結束後清理本輪合成證據。</summary>
    private sealed class Artifacts : IDisposable
    {
        /// <summary>隨機 Temp 位置，未借用環境鎖、共用服務或其他案例的檔案。</summary>
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "f8-journal-" + Guid.NewGuid().ToString("N"));

        /// <summary>提供測試讀取固定案例證據的目錄，不用於安排遠端操作。</summary>
        internal string CasePath => Path.Combine(Root, "f8-access-data-c298-c299");

        /// <summary>只在本次起點與斷言使用的合成組織身分。</summary>
        internal Guid OrganizationId { get; } = Guid.NewGuid();

        /// <summary>只刪除本測試自己擁有的隨機目錄，呼叫端已先等待所有測試工作完成。</summary>
        public void Dispose()
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
