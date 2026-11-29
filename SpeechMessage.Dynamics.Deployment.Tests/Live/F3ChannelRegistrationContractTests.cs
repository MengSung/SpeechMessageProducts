/*
檔案整體說明
目的與定位：以合成 Handoff 和記憶體 SDK 資料驗證線 A F3 的 Channel 登錄。測試不載入 User Secrets、不建立 SDK 連線，亦不呼叫 LINE。
主要功能與流程：固定兩組織資料驗證正式 Channel 與產品池欄位，並檢查先落恢復清冊才允許建立。既有列重播必須先核對正式身分與兩個封包；重播不得更新或刪除任何 Channel。
使用邊界與維護：唯有測試案例持有合成列、密鑰、故障與操作記錄。案例各自分配資料，不共享可變狀態、不保留背景工作。
驗證方式：注入既有秘密錯配及落檔故障；決定性斷言為零寫入、未記錄憑證，以及輸出只包含固定別名、正式 ID 和操作狀態。離線結果不能代替 D365 交易驗收。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LineMessagingProcessor.Core.Security;
using Microsoft.Xrm.Sdk;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>以合成資料保護固定登錄計畫、寫前恢復點與既有列零異動契約。</summary>
public sealed class F3ChannelRegistrationContractTests
{
    /// <summary>好牧人分開驗兩個營運池以及只有登錄欄位的官方列；好管家獨立為第一個營運池。</summary>
    [Theory]
    [InlineData("goodshepherd20", 3)]
    [InlineData("construction", 1)]
    public void Prepare_ComposesExactProductAndPoolFields(string organization, int count)
    {
        var inputs = Inputs(organization);
        var key = new byte[64];
        var actual = F3ChannelRegistration.Prepare(organization, inputs, key);
        Assert.Equal(count, actual.Count);
        for (var index = 0; index < count; index++)
        {
            var row = actual[index].Candidate;
            var registered = index == 2;
            Assert.Equal("new_linechannel", row.LogicalName);
            Assert.NotEqual(Guid.Empty, row.Id);
            Assert.Equal(organization == "goodshepherd20" ? "GoodShepherd2" : "GoodButler", row["new_product"]);
            Assert.Equal(inputs[index].ChannelId, row["new_channelid"]);
            Assert.Equal(registered ? 100000000 : 100000001, Assert.IsType<OptionSetValue>(row["new_channeltype"]).Value);
            Assert.Equal(registered ? 100000000 : 100000001, Assert.IsType<OptionSetValue>(row["new_channelstatus"]).Value);
            Assert.Equal(inputs[index].Token, ChannelTokenProtector.Unprotect((string)row["new_accesstokenencrypted"], key));
            Assert.Equal(inputs[index].Secret, ChannelTokenProtector.Unprotect((string)row["new_channelsecretencrypted"], key));
            if (registered)
            {
                Assert.DoesNotContain("new_capacity", row.Attributes.Keys);
                Assert.DoesNotContain("new_poolorder", row.Attributes.Keys);
                Assert.DoesNotContain("new_tenantrichmenuquota", row.Attributes.Keys);
            }
            else
            {
                Assert.Equal(20, row["new_capacity"]);
                Assert.Equal(index + 1, row["new_poolorder"]);
                Assert.Equal(45, row["new_tenantrichmenuquota"]);
                Assert.Equal(0, row["new_reservedrichmenus"]);
            }
        }
    }

    /// <summary>只補缺列，已知列用正式身分及解密後的等值檢查。首個寫入必須晚於整批恢復點。</summary>
    [Fact]
    public void Register_JournalsFirstAndNeverRewritesExisting()
    {
        var key = new byte[64];
        var candidates = F3ChannelRegistration.Prepare("goodshepherd20", Inputs("goodshepherd20"), key);
        var rows = new Dictionary<string, Entity>(StringComparer.Ordinal)
        {
            [(string)candidates[0].Candidate["new_channelid"]] = candidates[0].Candidate
        };
        var calls = new List<string>();
        var receipts = F3ChannelRegistration.Register(candidates,
            candidate => rows.GetValueOrDefault((string)candidate["new_channelid"]),
            candidate =>
            {
                calls.Add("create");
                rows.Add((string)candidate["new_channelid"], candidate);
                return candidate.Id;
            },
            plan =>
            {
                calls.Add("journal");
                Assert.Equal(3, plan.Count);
                Assert.Equal(candidates[0].Candidate.Id, plan[0].Id);
                Assert.False(plan[0].Create);
                Assert.All(plan.Skip(1), receipt => Assert.True(receipt.Create));
            }, key, CancellationToken.None);
        Assert.Collection(calls, first => Assert.Equal("journal", first),
            second => Assert.Equal("create", second), third => Assert.Equal("create", third));
        Assert.Equal(3, receipts.Count);
    }

    /// <summary>交換密文仍具有效 MAC，但其內容不屬於該 Channel；即使其他鍵缺少也不准開始寫入。</summary>
    [Fact]
    public void Register_RefusesValidButSwappedEnvelopesBeforeJournaling()
    {
        var key = new byte[64];
        var candidates = F3ChannelRegistration.Prepare("goodshepherd20", Inputs("goodshepherd20"), key);
        candidates[1].Candidate["new_accesstokenencrypted"] = candidates[0].Candidate["new_accesstokenencrypted"];
        Assert.Throws<InvalidDataException>(() => F3ChannelRegistration.Register(candidates,
            candidate => candidate.Id == candidates[1].Candidate.Id ? candidates[1].Candidate : null,
            _ => throw new InvalidOperationException("Unexpected create."),
            _ => throw new InvalidOperationException("Unexpected journal."), key, CancellationToken.None));
    }

    /// <summary>模擬恢復清冊無法持久化，任何 D365 建立都不得入場。</summary>
    [Fact]
    public void Register_JournalFailurePreventsCreate()
    {
        var key = new byte[64];
        var candidates = F3ChannelRegistration.Prepare("construction", Inputs("construction"), key);
        var failure = new IOException("Synthetic journal failure.");
        Assert.Same(failure, Assert.Throws<IOException>(() => F3ChannelRegistration.Register(candidates,
            _ => null, _ => throw new InvalidOperationException("Unexpected create."),
            _ => throw failure, key, CancellationToken.None)));
    }

    /// <summary>合成 Published Metadata 在初始三十秒傳輸上限必須丟出 TimeoutException，完整讀回使用已驗的有界期限。</summary>
    [Fact]
    public void PublishedMetadata_UsesBoundedBudgetAboveTheObservedTimeout()
    {
        static string Read(TimeSpan timeout, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return timeout < TimeSpan.FromSeconds(31) ? throw new TimeoutException("Synthetic published metadata timeout.") : "complete";
        }

        Assert.Throws<TimeoutException>(() => Read(TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal("complete", F3ChannelRegistration.ReadPublishedWithBudget(Read, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => F3ChannelRegistration.ReadPublishedWithBudget(Read, cancellation.Token));
    }

    /// <summary>每一案擁有固定公開代碼與可區分的合成憑證，無任何外部設定依賴。</summary>
    private static F3ChannelRegistration.Input[] Inputs(string organization) => organization == "goodshepherd20"
        ? [new("T01", "2012804957", "synthetic-token-1", "synthetic-secret-1"),
            new("T02", "2012804966", "synthetic-token-2", "synthetic-secret-2"),
            new("GoodShepherd2", "1548216924", "synthetic-token-3", "synthetic-secret-3")]
        : [new("GoodButler", "100010002", "synthetic-token-4", "synthetic-secret-4")];
}
