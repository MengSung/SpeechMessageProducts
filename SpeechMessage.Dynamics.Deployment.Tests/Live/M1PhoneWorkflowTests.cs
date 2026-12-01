/*
檔案整體說明
目的與定位：驗證手機與伺服器的驗收順序，並用失敗、清理錯誤及取消測試不誤報通過。
主要功能與流程：記錄每個合成伺服器步驟與六個人員回覆的次序。注入未通過、晚到取消、不完整準備與清理失敗，不以假回覆改變成功語意。
使用邊界與維護：無外部服務或檔案，委派、取消來源與記錄清單只由每個個案擁有。案例結束時沒有背景等待、不存身分或 QR。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 手機次序及不完整回合只能回復、不算驗收。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneWorkflowTests
{
    /// <summary>手機確認必須交錯於真實伺服器步驟；失敗後只清理，取消不取消已知資源的獨立回復。</summary>
    [Theory]
    [InlineData("pass", "prepare,invite,enroll,church,church-display,whoami,whoami-isolation,send-approval,first-approval,read-first,second-approval,read-second,butler,butler-display,cleanup")]
    [InlineData("phone-failed", "prepare,invite,enroll,church,church-display,cleanup")]
    [InlineData("phone-cancelled", "prepare,invite,enroll,cleanup")]
    [InlineData("cleanup-failed", "prepare,invite,enroll,church,church-display,whoami,whoami-isolation,send-approval,first-approval,read-first,second-approval,read-second,butler,butler-display,cleanup")]
    public async Task OnlyVerifiedAndRestoredRunCanSucceed(string fault, string trace)
    {
        using var phoneDeadline = new CancellationTokenSource();
        using var overall = new CancellationTokenSource();
        var observed = new List<string>();
        var operations = new M1PhoneWorkflow.Operations(
            ct => Do("prepare", ct), ct => Do("invite", ct), ct => Do("church", ct), ct => Do("whoami", ct),
            ct => Do("send-approval", ct), ct => Do("read-first", ct), ct => Do("read-second", ct), ct => Do("butler", ct),
            (stage, ct) => Observe(stage, ct), Restore);

        Task Execute() => M1PhoneWorkflow.RunAsync(operations, phoneDeadline.Token, overall.Token);
        if (fault == "pass") await Execute();
        else if (fault == "phone-cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(Execute);
        else await Assert.ThrowsAnyAsync<IOException>(Execute);
        Assert.Equal(trace, string.Join(',', observed));

        Task Do(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            observed.Add(name);
            return Task.CompletedTask;
        }

        Task<bool> Observe(M1PhoneWorkflow.Stage stage, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            observed.Add(stage switch
            {
                M1PhoneWorkflow.Stage.Enroll => "enroll",
                M1PhoneWorkflow.Stage.ChurchDisplay => "church-display",
                M1PhoneWorkflow.Stage.WhoAmIIsolation => "whoami-isolation",
                M1PhoneWorkflow.Stage.FirstApproval => "first-approval",
                M1PhoneWorkflow.Stage.SecondApproval => "second-approval",
                M1PhoneWorkflow.Stage.ButlerDisplay => "butler-display",
                _ => throw new InvalidDataException()
            });
            if (fault == "phone-cancelled") phoneDeadline.Cancel();
            return Task.FromResult(fault != "phone-failed" || stage != M1PhoneWorkflow.Stage.ChurchDisplay);
        }

        Task Restore(CancellationToken ct)
        {
            Assert.NotEqual(phoneDeadline.Token, ct);
            Assert.False(ct.IsCancellationRequested);
            observed.Add("cleanup");
            if (fault == "cleanup-failed") throw new IOException("Synthetic restore mismatch.");
            return Task.CompletedTask;
        }
    }

    /// <summary>三個相異活動可對三筆回覆；多列、重複事件或不同收據必須拒絕。</summary>
    [Theory]
    [InlineData("a,b,c", true)]
    [InlineData("c,a,b", true)]
    [InlineData("a,a,b", false)]
    [InlineData("a,b,d", false)]
    [InlineData("a,b", false)]
    public void Recovery_RequiresExactlyOneReplyForEachVerifiedEvent(string sequence, bool valid)
    {
        string[] expected = ["a", "b", "c"];
        var actual = sequence.Split(',');
        if (valid) M1ShepherdApprovalRun.RequireExactReplyEvents(expected, actual);
        else Assert.Throws<InvalidDataException>(() => M1ShepherdApprovalRun.RequireExactReplyEvents(expected, actual));
    }

    /// <summary>同一關聯的資料若被換鍵或改版，等待期間的變動仍拒絕精確清理。</summary>
    [Fact]
    public void Recovery_DoesNotDeleteReplacedOrModifiedReply()
    {
        var original = new M1ShepherdApprovalRun.ReplyKey(Guid.NewGuid(), "1", "batch");
        M1ShepherdApprovalRun.RequireUnchangedRecoveryReplies([original], [original]);
        Assert.Throws<InvalidDataException>(() => M1ShepherdApprovalRun.RequireUnchangedRecoveryReplies([original],
            [original with { Version = "2" }]));
        Assert.Throws<InvalidDataException>(() => M1ShepherdApprovalRun.RequireUnchangedRecoveryReplies([original],
            [original with { Record = Guid.NewGuid() }]));
    }

    /// <summary>續跑只接受 03 後的證據；probe 未確認時不得送卡，但原清理仍必須執行。</summary>
    [Theory]
    [InlineData(true, "prepare,whoami,WhoAmIIsolation,probe,approval,FirstApproval,first,SecondApproval,second,butler,ButlerDisplay,cleanup")]
    [InlineData(false, "prepare,whoami,WhoAmIIsolation,probe,cleanup")]
    public async Task Continuation_NeverReplaysStepsOneAndTwo(bool verified, string expected)
    {
        var trace = new List<string>();
        Task Mark(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            trace.Add(name);
            return Task.CompletedTask;
        }

        var operations = new M1PhoneWorkflow.Operations(
            ct => Mark("prepare", ct), _ => throw new InvalidOperationException("No invite."),
            _ => throw new InvalidOperationException("No church broadcast."), ct => Mark("whoami", ct),
            ct => Mark("approval", ct), ct => Mark("first", ct), ct => Mark("second", ct), ct => Mark("butler", ct),
            async (stage, ct) => { await Mark(stage.ToString(), ct); return true; }, ct => Mark("cleanup", ct));
        Task Run() => M1PhoneWorkflow.RunAsync(operations, CancellationToken.None, CancellationToken.None,
            async ct => { await Mark("probe", ct); if (!verified) throw new IOException("No matching 403."); });
        if (verified) await Run(); else await Assert.ThrowsAsync<IOException>(Run);
        Assert.Equal(expected, string.Join(',', trace));
    }
}
