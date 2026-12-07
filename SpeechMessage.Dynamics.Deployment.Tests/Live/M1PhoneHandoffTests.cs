/*
檔案整體說明
目的與定位：驗證本機人員回覆只能承接該輪已發布的精確步驟。
主要功能與流程：合成回合在個別暫存根發布等待收據，再注入正確、拒絕、異輪、異步、異挑戰及提前回覆。決定性斷言驗檔案不被覆寫與錯回覆不得前進。
初次等待與重開查驗各有獨立期限，並以已取消 token 明確驗證取消優先。兩次等待的 owner 都在本案內釋放。
使用邊界與維護：不連 D365、SQL 或 LINE；使用者回覆全為合成，不存手機資料或邀請。讀者先關閉，測試只清自己獨有目錄。
*/
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 人員回覆的回合、步驟及挑戰綁定，並維持未知結果不重收。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1PhoneHandoffTests
{
    /// <summary>同輪只有當前那筆回覆有意義，重開、提早交付和不符範圍都拒絕。</summary>
    [Theory]
    [InlineData("pass")]
    [InlineData("no")]
    [InlineData("run")]
    [InlineData("stage")]
    [InlineData("challenge")]
    [InlineData("early")]
    public async Task ResponseBindsVerifiedStageAndRound(string fault)
    {
        var root = Directory.CreateTempSubdirectory("m1-phone-handoff-");
        try
        {
            var run = Guid.NewGuid();
            var handoff = new M1PhoneHandoff(root.FullName, run);
            const M1PhoneWorkflow.Stage phase = M1PhoneWorkflow.Stage.Enroll;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            const string response = "01-enroll.response.json";
            if (fault == "early")
            {
                _ = SchemaFiles.WriteNew(root.FullName, response, new M1PhoneHandoff.Response(run, "enroll", Guid.NewGuid(), true));
                await Assert.ThrowsAsync<InvalidDataException>(() => handoff.WaitAsync(phase, timeout.Token));
                Assert.False(File.Exists(Path.Combine(root.FullName, "01-enroll.ready.json")));
                return;
            }

            var pending = handoff.WaitAsync(phase, timeout.Token);
            var offer = handoff.ReadOffer(phase);
            Assert.Equal(run, offer.Run);
            Assert.Equal("enroll", offer.Stage);
            Assert.NotEqual(Guid.Empty, offer.Challenge);
            _ = SchemaFiles.WriteNew(root.FullName, response, new M1PhoneHandoff.Response(
                fault == "run" ? Guid.NewGuid() : run, fault == "stage" ? "church-display" : "enroll",
                fault == "challenge" ? Guid.NewGuid() : offer.Challenge, fault != "no"));
            if (fault is "pass" or "no")
                Assert.Equal(fault == "pass", await pending);
            else
                await Assert.ThrowsAsync<InvalidDataException>(() => pending);
            // 前一步資料已判定，重開是另一個呼叫。原等待時間不能改寫重播的業務拒絕。
            timeout.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handoff.WaitAsync(phase, timeout.Token));
            using var replayTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await Assert.ThrowsAsync<InvalidDataException>(() => handoff.WaitAsync(phase, replayTimeout.Token));
        }
        finally
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            root.Delete();
        }
    }

    /// <summary>等待取消必須排空，且不能自動發布下個步驟或偽造使用者回覆。</summary>
    [Fact]
    public async Task CancelledWaitDoesNotWriteResponse()
    {
        var root = Directory.CreateTempSubdirectory("m1-phone-cancel-");
        try
        {
            using var cancellation = new CancellationTokenSource();
            var handoff = new M1PhoneHandoff(root.FullName, Guid.NewGuid());
            var pending = handoff.WaitAsync(M1PhoneWorkflow.Stage.WhoAmIIsolation, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Empty(root.EnumerateFiles("*.response.json"));
            Assert.Single(root.EnumerateFiles("*.ready.json"));
        }
        finally
        {
            foreach (var file in root.EnumerateFiles()) file.Delete();
            root.Delete();
        }
    }
}
