/*
檔案整體說明
目的與定位：以完整狀態矩陣驗證共通層狀態機。
主要功能與流程：以計畫 E2 的允許表為固定預期，遍歷目前狀態與目標狀態。每個未許可組合都要求固定例外，防止終局回退或未驗證直接開立。
使用邊界與維護：測試只有列舉和合成故障輸入，無共享資料、連線、計時器或回呼。這項離線契約僅驗證轉移方向，外部證據與原子寫入由各自測試保護。
*/
using SpeechMessage.Invoicing.Domain;
using SpeechMessage.Invoicing.Models;
using Xunit;

namespace SpeechMessage.Invoicing.Tests;

/// <summary>以可見的正例表及所有未列組合檢查狀態機。</summary>
public sealed class InvoiceStateMachineTests
{
    /// <summary>驗證十一種狀態兩兩轉換，共一百二十一組，含重複結果不寫同態及已存證不回退。</summary>
    [Fact]
    public void StateMachine_IllegalTransitions_AllRejected()
    {
        (InvoiceState From, InvoiceState To)[] expected =
        [
            (InvoiceState.Draft, InvoiceState.Ready),
            (InvoiceState.Ready, InvoiceState.Sending),
            (InvoiceState.Sending, InvoiceState.Issued),
            (InvoiceState.Sending, InvoiceState.Deposited),
            (InvoiceState.Sending, InvoiceState.Unknown),
            (InvoiceState.Sending, InvoiceState.NeedsFix),
            (InvoiceState.Sending, InvoiceState.ManualReview),
            (InvoiceState.Unknown, InvoiceState.Issued),
            (InvoiceState.Unknown, InvoiceState.Deposited),
            (InvoiceState.Unknown, InvoiceState.NeedsFix),
            (InvoiceState.Unknown, InvoiceState.ManualReview),
            (InvoiceState.NeedsFix, InvoiceState.Issued),
            (InvoiceState.NeedsFix, InvoiceState.Deposited),
            (InvoiceState.ManualReview, InvoiceState.Issued),
            (InvoiceState.ManualReview, InvoiceState.Deposited),
            (InvoiceState.Issued, InvoiceState.Deposited),
            (InvoiceState.Issued, InvoiceState.Voiding),
            (InvoiceState.Deposited, InvoiceState.Voiding),
            (InvoiceState.Voiding, InvoiceState.Voided),
            (InvoiceState.Voiding, InvoiceState.ManualReview)
        ];
        var states = Enum.GetValues<InvoiceState>();
        foreach (var from in states)
        foreach (var to in states)
        {
            if (expected.Contains((from, to)))
            {
                InvoiceStateMachine.RequireTransition(from, to);
            }
            else
            {
                Assert.Throws<InvalidInvoiceTransitionException>(() => InvoiceStateMachine.RequireTransition(from, to));
            }
        }
    }
}
