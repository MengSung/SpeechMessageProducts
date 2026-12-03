from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path

from docx import Document
from docx.enum.section import WD_ORIENT, WD_SECTION
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor
from docx.text.paragraph import Paragraph
from lxml import etree, html


REPO = Path(r"D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\1.0.2.0.ImpletementGoodShepherd2.0.worktree")
SOURCE_ROOT = Path(r"E:\電子書籍\音訊科技產品市場、競爭對手==分析研究\音訊產品市場功能需求分析\好牧人2.0市場研究與分析、設計、流程圖\好牧人2.0系統規劃、設計、流程圖\好牧人2.0實作")
TEMP_ROOT = Path(r"C:\Users\Administrator\AppData\Local\Temp\gs20plan-r1")
OLD_DIR = REPO / "文件" / "規劃設計書" / "產品規劃書" / "好牧人2.0" / "好牧人2.0實作規劃書_Claude版_v1.0"
OUT_DIR = REPO / "文件" / "規劃設計書" / "產品規劃書" / "好牧人2.0" / "好牧人2.0實作規劃書_修訂版_v1.1"
OLD_DOCX = OLD_DIR / "好牧人2.0實作規劃書_Claude版_v1.0.docx"
OLD_HTML = OLD_DIR / "好牧人2.0實作規劃_圖解_v1.0.html"
OUT_DOCX = OUT_DIR / "好牧人2.0實作落地規劃書_v1.1.docx"
OUT_HTML = OUT_DIR / "好牧人2.0實作規劃圖解與完整來源索引_v1.1.html"
MANIFEST_PATH = TEMP_ROOT / "sources.json"


def all_paragraphs(document):
    seen = set()
    for paragraph in document.paragraphs:
        seen.add(id(paragraph._p))
        yield paragraph
    for table in document.tables:
        for row in table.rows:
            for cell in row.cells:
                for paragraph in cell.paragraphs:
                    if id(paragraph._p) not in seen:
                        seen.add(id(paragraph._p))
                        yield paragraph
    for section in document.sections:
        for container in (section.header, section.footer):
            for paragraph in container.paragraphs:
                if id(paragraph._p) not in seen:
                    seen.add(id(paragraph._p))
                    yield paragraph


def replace_paragraph(paragraph, old, new):
    current = paragraph.text
    if old not in current:
        return 0
    replacement = current.replace(old, new)
    if len(paragraph.runs) == 1:
        paragraph.runs[0].text = replacement
        return 1
    changed = False
    for run in paragraph.runs:
        if old in run.text:
            run.text = run.text.replace(old, new)
            changed = True
    if old not in paragraph.text:
        return 1
    first = paragraph.runs[0] if paragraph.runs else paragraph.add_run()
    first.text = replacement
    for run in paragraph.runs[1:]:
        run.text = ""
    return 1 if changed else 1


def replace_docx_text(document, pairs):
    counts = {old: 0 for old, _ in pairs}
    for paragraph in all_paragraphs(document):
        for old, new in pairs:
            counts[old] += replace_paragraph(paragraph, old, new)
    return counts


def set_cell(cell, value):
    paragraph = cell.paragraphs[0]
    if paragraph.runs:
        paragraph.runs[0].text = value
        for run in paragraph.runs[1:]:
            run.text = ""
    else:
        paragraph.add_run(value)


def normalize_relative_path(value):
    parts = [part.strip() for part in value.replace("\\", "/").split("/")]
    return "/".join(part for part in parts if part and part != ".")


def update_source_ids(document, sources):
    ids = {normalize_relative_path(record["path"]): record["id"] for record in sources}
    found = 0
    for table in document.tables:
        if not table.rows or len(table.rows[0].cells) < 3:
            continue
        header = [cell.text.strip() for cell in table.rows[0].cells]
        if header[:3] != ["#", "資料夾", "檔名"]:
            continue
        set_cell(table.rows[0].cells[0], "來源ID")
        for row in table.rows[1:]:
            folder = row.cells[1].text
            filename = row.cells[2].text
            relative_path = normalize_relative_path(f"{folder}/{filename}")
            if relative_path not in ids:
                raise ValueError(f"Word來源表無法對應ID：{relative_path}")
            set_cell(row.cells[0], ids[relative_path])
            found += 1
    if found != len(sources):
        raise ValueError(f"Word來源表列數不符：{found} / {len(sources)}")


def insert_before(reference, paragraphs):
    for text, style in paragraphs:
        reference.insert_paragraph_before(text, style=style)


def add_revision_content(document):
    headings = [p for p in document.paragraphs if p.style.name.startswith("Heading")]
    summary = next(p for p in headings if p.text.startswith("1　一頁摘要"))
    insert_before(summary, [
        ("0.3　v1.1 修訂要點", "Heading 2"),
        ("本版保留 v1.0 的模組整理與分期架構，補正影響工程實作的條件。GoodShepherd.Core、GoodShepherd.Hosting、GoodShepherd2.Web 及對應測試專案均已在方案內，G0-1 先驗證接線和可達性，不重建重複專案。", "Normal"),
        ("會員綁定不得僅依姓名、電話或相似欄位自動授權；奉獻核銷僅允許一位具權限財務人員完成並留軌，不提供雙人複核開關。", "Normal"),
        ("Channel 容量、圖文選單數、永豐綁卡與試用規則、差勤法規值均標為待核定或待外部驗證。未知付款先以原商戶訂單號查詢，未查清前不得重建訂單或要求再付款。", "Normal"),
        ("本文件僅為規劃提案，不構成 G1 或其他工作包的開工授權。正式 LINE、D365、銀行或發票平台驗收須依當次核准範圍另行安排。", "Normal"),
    ])

    chapter_four = next(p for p in headings if p.text.startswith("4　流程圖之間的矛盾"))
    insert_before(chapter_four, [
        ("3.6　v1.1 補充：產品專案接線仍未閉合", "Heading 2"),
        ("2026-12-03 對目前工作樹的靜態檢視顯示，GoodShepherd2.Web 尚未 ProjectReference GoodShepherd.Core 或 GoodShepherd.Hosting。既有 Core 與 Hosting 的功能和測試存在，不代表 Web 主機可呼叫或產品流程已整合。", "Normal"),
        ("Web 組合根目前註冊 Foundation、Channels、Scheduling、LIFF、Assets、Observability 與 Approvals。初始 webhook handler 採拒絕處理，Approval handler 依完整 F3 Channel 設定才替換。程式入口尚未看到 F12 邀請模組註冊。這些是靜態程式盤點，未執行測試，也未連線 LINE、D365 或金流。", "Normal"),
        ("因此先增加 G0-1 接線與驗收工作包，確認 Core/Hosting 能力、Web DI、Webhook/F12/付款入口、測試設定及隔離邊界，再重新估算 G1。不得將未引用、未註冊或未測試的能力列為已交付。", "Normal"),
    ])

    group_g1 = next(p for p in headings if p.text.startswith("9.2　G1"))
    insert_before(group_g1, [
        ("G0-1　現有產品組合與接線閉環（新增規劃工作包）", "Heading 3"),
        ("估時假設：5–8 個工程人日，另留同儕審查及整合測試時間。這是規劃估算，不代表已授權開工。", "Normal"),
        ("交付內容：建立 Core/Hosting 模組到 Web 端點與 DI 的能力矩陣；確認 F3–F12 註冊條件、初始 InactiveEnvelopeHandler、F12 邀請缺口及付款入口未接線；提出最小 ProjectReference 與生命週期所有權變更清單。現有專案不得重複建立。", "Normal"),
        ("必要驗收：方案列出既有產品專案與測試專案各一次；接線圖指出 endpoint、handler、資料來源及授權檢查；對未接線能力標記缺口；離線 A/B 併行測試驗證租戶隔離、重複ID拒絕、取消及 host drain 回到基線。", "Normal"),
        ("完成定義：完成可審查的接線圖、測試矩陣和新估時；任何新增 .csproj 均在同一工作包同步加入方案。不得以靜態存在或合成測試通過宣稱外部服務已驗收。", "Normal"),
    ])


def append_source_manifest(document, sources):
    section = document.add_section(WD_SECTION.NEW_PAGE)
    section.orientation = WD_ORIENT.LANDSCAPE
    section.page_width = Inches(11)
    section.page_height = Inches(8.5)
    section.left_margin = Inches(0.55)
    section.right_margin = Inches(0.55)
    section.top_margin = Inches(0.55)
    section.bottom_margin = Inches(0.55)
    section.header.is_linked_to_previous = True
    section.footer.is_linked_to_previous = True

    title = document.add_paragraph("附錄 E　來源ID、SHA-256 與圖頁清冊", style="Heading 2")
    title.paragraph_format.keep_with_next = True
    note = document.add_paragraph(
        "本表依指定來源資料夾固定 S01–S80。相同雜湊仍保留兩個來源位置。25 份 Draw.io 共 81 頁，圖頁標題列於表中；節點全文與連線端點可依同一來源ID在配套 HTML 查閱。"
    )
    note.paragraph_format.keep_with_next = True

    table = document.add_table(rows=1, cols=4)
    table.style = "Normal Table"
    table.autofit = False
    widths = [Inches(0.52), Inches(3.65), Inches(2.55), Inches(3.15)]
    borders = OxmlElement("w:tblBorders")
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        border = OxmlElement(f"w:{edge}")
        border.set(qn("w:val"), "single")
        border.set(qn("w:sz"), "4")
        border.set(qn("w:space"), "0")
        border.set(qn("w:color"), "D9D9D9")
        borders.append(border)
    table._tbl.tblPr.append(borders)
    headers = ["來源ID", "指定資料夾相對路徑", "SHA-256", "頁數／圖頁標題或影像尺寸"]
    for index, value in enumerate(headers):
        cell = table.rows[0].cells[index]
        cell.width = widths[index]
        cell.text = value
        cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.CENTER
        shade = OxmlElement("w:shd")
        shade.set(qn("w:fill"), "DCECE8")
        cell._tc.get_or_add_tcPr().append(shade)
        for run in cell.paragraphs[0].runs:
            run.bold = True
            run.font.name = "微軟正黑體"
            run.font.size = Pt(8)
            run.font.color.rgb = RGBColor(31, 70, 64)
    repeat = OxmlElement("w:tblHeader")
    repeat.set(qn("w:val"), "true")
    table.rows[0]._tr.get_or_add_trPr().append(repeat)

    for source in sources:
        if source.get("pages"):
            detail = f"{len(source['pages'])} 頁；" + "／".join(page.get("name", "") for page in source["pages"])
        elif source.get("size"):
            detail = f"PNG {source['size'][0]} × {source['size'][1]}"
        else:
            detail = f"{source['ext']}；抽取文字 {len(source.get('text', ''))} 字元"
        row = table.add_row()
        values = [source["id"], source["path"], source["sha"], detail]
        for index, value in enumerate(values):
            cell = row.cells[index]
            cell.width = widths[index]
            cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.TOP
            cell.text = value
            for paragraph in cell.paragraphs:
                paragraph.paragraph_format.space_after = Pt(1)
                for run in paragraph.runs:
                    run.font.name = "Consolas" if index == 2 else "微軟正黑體"
                    run.font.size = Pt(6.5 if index == 2 else 7.3)
            if index == 2:
                cell.paragraphs[0].clear()
                cell.paragraphs[0].add_run(source["sha"][:32] + "\n" + source["sha"][32:])


DOCX_REPLACEMENTS = [
    ("Claude 版 v1.0", "v1.1 修訂版"),
    ("Claude版 v1.0", "v1.1 修訂版"),
    ("好牧人2.0實作規劃_圖解_v1.0.html", OUT_HTML.name),
    ("撰寫：Claude（審查角色）　執行建議：Codex 兩條工作線　核定：使用者", "編訂：依指定來源與工作樹靜態盤點　狀態：提案待核定"),
    ("17 週開發加 2 週緩衝做到 Pilot 準備完成", "17 週加 2 週緩衝為前版最佳情境；納入接線缺口後暫以 20–28 個日曆週規劃，正式估時須在 G0-1 後重算"),
    ("排出 29 個可驗收的工作包", "整理原 29 個產品工作包並新增 1 個接線盤點包，共 30 個規劃工作包"),
    ("50 個 Channel × 每個 20 間教會", "Channel 池示例：50 個 Channel × 每個 20 間教會；實際容量與費率待核定"),
    ("全書以 Channel 池為準。", "本規劃建議以 Channel 池為基礎；50 × 20 是來源示例，不得寫死為容量或商業承諾。"),
    ("同一人在每個 Channel 的 userId 相同（D1 已決定的原則）。", "同一使用者的跨通路身份關聯與跨教會會員規則仍待核定；不得由 userId 或客戶端教會碼單獨授權。"),
    ("每間教會 7 張常態宮格＋試用 2 張（依 019 設計一），4 個 alias 做頁首切換；每教會上限 12 張，取代規劃 2.5 暫定的 45 張。每個 Channel 預算 272／1,000。", "019 設計一僅作候選樣式。來源另有每教會 3、5、8 張等版本；確定矩陣前不得固定張數或 Channel 預算。每次發佈前檢核供應商限制，失敗時必須保留舊版。"),
    ("開工前必須先定的只有六項（GS-D1～GS-D6）", "開工前需完成完整決策閘門，含拓樸、跨教會身份、管理員授權、宮格矩陣、付款狀態、排程 owner、保留政策與測試範圍"),
    ("註冊自動綁定的預設值", "會友綁定的授權方式"),
    ("本教會唯一一筆姓名＋手機完全相同才自動綁定", "姓名與電話只供人工查找候選，不得作為綁定授權或正式列身份"),
    ("自動綁定或送審", "以伺服器驗證的一次性邀請碼或經授權人員選定的權威 Contact ID 綁定；其他情況一律送審"),
    ("自動綁定開關", "邀請碼綁定與人工審核流程"),
    ("需要雙人時由教會設定開啟", "核銷由一位具權限財務人員完成並留存操作者與異動軌跡；系統不得提供雙人複核開關"),
    ("試用一定綁卡（NT$1 授權），天數待 D3；建議 30 天（ExpBillingDays ≤ 30）", "是否綁卡、NT$1 授權方式及試用天數待產品與永豐書面確認；未確認前只以 Fake Provider 驗證狀態機，不收集或保存實際卡片 Token"),
    ("免費試用：導永豐 CardBindCreate（NT$1 授權）→ 綁卡成功 → OrderCreate（AutoBilling=N、ExpBillingDays ≤ 30）建立試用期滿的扣款訂單。直接正式：導付款或 REGULAR 定期扣款。", "試用與正式啟用流程依產品決策及永豐書面規格選定。先以 Fake Provider 覆蓋綁卡、建單、明確拒絕、取消與未知結果；未知一律用同一商戶訂單號查詢。卡片 Token 保存與刪除責任未確認前不得實作正式收集。"),
    ("3a 的兩條路：CardBindCreate（NT$1）＋ OrderCreate（AutoBilling=N、ExpBillingDays ≤ 30）；直接正式付款或 REGULAR。回呼驗簽、比對訂單與金額幣別、分類；成功 → new_subscription＋ new_slotrequest；未知 → OrderPayQuery。", "依決策選定試用或正式啟用流程。成功回呼須驗簽並核對商戶訂單、金額、幣別；未決結果以原商戶訂單號權威查詢。查清前不得建立新訂單、重送扣款或配發錯誤狀態。"),
    ("教會設定開關，預設關（GS-D4）；開啟時唯一相符才自動綁定。", "姓名與電話僅作候選搜尋；只有有效一次性邀請碼或經核准人員選定的權威 Contact ID 才能建立綁定。"),
    ("「姓名＋手機」完全相同且唯一一筆才算相符；同名不同手機、多筆相符一律送審；不合併、不覆蓋既有資料。", "姓名、電話或其他顯示欄位相符只能列出本教會候選，不得自動授權或合併；綁定必須指向權威 Contact ID，並由一次性邀請碼或可稽核審核完成。"),
    ("建立 SpeechMessageProducts.GoodShepherd2.Core 與其測試專案（領域規則，不依賴 Web），立即加入方案", "GoodShepherd.Core、GoodShepherd.Hosting、GoodShepherd2.Web 及對應測試專案已存在且已登錄方案；不得重建。G0-1 先盤點接線，核准後才增補必要參考或專案"),
    ("以相對週次規劃；示例日曆假設你在 2026-12-04（週五）核定、2026-12-07（週一）開工。核定日不同時整體平移，但春節與復活節的處理原則不變：節期當週不排實機驗收與彩排。", "僅以相對週次說明工作先後。未取得使用者另行授權不得開工；示例週次、起始日、Pilot 名單或外部驗收時段均不代表承諾。取得授權後依核准範圍、人力與外部測試窗口重排日曆。"),
    ("改用相對週次＋示例日曆（2026-12-07 開工），並避開春節與復活節", "採相對週次；實際起始日待使用者另行授權後核定"),
    ("LINE 的限制與價格以 LINE 官方最新公告為準；本表數字取自來源流程圖與規劃 2.5（2026-11-25 查證），實作時以設定值管理，不寫死在程式中。", "本表數字來自來源圖與前版規劃，非本次獨立查證或已核定費率。實作時須由授權人員依 LINE 官方文件與實際帳戶方案重新確認，並使用受控設定，不寫死在程式中。"),
    ("好牧人 2.0 的流程圖已經把「教會從申請到每週使用、到月結收費」的每一步畫出來，共通層 1.3 也已經把 LINE 驗簽、名額池、推播閘道、LIFF 身分、素材、權限、審核、金流與測試租戶等地基做完並通過 M1 實機。本書把這兩者接起來：以流程圖為需求、以共通層為零件，", "好牧人 2.0 的來源文件涵蓋申請、日常使用與帳務流程。共通層 1.3 已於 2026-12-01 到達其核定終點；本回合未重跑測試或連線服務。產品整合仍須依本計畫驗收。本書以來源圖和目前工作樹靜態結構規劃，"),
]


def patch_docx(sources):
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    document = Document(OLD_DOCX)
    counts = replace_docx_text(document, DOCX_REPLACEMENTS)
    for table in document.tables:
        if not table.rows:
            continue
        for row in table.rows:
            cells = [cell.text.strip() for cell in row.cells]
            if not cells:
                continue
            key = cells[0]
            if key == "C1" and len(row.cells) > 2:
                set_cell(row.cells[2], "建議採音訊科技申請 OA 加好牧人 Channel 池。50 × 20 僅為來源示例；實際容量、保留量、安全存量、成本分攤與費率待核定並以供應商實況驗證，不得硬編碼。")
            elif key == "C7" and len(row.cells) > 2:
                set_cell(row.cells[2], "分開管理每 Channel 實際平台用量與每教會內部點數帳。S57 的單一 OA 成本假設不能直接套用；分攤、方案、價格與熔斷範圍待決，Channel 事故不得擴大為全平台狀態。")
            elif key == "C8" and len(row.cells) > 2:
                set_cell(row.cells[2], "改名「奉獻核銷」，由一位具權限財務人員核銷並保留完整異動軌跡。不得重現雙人複核或以教會設定重新啟用。")
            elif key == "C10" and len(row.cells) > 2:
                set_cell(row.cells[2], "是否綁卡、NT$1 授權、試用天數及到期扣款方式待產品決策與永豐書面確認。未確認前不收集卡片 Token，只以 Fake Provider 測狀態機。")
            elif key == "C11" and len(row.cells) > 2:
                set_cell(row.cells[2], "預設送審。姓名、電話只可供人工查找候選，禁止據此自動綁定、合併或覆蓋。正式綁定須以權威 Contact ID 搭配一次性邀請碼或可稽核核准完成。")
            elif key == "C14" and len(row.cells) > 2:
                set_cell(row.cells[2], "只使用相對週次；實際起始日、波次及實機時段須在使用者另行授權且前置決策完成後核定。")
            elif key == "C15" and len(row.cells) > 2:
                set_cell(row.cells[2], "不先固定每教會或 Channel 選單張數。來源有多個版本；先核定角色矩陣與換版預算，再按供應商限制計算、設定化並於發佈前檢核。")

    for table in document.tables:
        for row in table.rows:
            cells = [cell.text.strip() for cell in row.cells]
            if not cells:
                continue
            if cells[0] == "GS-D4" and len(row.cells) > 2:
                set_cell(row.cells[1], "會友綁定的授權方式")
                set_cell(row.cells[2], "不得按姓名、電話或內容相似自動綁定；使用權威 Contact ID，配合一次性邀請碼或可稽核核准")
            elif cells[0] == "GS-D1" and len(row.cells) > 2:
                set_cell(row.cells[1], "拓樸與圖文選單矩陣")
                set_cell(row.cells[2], "決定 Channel 池、跨教會會員模型、每角色選單、alias 與供應商容量；來源數字僅作候選情境")
            elif cells[0] == "GS-D6" and len(row.cells) > 2:
                set_cell(row.cells[2], "待使用者另行授權；前置決策、G0-1 接線盤點及測試環境條件完成後再排期")

    update_source_ids(document, sources)
    add_revision_content(document)
    append_source_manifest(document, sources)
    document.core_properties.title = "好牧人 2.0 實作落地規劃書 v1.1"
    document.core_properties.subject = "80份來源研究、現況整合缺口、工作包與驗收條件"
    document.core_properties.author = "規劃修訂稿"
    document.core_properties.comments = "僅為規劃提案，不授權開工或連線正式服務。"
    update_fields = OxmlElement("w:updateFields")
    update_fields.set(qn("w:val"), "true")
    document.settings._element.append(update_fields)
    document.save(OUT_DOCX)
    return counts


HTML_REPLACEMENTS = [
    ("Claude 版 v1.0", "v1.1 修訂版"),
    ("Claude版 v1.0", "v1.1 修訂版"),
    ("每教會上限 12 張，取代規劃 2.5 暫定的 45 張。每個 Channel 預算 272／1,000。", "宮格數量與每 Channel 預算均待核定。來源另有每教會 3、5、8 張等版本，任何換版前均需依實際帳戶限制重新計算。"),
    ("需要雙人時由教會設定開啟", "由一位具權限財務人員完成核銷並留存異動軌跡；不得提供雙人複核開關"),
    ("本教會唯一一筆姓名＋手機完全相同才自動綁定", "姓名、電話只可供人工查找候選，不得作為自動綁定或資料列身份"),
    ("自動綁定或送審", "以權威 Contact ID 搭配一次性邀請碼或可稽核核准完成綁定，其他情況送審"),
    ("自動綁定開關", "邀請碼綁定與人工審核流程"),
    ("教會設定開關，預設關（GS-D4）；開啟時唯一相符才自動綁定。", "姓名與電話只作候選搜尋；正式綁定須指向權威 Contact ID，並以一次性邀請碼或可稽核核准完成。"),
    ("試用一定綁卡（NT$1 授權），天數待 D3；建議 30 天（ExpBillingDays ≤ 30）", "是否綁卡、NT$1 授權及試用天數待產品與永豐書面確認；未確認前只以 Fake Provider 驗證狀態機"),
    ("免費試用：導永豐 CardBindCreate（NT$1 授權）→ 綁卡成功 → OrderCreate（AutoBilling=N、ExpBillingDays ≤ 30）建立試用期滿的扣款訂單。", "試用流程待產品決策與永豐書面規格確認；先以 Fake Provider 測試，未知結果必須使用同一商戶訂單號查詢。"),
    ("建立 SpeechMessageProducts.GoodShepherd2.Core 與其測試專案（領域規則，不依賴 Web），立即加入方案", "既有 GoodShepherd.Core、GoodShepherd.Hosting、GoodShepherd2.Web 與測試專案已在方案內；G0-1 先補接線矩陣，不得重建重複專案"),
    ("2026-12-04（週五）核定、2026-12-07（週一）開工", "使用者另行核准開工且完成前置決策後排程"),
    ("2026-12-07 開工；Codex 兩條工作線、Claude 審查", "開工日期待另行授權後排定；不可據此開工"),
    ("改用相對週次＋示例日曆（2026-12-07 開工）", "改用相對週次；實際起始日待另行授權後核定"),
    ("17 週開發加 2 週緩衝", "20–28 個日曆週為待重估區間，需在 G0-1 後核定"),
    ("17 週開發＋2 週緩衝", "20–28 個日曆週為待重估區間，需在 G0-1 後核定"),
]


def replace_html_text(root, replacements):
    for element in root.iter():
        if element.tag in {"script", "style"}:
            continue
        if element.text:
            text = element.text
            for old, new in replacements:
                text = text.replace(old, new)
            element.text = text
        if element.tail:
            text = element.tail
            for old, new in replacements:
                text = text.replace(old, new)
            element.tail = text


def image_data_uri(asset_name):
    asset = TEMP_ROOT / asset_name
    if not asset.is_file():
        raise FileNotFoundError(f"缺少離線來源圖片：{asset}")
    data = base64.b64encode(asset.read_bytes()).decode("ascii")
    return "data:image/png;base64," + data


def add_drawio_page(parent, source, page):
    cells = page.get("cells", [])
    labels = {cell.get("i"): cell.get("v", "") for cell in cells if not cell.get("edge")}
    nodes = [cell for cell in cells if not cell.get("edge") and cell.get("v", "").strip()]
    edges = [cell for cell in cells if cell.get("edge")]

    details = html.Element("details", attrib={"class": "source-page"})
    summary = etree.SubElement(details, "summary")
    summary.text = f"{page.get('name', '未命名圖頁')}（{len(cells)} 個圖形節點，{len(edges)} 條連線）"
    heading = etree.SubElement(details, "h4")
    heading.text = "頁面文字節點"
    node_list = etree.SubElement(details, "ul", attrib={"class": "source-node-list"})
    for node in nodes:
        item = etree.SubElement(node_list, "li")
        item.text = node["v"]

    heading = etree.SubElement(details, "h4")
    heading.text = "連線端點"
    edge_list = etree.SubElement(details, "ol", attrib={"class": "source-edge-list"})
    for edge in edges:
        source_label = labels.get(edge.get("s"), f"節點 {edge.get('s') or '未指定'}")
        target_label = labels.get(edge.get("t"), f"節點 {edge.get('t') or '未指定'}")
        edge_label = edge.get("v", "").strip()
        row = etree.SubElement(edge_list, "li")
        row.text = f"{source_label} ── {edge_label + ' ── ' if edge_label else ''}→ {target_label}（{edge.get('i', '')}）"

    for image in page.get("images", []):
        figure = etree.SubElement(details, "figure")
        preview = etree.SubElement(figure, "img", attrib={"class": "source-preview", "loading": "lazy", "alt": f"{source['id']} {page.get('name', '')} 圖內嵌素材"})
        preview.set("src", image_data_uri(image["img"]))
        caption = etree.SubElement(figure, "figcaption")
        caption.text = f"圖內嵌素材，尺寸 {image.get('size', '')}"
    parent.append(details)


def add_complete_source_index(root, sources):
    mains = root.xpath("//main")
    if not mains:
        raise ValueError("既有圖解 HTML 缺少 main")
    main = mains[0]

    stylesheet = html.Element("style", attrib={"id": "source-evidence-styles"})
    stylesheet.text = """
#source-evidence{margin:2rem auto 3rem;max-width:1180px;padding:1.5rem;color:#17201f;background:#f7faf8;border-top:4px solid #287a68}
#source-evidence h1{font-size:1.8rem;color:#163c35;margin:0 0 .6rem}
#source-evidence .source-intro{max-width:78ch;line-height:1.65;color:#374c48}
#source-evidence .source-tools{display:flex;gap:.6rem;align-items:center;flex-wrap:wrap;position:sticky;top:0;background:#f7faf8;padding:.75rem 0;z-index:2}
#source-evidence input[type=search]{min-width:min(100%,28rem);padding:.65rem .75rem;border:1px solid #728d86;border-radius:4px;font:inherit;background:#fff;color:#17201f}
#source-evidence button{padding:.6rem .8rem;border:1px solid #287a68;border-radius:4px;background:#fff;color:#163c35;font:inherit;cursor:pointer}
#source-evidence .source-count{color:#374c48;font-size:.9rem}
#source-evidence .source-record{border-top:1px solid #c8d5d1;padding:.65rem 0}
#source-evidence .source-record>summary{cursor:pointer;font-weight:700;color:#163c35;line-height:1.5}
#source-evidence .source-meta{display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:.2rem 1.2rem;padding:.6rem 0}
#source-evidence .source-meta p{margin:.2rem 0;overflow-wrap:anywhere}
#source-evidence code,#source-evidence pre{font-family:Consolas,monospace;font-size:.82rem;overflow-wrap:anywhere;white-space:pre-wrap;background:#eef3f1;padding:.65rem;border-radius:3px}
#source-evidence .source-page{margin:.45rem 0 .45rem 1rem;padding:.35rem .7rem;border-left:3px solid #68a393;background:#fff}
#source-evidence .source-page>summary{cursor:pointer;color:#24584e;line-height:1.5}
#source-evidence .source-page h4{margin:.8rem 0 .3rem;font-size:1rem;color:#284b44}
#source-evidence .source-node-list,#source-evidence .source-edge-list{padding-left:1.5rem;line-height:1.55}
#source-evidence li{margin:.18rem 0;overflow-wrap:anywhere}
#source-evidence .source-preview{display:block;max-width:100%;max-height:760px;height:auto;object-fit:contain;background:#fff;border:1px solid #d5dfdc;margin:.75rem auto}
#source-evidence figure{margin:1rem 0;text-align:center}
#source-evidence figcaption{font-size:.85rem;color:#526560}
#source-evidence .source-record[hidden]{display:none!important}
@media(max-width:640px){#source-evidence{padding:1rem .7rem}#source-evidence .source-tools{position:static}#source-evidence input[type=search]{width:100%;min-width:0}}
"""
    heads = root.xpath("//head")
    if heads:
        heads[0].append(stylesheet)

    section = html.Element("section", attrib={"id": "source-evidence", "class": "panel"})
    heading = etree.SubElement(section, "h1")
    heading.text = "S01–S80 完整來源索引"
    intro = etree.SubElement(section, "p", attrib={"class": "source-intro"})
    intro.text = "指定資料夾共 80 個檔案，25 份 Draw.io 共 81 個圖頁、4,888 個圖形節點與連線資料，另含 49 張 PNG。本區逐檔保留相對路徑、SHA-256、圖頁文字、連線端點與離線圖片。"
    note = etree.SubElement(section, "p", attrib={"class": "source-intro"})
    note.text = "Draw.io 的文字與連線端點已抽取，但索引不保存原圖幾何排版。規劃示意圖只表示整理後的理解，核對視覺位置時須用來源ID與相對路徑開啟原始圖檔。來源中的容量、價格、法規及平台能力不因列入索引而成為已核定或已驗證事實。"

    controls = etree.SubElement(section, "div", attrib={"class": "source-tools"})
    etree.SubElement(controls, "input", attrib={"id": "source-search", "type": "search", "placeholder": "搜尋來源ID、檔名、圖頁文字或內容", "aria-label": "搜尋完整來源索引"})
    expand = etree.SubElement(controls, "button", attrib={"id": "source-expand", "type": "button"})
    expand.text = "展開全部來源"
    collapse = etree.SubElement(controls, "button", attrib={"id": "source-collapse", "type": "button"})
    collapse.text = "收合全部來源"
    counter = etree.SubElement(controls, "span", attrib={"id": "source-count", "class": "source-count", "aria-live": "polite"})
    counter.text = "顯示 80 / 80 個來源"
    records = etree.SubElement(section, "div", attrib={"id": "source-records"})

    for source in sources:
        record = etree.SubElement(records, "details", attrib={"class": "source-record", "data-source-id": source["id"]})
        summary = etree.SubElement(record, "summary")
        summary.text = f"{source['id']}　{source['path']}"
        meta = etree.SubElement(record, "div", attrib={"class": "source-meta"})
        for label, value in [
            ("來源相對路徑", source["path"]),
            ("SHA-256", source["sha"]),
            ("檔案類型與大小", f"{source['ext']}，{source['bytes']:,} bytes"),
            ("圖頁數", str(len(source.get("pages", []))) if source.get("pages") else "非流程圖"),
        ]:
            paragraph = etree.SubElement(meta, "p")
            paragraph.text = f"{label}：{value}"
        if source.get("pages"):
            for page in source["pages"]:
                add_drawio_page(record, source, page)
        if source.get("img"):
            figure = etree.SubElement(record, "figure")
            preview = etree.SubElement(figure, "img", attrib={"class": "source-preview", "loading": "lazy", "alt": f"{source['id']} {Path(source['path']).name}"})
            preview.set("src", image_data_uri(source["img"]))
            dimensions = source.get("size", [0, 0])
            caption = etree.SubElement(figure, "figcaption")
            caption.text = f"原始 PNG 預覽，{dimensions[0]} × {dimensions[1]} pixels"
        elif source.get("text"):
            content_heading = etree.SubElement(record, "h4")
            content_heading.text = "抽取內容"
            text_block = etree.SubElement(record, "pre", attrib={"class": "source-text"})
            text_block.text = source["text"]
    main.append(section)

    script = html.Element("script", attrib={"id": "source-evidence-script"})
    script.text = """
(() => {
  const records = Array.from(document.querySelectorAll('#source-records .source-record'));
  const input = document.getElementById('source-search');
  const counter = document.getElementById('source-count');
  const update = () => {
    const query = input.value.trim().toLocaleLowerCase();
    let visible = 0;
    for (const record of records) {
      const match = !query || record.textContent.toLocaleLowerCase().includes(query);
      record.hidden = !match;
      if (match) {
        visible += 1;
        if (query) record.open = true;
      }
    }
    counter.textContent = '顯示 ' + visible + ' / ' + records.length + ' 個來源';
  };
  input.addEventListener('input', update);
  document.getElementById('source-expand').addEventListener('click', () => {
    for (const record of records) if (!record.hidden) record.open = true;
  });
  document.getElementById('source-collapse').addEventListener('click', () => {
    for (const record of records) record.open = false;
  });
})();
"""
    bodies = root.xpath("//body")
    if bodies:
        bodies[0].append(script)
    return section


def patch_html(sources):
    root = html.fromstring(OLD_HTML.read_text(encoding="utf-8"))
    replace_html_text(root, HTML_REPLACEMENTS)
    titles = root.xpath("//title")
    if titles:
        titles[0].text = "好牧人 2.0 實作規劃圖解與完整來源索引（v1.1 修訂版）"

    mains = root.xpath("//main")
    if mains:
        banner = html.Element("section", attrib={"class": "panel revision-banner", "id": "revision-v11"})
        heading = etree.SubElement(banner, "h1")
        heading.text = "v1.1 修訂版"
        paragraph = etree.SubElement(banner, "p")
        paragraph.text = "本版校正會員綁定不得依姓名電話自動授權、奉獻核銷不得恢復雙人複核、現有產品專案的 Web 接線缺口，以及付款未知狀態與外部容量必須待核定等條件。文件只提供規劃，不授權開工或連線正式服務。"
        mains[0].insert(0, banner)

    add_complete_source_index(root, sources)
    result = html.tostring(root, encoding="unicode", method="html", doctype="<!doctype html>")
    OUT_HTML.write_text(result, encoding="utf-8")
    return result


def verify_sources(sources):
    if len(sources) != 80:
        raise ValueError(f"來源檔數錯誤：{len(sources)}")
    if sum(len(source.get("pages", [])) for source in sources) != 81:
        raise ValueError("Draw.io 頁面數不是 81")
    if sum(len(page.get("cells", [])) for source in sources for page in source.get("pages", [])) != 4888:
        raise ValueError("圖形節點數不是 4,888")
    if sum(source.get("ext") == ".png" for source in sources) != 49:
        raise ValueError("PNG 檔數不是 49")
    for source in sources:
        path = SOURCE_ROOT / Path(source["path"])
        if not path.is_file():
            raise FileNotFoundError(f"指定來源遺失：{source['id']} {source['path']}")
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        if digest != source["sha"]:
            raise ValueError(f"來源雜湊變更：{source['id']} {source['path']}")


def main():
    sources = json.loads(MANIFEST_PATH.read_text(encoding="utf-8"))
    verify_sources(sources)
    replacements = patch_docx(sources)
    patch_html(sources)
    print(json.dumps({
        "docx": str(OUT_DOCX),
        "html": str(OUT_HTML),
        "replacement_counts": replacements,
    }, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
