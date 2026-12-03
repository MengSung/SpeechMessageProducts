/*
 * 檔案整體說明
 *
 * 目的與定位：保存 G1-2 營運審核所需的 GS-D14 三項申請人資格核驗結果，供 TenantApplication
 * 純模型承載及審核服務判斷。G1-1 新建申請必須以全 false 清單起始。
 *
 * 主要功能與流程：三個唯讀旗標分別表示統編或立案資料及名稱比對、透過教會公開電話回撥、
 * 申請人代表聲明。IsComplete 僅在三項皆完成時為 true。Items 每次建立唯讀且 detached 的
 * 三值快照，呼叫端不得藉由集合轉型修改清單內部狀態。
 *
 * 使用邊界與維護：此模型只保存三個非個資核驗結果，不保存核驗人、時間或電話內容，相關
 * 稽核資料由審核流程另行記錄。模型沒有外部資源、共享可變狀態、背景工作或跨操作保留。
 * 新增核驗項目前需同步規劃書、資料欄位與核准完整性規則，避免清單與審核門檻分歧。
 */
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SpeechMessageProducts.GoodShepherd.Core.Onboarding;

/// <summary>不可變的 GS-D14 三項申請人資格核驗結果。</summary>
public sealed class VerificationChecklist
{
    /// <summary>以核驗結果建立清單；無參數建構式建立 G1-1 所需的全未核驗值。</summary>
    /// <param name="identityAndNameVerified">統編或立案資料可查且名稱相符。</param>
    /// <param name="publicPhoneCallbackVerified">已透過非申請人提供的公開電話完成回撥。</param>
    /// <param name="authorizedRepresentativeDeclared">申請人已聲明為教會授權代表。</param>
    public VerificationChecklist(bool identityAndNameVerified = false,
        bool publicPhoneCallbackVerified = false, bool authorizedRepresentativeDeclared = false)
    {
        IdentityAndNameVerified = identityAndNameVerified;
        PublicPhoneCallbackVerified = publicPhoneCallbackVerified;
        AuthorizedRepresentativeDeclared = authorizedRepresentativeDeclared;
    }

    /// <summary>統編或立案證明及名稱相符的核驗結果。</summary>
    public bool IdentityAndNameVerified { get; }

    /// <summary>以教會公開電話回撥完成資格核驗的結果。</summary>
    public bool PublicPhoneCallbackVerified { get; }

    /// <summary>申請人授權代表聲明的核驗結果。</summary>
    public bool AuthorizedRepresentativeDeclared { get; }

    /// <summary>只有三項核驗都完成才允許後續核准流程。</summary>
    public bool IsComplete => IdentityAndNameVerified && PublicPhoneCallbackVerified &&
        AuthorizedRepresentativeDeclared;

    /// <summary>取得順序固定的 detached 唯讀核驗旗標快照。</summary>
    public IReadOnlyList<bool> Items => new ReadOnlyCollection<bool>(new[]
    {
        IdentityAndNameVerified,
        PublicPhoneCallbackVerified,
        AuthorizedRepresentativeDeclared
    });
}
