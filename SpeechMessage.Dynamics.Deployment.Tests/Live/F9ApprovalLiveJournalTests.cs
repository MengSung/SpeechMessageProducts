/*
檔案整體說明
目的與定位：驗證 F9 實機測試的寫前清冊，不使用 ProgramData 正式位置，也不執行任何遠端寫入。
主要功能與流程：離線假 sink 檢查一次正常序列、寫入故障永久拒絕，以及逐筆禁止重複或不相符的正式 ID。另以真臨時檔核對同一 run 不覆寫舊證據及可關閉檔案。
故障注入與斷言：append 中途故障不能升級到確定狀態或開始清理；錯順序不能先留假成功證據；所有欄位只能是內建階段、時間、正式識別及既有固定測試範圍。
使用邊界與維護：所有輸入為無秘密合成資料；fixture只關閉自己的sink與移除自有Temp檔，沒有真SDK、LINE或SQL連線。這些斷言不宣稱實機已完成。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>清冊的確定性寫入與拒絕行為；從不把已寫清冊視為已完成遠端操作。</summary>
public sealed class F9ApprovalLiveJournalTests
{
    /// <summary>只有固定階段順序能持久化，第一筆就綁定本輪唯一 ID 與 c122；清冊不含業務本文、憑證或收件人。</summary>
    [Fact]
    public void Journey_RecordsFixedStagesAndStableIdentities()
    {
        var sink = new Sink();
        Guid run = Guid.NewGuid(), tenant = Guid.NewGuid(), first = Guid.NewGuid(), second = Guid.NewGuid(), record = Guid.NewGuid();
        using var journal = F9ApprovalLiveJournal.Open(run, sink);
        journal.BindTenant(tenant);
        journal.ConfirmFirst(first);
        journal.ConfirmSecond(second);
        journal.MarkSendStarted();
        journal.ConfirmDelivery(record);
        journal.MarkCleanupStarted();
        journal.MarkCleanupComplete();
        journal.Dispose();
        Assert.Equal(1, sink.Closed);
        Assert.Equal(8, sink.Lines.Count);
        using var firstLine = JsonDocument.Parse(sink.Lines[0]);
        var root = firstLine.RootElement;
        Assert.Equal("c122", root.GetProperty("tenantCode").GetString());
        Assert.Equal(run, root.GetProperty("runId").GetGuid());
        Assert.Equal("create-started", root.GetProperty("stage").GetString());
        Assert.Equal(journal.FirstSubjectId, root.GetProperty("firstSubjectId").GetGuid());
        Assert.Equal(journal.SecondSubjectId, root.GetProperty("secondSubjectId").GetGuid());
        Assert.NotEqual(journal.FirstSubjectId, journal.SecondSubjectId);
        Assert.Equal(journal.CorrelationId, root.GetProperty("correlationId").GetString());
        using var lastLine = JsonDocument.Parse(sink.Lines[^1]);
        Assert.Equal("cleanup-complete", lastLine.RootElement.GetProperty("stage").GetString());
        Assert.All(sink.Lines, line => Assert.InRange(line.Length, 1, 1024));
    }

    /// <summary>略過建單、重複正式ID與提前清理都拒絕，且不追加虛假的新階段。</summary>
    [Fact]
    public void ConflictingHistory_LeavesOriginalEvidence()
    {
        var sink = new Sink();
        using var journal = F9ApprovalLiveJournal.Open(Guid.NewGuid(), sink);
        Assert.Throws<InvalidDataException>(() => journal.ConfirmFirst(Guid.NewGuid()));
        journal.BindTenant(Guid.NewGuid());
        Guid id = Guid.NewGuid();
        journal.ConfirmFirst(id);
        Assert.Throws<InvalidDataException>(() => journal.ConfirmSecond(id));
        Assert.Throws<InvalidDataException>(journal.MarkCleanupStarted);
        Assert.Equal(3, sink.Lines.Count);
    }

    /// <summary>真寫入錯誤後永久拒絕下一步，仍保留既有資料與原例外；重複關閉不接管第二個owner。</summary>
    [Fact]
    public void AfterFlushFailure_BlocksContinuationAndClosesOnce()
    {
        var sink = new Sink();
        using var journal = F9ApprovalLiveJournal.Open(Guid.NewGuid(), sink);
        var failure = new IOException("synthetic flush");
        sink.Failure = failure;
        Assert.Same(failure, Assert.Throws<IOException>(() => journal.BindTenant(Guid.NewGuid())));
        sink.Failure = null;
        Assert.Throws<InvalidOperationException>(() => journal.BindTenant(Guid.NewGuid()));
        Assert.Single(sink.Lines);
        journal.Dispose();
        journal.Dispose();
        Assert.Equal(1, sink.Closed);
    }

    /// <summary>CreateNew 不是覆寫；重新使用同一run只會失敗，先前檔案位元組與擁有者保持不變。</summary>
    [Fact]
    public void FixedFile_CannotOverwriteExistingRun()
    {
        Guid run = Guid.NewGuid();
        string root = Path.Combine(Path.GetTempPath(), "f9-journal-" + run.ToString("N"));
        try
        {
            using (var journal = F9ApprovalLiveJournal.CreateAt(root, run)) journal.BindTenant(Guid.NewGuid());
            string path = Path.Combine(root, run.ToString("N") + ".jsonl");
            var original = File.ReadAllBytes(path);
            Assert.Throws<IOException>(() => F9ApprovalLiveJournal.CreateAt(root, run));
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>離線寫入替身，只保留本案已交付的安全純值；不建立檔案或遠端資源。</summary>
    private sealed class Sink : IF9ApprovalLiveJournalSink
    {
        /// <summary>完整寫入後的局部副本，讀取者不能影響正式寫入狀態。</summary>
        internal List<byte[]> Lines { get; } = [];
        /// <summary>注入本次寫入或flush失敗，不代表前一筆回滾。</summary>
        internal IOException? Failure { get; set; }
        /// <summary>驗證只有唯一外層 owner 關閉此接縫。</summary>
        internal int Closed { get; private set; }
        /// <summary>先拒絕故障，再保存完整已交付 bytes。</summary>
        public void Append(ReadOnlySpan<byte> line)
        {
            if (Failure is not null) throw Failure;
            Lines.Add(line.ToArray());
        }
        /// <summary>只記錄測試擁有者的關閉次數。</summary>
        public void Dispose() => Closed++;
    }
}
