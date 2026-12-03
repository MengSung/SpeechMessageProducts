from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path
from xml.sax.saxutils import escape

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_CELL_VERTICAL_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Inches, Pt, RGBColor
from lxml import etree


REPO = Path(r"D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\1.0.2.0.ImpletementGoodShepherd2.0.worktree")
SOURCE_ROOT = Path(r"E:\電子書籍\音訊科技產品市場、競爭對手==分析研究\音訊產品市場功能需求分析\好牧人2.0市場研究與分析、設計、流程圖\好牧人2.0系統規劃、設計、流程圖\好牧人2.0實作")
TEMP_ROOT = Path(r"C:\Users\Administrator\AppData\Local\Temp\gs20plan-r1")
SOURCES_PATH = TEMP_ROOT / "sources.json"
OUT_DIR = REPO / "文件" / "規劃設計書" / "產品規劃書" / "好牧人2.0" / "好牧人2.0實作規劃書_修訂版_v1.1"
DOCX_PATH = OUT_DIR / "好牧人2.0實作落地規劃書_v1.1.docx"
HTML_PATH = OUT_DIR / "好牧人2.0實作規劃圖解與完整來源索引_v1.1.html"


def cell_shading(cell, color):
    properties = cell._tc.get_or_add_tcPr()
    shading = OxmlElement("w:shd")
    shading.set(qn("w:fill"), color)
    properties.append(shading)


def set_repeat_table_header(row):
    header = OxmlElement("w:tblHeader")
    header.set(qn("w:val"), "true")
    row._tr.get_or_add_trPr().append(header)


def set_table_borders(table):
    borders = OxmlElement("w:tblBorders")
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        border = OxmlElement(f"w:{edge}")
        border.set(qn("w:val"), "single")
        border.set(qn("w:sz"), "4")
        border.set(qn("w:space"), "0")
        border.set(qn("w:color"), "D5DFDB")
        borders.append(border)
    table._tbl.tblPr.append(borders)


def add_field(paragraph, instruction):
    field = OxmlElement("w:fldSimple")
    field.set(qn("w:instr"), instruction)
    run = OxmlElement("w:r")
    text = OxmlElement("w:t")
    text.text = "1"
    run.append(text)
    field.append(run)
    paragraph._p.append(field)


def set_cell_text(cell, value, font_size=8):
    cell.text = ""
    paragraph = cell.paragraphs[0]
    paragraph.paragraph_format.space_after = Pt(1)
    paragraph.paragraph_format.keep_together = True
    run = paragraph.add_run(str(value))
    run.font.name = "Microsoft JhengHei"
    run._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft JhengHei")
    run.font.size = Pt(font_size)
    cell.vertical_alignment = WD_CELL_VERTICAL_ALIGNMENT.TOP


def add_docx_table(document, headers, rows, widths=None, font_size=8):
    table = document.add_table(rows=1, cols=len(headers))
    table.style = "Normal Table"
    table.autofit = False
    set_table_borders(table)
    if widths:
        for column, width in zip(table.columns, widths):
            column.width = Inches(width)
    for index, header in enumerate(headers):
        cell = table.rows[0].cells[index]
        set_cell_text(cell, header, font_size + 0.4)
        cell_shading(cell, "244F46")
        for run in cell.paragraphs[0].runs:
            run.bold = True
            run.font.color.rgb = RGBColor(255, 255, 255)
    set_repeat_table_header(table.rows[0])
    for row_index, values in enumerate(rows):
        row = table.add_row()
        for index, value in enumerate(values):
            set_cell_text(row.cells[index], value, font_size)
            if widths:
                row.cells[index].width = Inches(widths[index])
            if row_index % 2:
                cell_shading(row.cells[index], "F1F6F4")
    document.add_paragraph().paragraph_format.space_after = Pt(1)
    return table


def add_docx_bullets(document, items):
    for item in items:
        paragraph = document.add_paragraph(style="List Bullet")
        paragraph.paragraph_format.space_after = Pt(3)
        paragraph.add_run(item)


def add_docx_numbered(document, items):
    for item in items:
        paragraph = document.add_paragraph(style="List Number")
        paragraph.paragraph_format.space_after = Pt(3)
        paragraph.add_run(item)


def setup_document():
    document = Document()
    section = document.sections[0]
    section.page_width = Inches(8.27)
    section.page_height = Inches(11.69)
    section.left_margin = Inches(0.72)
    section.right_margin = Inches(0.72)
    section.top_margin = Inches(0.72)
    section.bottom_margin = Inches(0.72)

    normal = document.styles["Normal"]
    normal.font.name = "Microsoft JhengHei"
    normal._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft JhengHei")
    normal.font.size = Pt(9.5)
    normal.paragraph_format.space_after = Pt(5)
    normal.paragraph_format.line_spacing = 1.12
    for style_name, size, color in (("Title", 25, "193D36"), ("Heading 1", 17, "193D36"), ("Heading 2", 13, "245F52"), ("Heading 3", 10.5, "315F56")):
        style = document.styles[style_name]
        style.font.name = "Microsoft JhengHei"
        style._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft JhengHei")
        style.font.size = Pt(size)
        style.font.color.rgb = RGBColor.from_string(color)
        style.font.bold = style_name != "Title" or True
        style.paragraph_format.keep_with_next = True

    header = section.header.paragraphs[0]
    header.alignment = WD_ALIGN_PARAGRAPH.RIGHT
    run = header.add_run("好牧人 2.0　實施規劃提案　|　v1.1")
    run.font.name = "Microsoft JhengHei"
    run.font.size = Pt(8)
    run.font.color.rgb = RGBColor(86, 110, 103)

    footer = section.footer.paragraphs[0]
    footer.alignment = WD_ALIGN_PARAGRAPH.CENTER
    footer.add_run("內部規劃文件　|　")
    add_field(footer, "PAGE")
    footer.add_run(" / ")
    add_field(footer, "NUMPAGES")
    for run in footer.runs:
        run.font.name = "Microsoft JhengHei"
        run.font.size = Pt(8)
        run.font.color.rgb = RGBColor(86, 110, 103)

    update = OxmlElement("w:updateFields")
    update.set(qn("w:val"), "true")
    document.settings._element.append(update)
    return document


def heading(document, title, level=1):
    paragraph = document.add_heading(title, level=level)
    paragraph.paragraph_format.keep_with_next = True
    return paragraph


def paragraph(document, text, style=None):
    result = document.add_paragraph(text, style=style)
    result.paragraph_format.widow_control = True
    return result


def figure(document, source, caption, width=6.2):
    asset = TEMP_ROOT / source["img"]
    if not asset.is_file():
        return
    p = document.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.add_run().add_picture(str(asset), width=Inches(width))
    caption_p = document.add_paragraph(caption)
    caption_p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    caption_p.paragraph_format.keep_with_next = False
    for run in caption_p.runs:
        run.font.size = Pt(8)
        run.font.italic = True
        run.font.color.rgb = RGBColor(75, 98, 91)


DECISIONS = [
    ("D-01", "官方帳號與 Channel 拓樸", "早期來源採單一 OA，後續 Channel 池來源採音訊科技申請 OA 加多個好牧人 Channel。", "產品負責人與營運", "核准前只做抽象介面與模擬，不配置正式 Channel。容量、費用和故障隔離方案不可先寫死。"),
    ("D-02", "會員身份與多教會模型", "來源對 Contact 唯一範圍有全域 UserId 與教會＋UserId 兩種說法。", "產品負責人與資料治理", "以 Dataverse Contact 的穩定 ID 作正式資料列身份。跨教會 membership、目前教會選擇、重綁及撤銷須先畫狀態圖。"),
    ("D-03", "管理員申請人驗證", "來源將申請者 LIFF 身份直接設為預設管理員，但沒有足夠的教會代表資格證據流程。", "產品負責人與營運", "管理權限須待人工核驗教會代表資格及可稽核核准後生效；建立/找回/撤權流程需先定義。"),
    ("D-04", "會員註冊的審核次序", "S03 要教會審核後綁定，S51 的會友流程可能在配對後直接綁定或建 Contact。", "產品負責人與教會管理代表", "採邀請碼優先及人工送審；姓名電話僅查候選，不自動授權。核准前不得發布正式會員關係。"),
    ("D-05", "Rich Menu 矩陣與容量", "來源出現每教會 3、5、8、12 張等不同版本，平台容量/速率亦有多組數字。", "產品負責人、LINE 帳戶管理者", "以實際帳戶文件與可重複測試核定；選單總數、速率、換版暫存和 alias 預算全部設定化。"),
    ("D-06", "永豐付款及綁卡能力", "來源同時含試用綁卡、定期定額、延後請款和背景扣款提案，並把若干能力列為需向永豐確認。", "財務負責人、永豐窗口", "只用 Fake Provider 建狀態機。書面規格、錯誤碼、查詢能力、Token 期限/刪除責任未核定前不收真卡資料。"),
    ("D-07", "方案、費率與成本分攤", "訊息點數和 LINE 方案價格均為提案，單一 OA 成本模型與 Channel 池互相矛盾。", "產品負責人與財務", "以帳戶級供應商實際用量分開計量，再由核准價目與分攤規則計費。不得用舊文件價格做承諾。"),
    ("D-08", "排程與通知唯一 owner", "來源提到 D365 流程、整合服務排程及推播閘道，容易重複通知。", "架構負責人與營運", "每個可到期事件使用穩定冪等鍵及唯一排程 owner；PushGateway 為唯一 LINE 出口。具體 owner 要在整合設計決定。"),
    ("D-09", "個資保存、刪除及匿名化", "來源列 30 天草稿/名額保留及帳務資料清理，但沒有完整核准的跨資料政策。", "資料治理與法務", "用途、法定保存、可刪資料、匿名化、備份到期和稽核留存先形成資料表，再核定保留規則。"),
    ("D-10", "服事排班與差勤", "S01 列有服事模組 17–23，但指定實作資料夾沒有完整流程來源；差勤 S77–S79 是 v0.1 草案且含法規值。", "產品負責人、教會營運與法務", "差勤不進首波。服事排班須補齊來源並核定；法規數值經法律審查後才進規格。"),
    ("D-11", "問卷匿名與回報門檻", "來源提出匿名評分及至少 5 份才顯示，但沒有時間/分群重識別和差分查詢控制。", "資料治理、牧養負責人", "先完成威脅模型、最小群組與查詢組合限制；最低樣本數只是其中一項，未審查前不公開分群報表。"),
    ("D-12", "本計畫開工、測試及 Pilot 授權", "使用者明確限制尚未核准新的工作包及正式環境。", "使用者核准", "本文件是規劃提案，不構成開工、Pilot、實機或正式環境授權。每個外部整合測試按當次批准的環境與資料範圍執行。"),
]


MODULES = [
    ("00", "系統總覽與帳戶拓樸", "租戶/Channel/Provider/資料流、版本來源與系統責任界線。", "Channel 池模型、跨教會會員和資料責任。", "D-01、D-02", "S01、S02、S51、S76"),
    ("01", "會友註冊與綁定", "邀請碼、草稿、候選查詢、審核、核准、撤銷與重綁。", "權威 Contact ID、一次性邀請碼、並行重放/撤銷。", "D-02、D-04", "S03、S51、S76"),
    ("02", "教會識別與品牌化發送", "Channel 到租戶解析、Webhook、品牌素材和發送來源。", "伺服器驗簽/去重、租戶路由、單一 PushGateway。", "D-01、D-08", "S04、S51、S76"),
    ("03", "出席簽到與聚會回報", "掃碼簽到、補登、聚會回報和代禱。", "(Contact ID, meeting ID, period) 唯一性；週期由伺服器時區計算。", "週次/補登界線待核", "S05"),
    ("04", "課程管理與報名", "課程、報名、付款/審核狀態及取消。", "報名與付款狀態分離，重送不重複報名。", "狀態轉移/候補規則待核", "S06"),
    ("05", "奉獻與收費", "奉獻資料、付款結果與核銷。", "一位具權限財務人員核銷、完整異動軌跡，不得有雙人複核設定。", "付款通道獨立決策", "S07"),
    ("06", "Rich Menu、我的通知及佈告欄", "角色狀態選單、素材、alias、通知及可選佈告欄。", "矩陣/容量待核；異常時保留已發布版本；通知走唯一閘道。", "D-05、D-08", "S08–S19"),
    ("07", "週報統計", "小組每週回報和出席彙總。", "預建但未回報仍是未知；不得映射成出席或缺席。", "統計分母待產品核定", "S20"),
    ("08", "牧養關懷、自助客服與問卷", "關懷提醒、未知週報、FAQ、自助問卷。", "匿名欄位最小化、時間降精度、差分攻擊限制、送出成功才計次。", "D-11；門檻待核", "S21–S23"),
    ("09", "生日與紀念日祝福", "同意、職分/權限、頻率上限、到期提醒。", "同意與偏好變更可即時生效；時區一致。", "頻率上限待決", "S24"),
    ("10", "教會設定與匯入素材", "教會資訊、Logo、選單配置和設定版控。", "角色與租戶 scope 伺服器驗證；發佈完整候選後原子切換。", "表單及欄位範圍待核", "S25–S42"),
    ("11", "權限管理", "角色、權限、敏感操作與委派。", "預設拒絕、最小權限；D365 管理角色不授予 LINE/LIFF 使用者。", "角色矩陣待核", "S43"),
    ("12", "教會申請、審核及 Channel 名額", "申請、核准、試用/付費選項、名額配置與釋放。", "人工核實代表資格；名額以持久化唯一鍵與原子交易分配；清理可重入。", "D-01、D-03、D-06", "S44–S52"),
    ("13", "月結帳務、付款與電子發票", "週期帳務、付款結果、對帳、收據/發票共通層呼叫。", "未知結果權威查詢原訂單；禁止重建/重扣；發票遵循既定測試平台邊界。", "D-06、D-07", "S53–S55、S80"),
    ("14", "資料匯入", "檔案驗證、預覽、候選配對、整批驗證和發布。", "只有權威來源 ID 才允許更新；無 ID 項目進人工對照，不依姓名/電話合併。", "財務資料匯入 deferred", "S56"),
    ("15", "訊息額度與成本控制", "預扣、用量結算、告警、方案/帳戶容量和故障熔斷。", "分清平台實際用量與教會內部點數；Channel 級隔離，不以單租戶事故全域熔斷。", "D-01、D-07", "S57"),
    ("16", "教會行事曆", "活動、提醒、重複事件及通知。", "單一排程 owner、時間區與夏令時間明確、取消可撤銷工作。", "提醒時間待核", "S58"),
    ("17–23", "服事排班", "服務人員排班、確認與提醒。", "來源不足，先補流程/權限/替班/取消與升級規則。", "D-10 deferred", "S01、S58、S78–S79 部分"),
    ("24", "場地與資源借用", "可用時段、暫留、簽核、核准建事件及取消釋放。", "同一資源時段以資料庫約束防重疊；暫留到期重讀狀態再釋放。", "簽核期限待核", "S59"),
    ("25–27", "其他延伸模組", "索引中可見公告/代註冊等需求片段。", "指定資料夾缺獨立流程；未以推論補成定稿需求。", "補源後再排期", "S01 的局部索引"),
    ("差勤", "同工差勤管理", "請假、差旅、代理和簽核的草案流程。", "保留版本化假別模板；法規值須法律核定；超時不得自動核准。", "D-10 deferred", "S77–S79"),
]


WORK_PACKAGES = [
    ("G0", "決策與來源凍結", "D-01 至 D-12 建立核准記錄；來源缺口分級；確定首波範圍。", "全部決策有 owner、核准者、依據、日期和撤回方式；未解項目有明確 deferred 邊界。", "不需要連線正式服務。"),
    ("G0-1", "產品專案接線盤點", "核對 Core/Hosting/Web/API、DI、route、handler、測試、生命週期和方案參考。", "輸出 capability-to-endpoint 矩陣、缺口/重複能力清單、最小引用變更和重估。", "規劃估算 5–8 工程人日，低信心。"),
    ("G1", "租戶、Channel 與身份底座", "確定 Channel/Church/Contact 關係、伺服器端 scope、邀請碼原子兌換與撤銷。", "A/B 並行隔離；跨租戶拒絕；同名異 ID 保留；重複正式 ID fail closed。", "依賴 D-01 至 D-04。"),
    ("G2", "Webhook、管理與選單", "驗簽/事件去重/handler 註冊、管理員人工核驗、Menu candidate publish。", "無效簽章拒絕；重送冪等；部署無設定時 fail closed；發佈失敗保留舊版。", "容量/速率以核准帳戶資料驗證。"),
    ("G3", "日常會友工作流", "註冊、簽到、週報、課程、奉獻紀錄、關懷及祝福分模組接入。", "每模組狀態轉移有正反例、重試、取消、權限、相同姓名異 ID、重複 ID 測試。", "先選核心試點切片，避免一次全量接通。"),
    ("G4", "排程、借用、匯入與訊息控制", "單一排程 owner、資源時段約束、受控匯入候選發布、Channel 用量控制。", "到期工作在狀態變更後不執行；匯入部分錯誤不發布；帳戶限額依租戶切面隔離。", "服事排班與差勤未補源前不納入。"),
    ("G5", "帳務 Fake Provider 與對帳", "模擬授權、成功、明確拒絕、未知/逾時、查詢恢復及帳務對帳。", "只有驗簽且關聯相符的已知拒絕可定為失敗；未知保持待查並沿用同一商戶訂單號。", "永豐書面確認前無真卡、真扣款。"),
    ("G6", "整合驗收與操作準備", "跨模組回歸、併發/資源 drain、監控、告警、備份回復演練與部署手冊。", "權限、隔離、重複列、付款、重播、取消及停止的驗收證據歸檔；已核准測試邊界內完成。", "不表示正式環境已核准。"),
    ("G7", "受控試點與擴大", "先限定核准測試租戶，再由使用者另行核准試點名單和外部服務。", "每波由指標與錯誤預算決定是否擴大；可回復且資料一致。", "規模、波次、日期全部待決。"),
]


ACCEPTANCE = [
    ("SEC-01", "跨租戶請求", "Tenant A 以 query/body/URL 改傳 Tenant B ID；Tenant A/B 併發交錯。", "伺服器 scope 先授權；B 資料不查、不回、不寫日誌/快取；無資料的拒絕回應；租約歸零。"),
    ("ID-01", "正式列身份", "不同資料列欄位完全同名；再注入同一權威 ID 重複兩次。", "不同 ID 均保留；重複/缺失 ID 在發布前整批拒絕並可診斷。"),
    ("PUB-01", "原子發布", "第二筆映射、授權、唯一鍵或儲存故障；明確重試。", "操作候選不對外可見；失敗不發布部分集合；修復後重試收斂至一份完整 snapshot。"),
    ("INV-01", "邀請兌換", "兩個請求同時兌換同一邀請碼、過期碼、跨教會碼和撤銷競態。", "只有一個原子勝出；所有越界拒絕；撤銷/核准留下可追溯稽核，無多重綁定。"),
    ("PAY-01", "付款結果分類", "簽章錯、訂單/金額不符、欄位缺失、網路逾時、未知、明確拒絕、成功重送。", "模糊/不完整/驗簽失敗均不判失敗；只有關聯且驗簽成功的明確拒絕可失敗；成功回呼冪等。"),
    ("PAY-02", "未知付款恢復", "建立訂單後 response timeout，並模擬供應商已扣款但回覆遺失。", "用同一商戶訂單號權威查詢；查清前無新訂單、無重扣、無提示再付款；保留原始狀態描述。"),
    ("RES-01", "資源生命週期", "取消、host stop、SDK/HTTP fault、逾時、重試和 callback 併發。", "queue、lease、stream、registration、transport 皆由單一 owner 收尾；drain 後計數回到核定基線。"),
    ("WEB-01", "Webhook 重播", "重複 webhookEventId、同內容新 ID、無效簽章、下游失敗。", "依核定事件身份去重；簽章錯拒絕；先可靠接收再排工作；失敗可診斷重試且不跨租戶。"),
    ("MENU-01", "選單換版", "上傳中故障、供應商容量拒絕、alias 衝突、切換中止。", "先完整候選驗證；任何階段失敗保留舊版；不得超過實際帳戶限制；部署/回滾有 owner。"),
    ("TIME-01", "期限工作", "時鐘推進、時區邊界、實體已撤銷/版本變更、同鍵重跑。", "事件冪等；觸發時重讀權威狀態；過期/版本不同不執行錯誤動作。"),
    ("IMP-01", "資料匯入", "無來源 ID、衝突 ID、姓名/電話相同、檔案中段錯誤、取消。", "無 ID 不更新/合併；同名異 ID 保留；衝突整批不發布；原始檔保留依核定政策過期。"),
    ("PRV-01", "匿名問卷", "最小分群、精確時間戳關聯、重複交叉篩選與差分查詢。", "未通過重識別審查不發布；最小樣本數、時間降精度和查詢組合限制皆實際驗證。"),
    ("OPS-01", "部署與回復", "錯誤設定、部署中斷、健康檢查失敗和回復演練。", "ready 只接受核准來源；變更先驗證相容性；回復後 schema、佇列、帳務與外部狀態可對帳。"),
]


def add_cover(document):
    for _ in range(3):
        document.add_paragraph()
    p = document.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = p.add_run("好牧人 2.0")
    run.bold = True
    run.font.name = "Microsoft JhengHei"
    run.font.size = Pt(31)
    run.font.color.rgb = RGBColor(25, 61, 54)
    p = document.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = p.add_run("實作落地規劃書")
    run.font.name = "Microsoft JhengHei"
    run.font.size = Pt(22)
    run.font.color.rgb = RGBColor(36, 95, 82)
    p = document.add_paragraph("全來源研究、工程接線、驗收及分期提案 v1.1")
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.space_after = Pt(24)
    p = document.add_paragraph("2026 年 12 月 3 日　Asia/Taipei (UTC+08:00)")
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    paragraph(document, "狀態　待核定的規劃提案。本文不授權開工、試點或連接正式外部服務。")
    paragraph(document, "研究基礎　指定來源資料夾 80 個檔案、目前工作樹靜態檢視、專案永久工程規則。來源識別碼 S01–S80 在本文與配套 HTML 中共用。")
    paragraph(document, "用途　供產品、工程、營運、財務、資料治理及使用者決策。所有估算、容量和供應商行為均須按本文的證據標籤判讀。")
    document.add_page_break()


def build_docx(sources):
    document = setup_document()
    add_cover(document)

    heading(document, "閱讀導覽與證據標籤")
    paragraph(document, "本文件把需求來源、目前程式證據和實作建議分開。來源有圖頁或文字不等於已核准需求；程式存在不等於已接入或驗收。涉及正式環境的事項均以當次核准為前提。")
    add_docx_table(document, ["標籤", "定義", "可以支持的結論"], [
        ("來源明載", "指定資料夾中可定位的檔案、圖頁、節點或表格。", "只證明來源提出該流程/數值，不能證明其核准或仍有效。"),
        ("工作樹靜態盤點", "2026-12-03 對目前方案、專案引用、註冊與測試檔的唯讀檢查。", "只證明檔案結構與註冊程式存在；未代表本回合建置、測試或外部實機通過。"),
        ("規劃建議", "為使工作可驗收、具隔離及復原能力所提出的工程設計。", "須由相應產品/資料/營運負責角色核定後才轉成需求。"),
        ("待外部驗證", "需要供應商文件、帳戶限制、法律或測試環境才能判定。", "核實前只能用 Fake、離線合成或明確停用路徑。"),
    ], [1.2, 2.8, 2.8], 8)

    toc_heading = document.add_paragraph("目錄")
    toc_heading.paragraph_format.keep_with_next = True
    for run in toc_heading.runs:
        run.bold = True
        run.font.name = "Microsoft JhengHei"
        run._element.rPr.rFonts.set(qn("w:eastAsia"), "Microsoft JhengHei")
        run.font.size = Pt(16)
        run.font.color.rgb = RGBColor(25, 61, 54)
    toc = OxmlElement("w:fldSimple")
    toc.set(qn("w:instr"), 'TOC \\o "1-3" \\h \\z \\u')
    document.paragraphs[-1]._p.addnext(toc)
    document.add_page_break()

    heading(document, "1. 決策摘要")
    paragraph(document, "建議先完成決策與產品接線盤點，再依租戶隔離、身份授權、訊息入口、日常流程、帳務和操作驗收逐步形成可交付切片。現有 GoodShepherd Core、Hosting、GoodShepherd2 Web 及測試專案已存在並列入方案，但 Web 尚未引用 Core/Hosting，產品能力接線仍需查明。")
    paragraph(document, "本計畫的先決條件是核定 Channel 拓樸、跨教會會員模型、教會管理員資格驗證、邀請/審核狀態、選單容量來源、永豐結果查詢能力及資料保留政策。未完成的決策不阻止建立 Fake Provider、離線合同和靜態盤點，但阻止真實付款、真實身份授權、正式 Channel 發佈或資料清理。")
    add_docx_table(document, ["目前可確認", "本文件建議", "需另行核准/驗證"], [
        ("64 個專案列於 SpeechMessageProducts.sln；GoodShepherd Core/Hosting/Web 與三個測試專案存在。", "新增 G0-1 逐端點接線矩陣，避免重建現有專案並揭露 Web 不可達能力。", "新增/修改產品功能、測試環境連線、試點及正式服務連線。"),
        ("Web 註冊有 Foundation、Channels、Scheduling、LIFF、Assets、Observability、Approvals。", "先以伺服器端權限與租戶 scope 建立唯一身份界線，再開放功能路由。", "F12 邀請實際入口、付款入口、外部 webhook 真實運作。"),
        ("已有局部合成測試覆蓋 A/B 隔離、部分穩定 ID 和生命週期 drain。", "把相同契約擴成每個發布集合/操作的驗收矩陣。", "本回合未重跑測試、未做資料庫/Dataverse/LINE/永豐/財政部實機驗收。"),
    ], [2.15, 2.25, 2.4], 7.7)

    heading(document, "2. 研究範圍與方法")
    paragraph(document, f"指定目錄固定清冊為 {len(sources)} 個實體檔案，其中 {sum(bool(s.get('pages')) for s in sources)} 份 Draw.io、{sum(len(s.get('pages', [])) for s in sources)} 個圖頁、{sum(len(p.get('cells', [])) for s in sources for p in s.get('pages', [])):,} 個圖形/連線節點，以及 {sum(s.get('ext') == '.png' for s in sources)} 張 PNG。來源路徑、位元組數、SHA-256 和圖頁名附於附錄。")
    paragraph(document, "研究包括逐檔位元組雜湊、Word/HTML/MHTML/JSON/Python 文字抽取、Draw.io 全圖頁文字和連線端點，以及圖像縮圖。相同 SHA-256 的檔案仍各自保留來源位置。HTML 索引內的 Draw.io 結構摘錄保留節點文字與來源/目標端點，但不代替原始畫布幾何、顏色和排版；需要核對版面時應以 S 編號開啟原始檔。")
    paragraph(document, "證據界線：本回合做的是規劃研究與工作樹靜態檢視。Gemini 分析後端連續回報不可用/權限錯誤，雙模型分析未完成；Claude 內容僅作交叉閱讀線索且本身聲明未逐頁檢視全部來源。本文不以其結論取代逐檔索引及本回合靜態核對，也不宣稱完整雙模型審查。")

    heading(document, "3. 目前程式與整合基線")
    add_docx_table(document, ["層級", "已由靜態檔案確認", "尚未證明"], [
        ("方案", "SpeechMessageProducts.sln 列有 64 個專案，GoodShepherd Core、Hosting、GoodShepherd2 Web 及各自測試專案已存在。", "功能完整度、部署成功與任何外部實機完成。"),
        ("Core", "包含 Attendance、WeeklyReports、Lessons、Appointments、QrCodes、Care、Fees、Members、Messaging、Notifications、Settings、Offerings、Localization、Outbound、Rules。", "所有服務已從 Web/Host 呼叫或對應所有來源流程。"),
        ("Hosting", "有 Webhooks、QrImages、Payments 等產品 Hosting 程式。", "Web 專案目前沒有 ProjectReference 到 GoodShepherd.Core / GoodShepherd.Hosting。"),
        ("Web 組合根", "可見 Foundation、Channels、Scheduling、LIFF、Assets、Observability、Approvals 註冊。初始 Webhook handler/缺驗簽器採拒絕路徑；F9 handler 依完整 F3 Channel 設定替換。", "Program 提及 F12 不代表邀請路由已註冊；產品付款、Webhook provider 與資料來源沒有端到端接線證據。"),
        ("測試", "存在三個 GoodShepherd 測試專案，並有特定 LIFF A/B 隔離、排程 scope、名額/費用 profile、QR 發布和 drain 的合成測試。", "測試未於本回合執行；合成測試不代表所有 UI/API、SQL/Dataverse 或供應商行為已驗收。"),
    ], [1.0, 3.2, 2.6], 7.5)
    paragraph(document, "G0-1 需要對每項來源功能記錄：現有型別/介面、呼叫端、Web route/handler、DI lifetime、資料 client/租戶 scope、外部 transport、取消/逾時/重試、測試檔、缺口和待決依賴。不得只依資料夾或測試檔數宣稱完成。")

    heading(document, "4. 需求衝突與架構決策")
    paragraph(document, "以下決策會改變資料模型、外部帳戶成本或授權邊界。未核准前保留可測的抽象介面與 Fake 行為，不將來源中的任一候選數字升格成設定預設。")
    add_docx_table(document, ["ID", "決策", "衝突/問題", "決策角色", "安全基線"], DECISIONS, [0.55, 1.35, 2.1, 1.0, 1.8], 7.1)

    heading(document, "5. 建議目標架構")
    paragraph(document, "架構分為入口與身分解析、產品能力、共用工作/外部介接、權威資料和營運控制五個邊界。任何請求先由伺服器驗證 Channel、已驗簽 actor、租戶和授權，再建立 operation-scoped context；不得讓 request/session/credential 留在 singleton、背景任務或跨租戶快取。")
    add_docx_table(document, ["邊界", "責任", "重要契約"], [
        ("LINE Webhook / LIFF", "驗證簽章或 ID Token，解析 Channel/user，固定請求身份和 trace。", "未驗證值不得做租戶/Contact 權威；webhook 先驗簽及去重，再可靠接收；拒絕路徑不讀跨租戶資料。"),
        ("GoodShepherd2 Web composition", "路由/handler/授權、DI、health/readiness、host lifecycle。", "條件式 handler 只有完整安全設定時註冊；缺依賴時 fail closed。G0-1 定義 Core/Hosting 引用和單一 owner。"),
        ("產品 Core", "純領域規則、狀態轉移、輸入驗證、穩定身份和候選發布驗證。", "不保存 HttpContext/session/credential；每項正式列需權威 ID；候選完整驗證成功才發布。"),
        ("Hosting / worker", "Dataverse/LINE/payment adapters、排程及可停止背景工作。", "租戶 scope 每次操作重新取得；取消/逾時 drain；stream/lease/queue 明確 owner、上限與 Dispose。"),
        ("PushGateway", "唯一 LINE 推播出口，檢查 tenant/channel、政策、點數、頻率與冪等鍵。", "沒有旁路 direct push；帳戶實際限制需最新文件/測試；通道事故不擴大影響其他租戶。"),
        ("Payments / Invoice", "供應商無關狀態機、簽章分類、權威查詢、對帳與發票共通層呼叫。", "一次業務意圖唯一 server order/idempotency key；未知先查原單；不得從 timeout 推導失敗。"),
        ("Dataverse / authoritative store", "教會、會員、帳單、用量和作業記錄的唯一身份來源。", "唯一鍵由資料庫約束保護；多步發布用 transaction/狀態機/補償；不能只靠 process-local lock。"),
    ], [1.25, 2.45, 2.45], 7.2)
    heading(document, "5.1 一筆請求的信任與資料流", 2)
    add_docx_numbered(document, [
        "入口驗簽/驗 ID Token，檢查 timestamp、audience、issuer、nonce/重播政策，抽取不可變的 actor 與 Channel context。",
        "以 server-owned Channel 設定解析 tenant 和當前 membership；客戶端 church_code 僅為查找提示，不是權限。",
        "先完成授權與資料 scope 驗證，再呼叫該 operation 的 repository/client；tenant/contact/channel key 必須在整個查詢和快取鍵中一致。",
        "在操作區域內建立 candidate 結果，檢查權威列 ID 缺漏/重複、引用完整、版本和業務不變式。",
        "只有整個 candidate 驗證成功後才以原子方式提交/發布；輸出為 detached immutable/request-owned values。",
        "Push、付款、匯入和排程等副作用用持久化冪等鍵；未知結果先查權威狀態，並留下安全且不含機密的診斷。",
    ])

    heading(document, "6. 端到端業務流程")
    heading(document, "6.1 教會申請與名額", 2)
    paragraph(document, "申請草稿 → 代表資格核驗 → 人工核准 → 付款/試用方案依已核定流程 → 以原子交易取得可用名額 → 建立/連結 Channel 資源 → 驗證外部與本地資源數 → 啟用。若任一步狀態未知，保留申請和名額於可恢復狀態，不做猜測式釋放。停止/取消先進入可重入清理狀態，核對 alias、選單、user link 和帳務後才釋放名額。來源的 50×20、30 天、1,000/272 等全為候選或來源示例，非核定限制。")
    heading(document, "6.2 會員註冊與綁定", 2)
    paragraph(document, "LIFF 受信任身份 + 有效一次性邀請碼 → server-side 驗邀請 scope、expiry、用途和單次兌換 → 綁定權威 Contact ID → 記錄核准 actor、來源和撤銷方式 → 根據當前 church context 配置選單。無邀請碼或候選不唯一時送審。姓名/電話可協助人工搜尋，但不得自動授權、更新、合併或用作列 identity。")
    heading(document, "6.3 日常功能與統計", 2)
    paragraph(document, "Attendance 唯一鍵以權威 Contact、聚會和伺服器推導的服務週期組成。週報預建列狀態保留「未回報/未知」，統計時不得把未知當缺席或出席。課程報名、繳費和核准分開表示，不以付款回呼重複建立報名。奉獻紀錄需保留建立者/核銷者及異動軌跡；核銷由一位合格財務人員處理，系統無雙人複核開關。")
    heading(document, "6.4 通知、行事曆與資源借用", 2)
    paragraph(document, "每個領域事件只有一個到期工作 owner，事件鍵至少包含 tenant、entity identity、event type、generation/version。觸發時重讀實體狀態，已撤銷、已處理或版本變更則安全略過。所有 LINE 發送經 PushGateway。場地借用在送出與核准兩次檢查重疊，暫留由具唯一 owner 的工作到期釋放；並以資料庫限制保護跨程序併發。")
    heading(document, "6.5 月結與付款", 2)
    paragraph(document, "計費、請款、授權、扣款、退款、對帳、方案額度與電子發票是可關聯但彼此獨立的狀態機。只有驗簽成功、訂單/金額/幣別關聯相符、供應商明確拒絕且回傳已知拒絕碼才分類失敗。欄位缺失、格式錯誤、無法驗簽、網路錯誤、timeout 和查詢暫不可用均為未知。未知先用同一 server order number 權威查詢，查清前不得新建訂單、重送扣款或提示使用者再付款。")

    heading(document, "7. 模組工作規格")
    paragraph(document, "此矩陣按來源可見內容界定規劃邊界；具體欄位、狀態與數字仍以待核決策為準。S 編號可在 HTML 索引展開全文節點及原始圖片。")
    add_docx_table(document, ["編號", "模組", "範圍", "不可破壞的規則", "待決/依賴", "來源"], MODULES, [0.55, 1.1, 1.45, 1.75, 1.2, 0.75], 6.8)
    heading(document, "7.1 視覺來源參考", 2)
    for source_id, caption in (("S44", "申請/試用選單素材。圖片僅展示來源設計，不證明卡片流程或金流能力已核准。"), ("S45", "審核通過後的選單示意。此候選介面不代表啟用次序已定案。"), ("S60", "Rich Menu 設計候選之一。張數、alias、功能入口及容量均待決。"), ("S69", "另一套 Rich Menu 整體示意。此圖與 S60 為候選設計，不能把視覺樣式當作定案矩陣。"), ("S53", "帳務佈告欄來源圖。金額、付款狀態和通知行為須遵循核准的帳務/付款狀態機。")):
        source = next(item for item in sources if item["id"] == source_id)
        figure(document, source, f"{source_id}　{caption}", width=5.8)

    heading(document, "8. 工作包、相依與完成定義")
    paragraph(document, "G 階段為依賴順序，不是日期承諾。只有 G0 完成並由使用者明確核准特定工作包後才開工。各 package 的程式變更、測試證據、設定/部署和回復材料應在同一工作包驗收。")
    add_docx_table(document, ["包", "名稱", "主要工作與入口", "驗收出口", "限制/估算"], WORK_PACKAGES, [0.55, 1.18, 2.05, 2.15, 1.0], 7)
    heading(document, "8.1 依賴與並行原則", 2)
    add_docx_bullets(document, [
        "G0 決策和 G0-1 接線盤點先完成，G1 的 tenant/identity contract 才能凍結。",
        "G1 的權威 scope/identity 先於任何產品頁面、批次、排程或推播整合。",
        "G2 先證明驗簽、去重、server-side tenant resolution 和 handler registration，再打開模組 route。",
        "G3 各業務模組可在 Core 規則成熟後分包，但共用資料鍵、交易和通知 owner 需先通過架構審查。",
        "G4 借用/匯入/週期排程依賴穩定唯一 ID、原子發布與取消/drain 契約。",
        "G5 支付只在 Fake Provider 通過狀態機、同單查詢和重複請求案例後才進受控測試環境。",
        "服事排班及差勤缺來源或法律審查，先標為 deferred，不用工時猜測補規格。",
    ])

    heading(document, "9. 驗收、測試與效能")
    paragraph(document, "所有跨使用者/租戶、付款、穩定列 identity、候選發布和 resource lifecycle 規則都是 release gate。合成測試應明確記錄替身依賴、故障注入與決定性斷言；無法從 Fake 證明的外部行為另列受限測試環境。")
    add_docx_table(document, ["案例", "契約", "故障/併發注入", "決定性通過條件"], ACCEPTANCE, [0.72, 1.25, 2.15, 2.5], 7.1)
    heading(document, "9.1 建置、測試與效能驗收門", 2)
    add_docx_bullets(document, [
        "先跑受影響專案的 format/lint、建置、單元與整合測試，再跑方案範圍適用的回歸。失敗須保留日誌與可重現命令。",
        "對 server path 的併發 A/B 測試證明 context、cache、query、response、error 和 diagnostics 不串值。",
        "用有界佇列、固定測試資料集和明確 baseline 量 throughput、p95/p99、allocation、retained bytes、活躍 leases 和資源回收；未有基線前不宣稱效能提升。",
        "對背景 worker、定時器、listener、connection、stream、registration 測試正常停止、取消、timeout、fault 和重啟；drain 後 owner counter 回零/核定基線。",
        "壓測資料必須是假資料且 tenant-scoped；測試日誌不得含 token、credential、付款資料或不必要個資。",
    ])

    heading(document, "10. 資料治理、隱私與記錄")
    add_docx_table(document, ["主題", "規劃要求", "決策/驗收"], [
        ("正式資料列身份", "每種可重複資料以 authoritative database ID/alternate key 識別；name/phone/label/index 不作 identity。", "同名異 ID 保留；重複 ID fail closed；唯一性由儲存層約束。"),
        ("邀請與帳號關聯", "邀請碼高熵、短期、單次、具 scope；保存雜湊或可撤銷衍生值；兌換需原子更新。", "建立、核准、綁定、撤銷、重送具 actor/時間/原因稽核。"),
        ("資料保留", "草稿、名額、付款、匯入原檔、日誌、匿名結果和備份分別列目的/保留期/刪除 owner。", "沒有已核准 policy 前，不執行不可逆刪除/匿名化；任何暫存有界、有期限及清理監控。"),
        ("問卷匿名", "匿名 answer 與參與/求助流程分離；避免精確 timestamp 和細粒度分群；限制交叉查詢差分。", "至少樣本數本身不是匿名證明；發布前通過資料治理重識別審查。"),
        ("安全日誌", "僅記產品/operation、穩定 incident ID、UTC、exception type、route 和必要狀態。", "不得記錄 access token、BindToken、PayToken、卡號、CVV、OTP、cookie、秘密或完整 request body。"),
        ("例外通知", "真正未處理/功能失敗走共用 notifier；正常取消、client disconnect 和成功恢復重試不通知。", "遵守日誌 flush 順序、固定 payload、佇列上限、drain 和 Dispose 的永久契約。"),
    ], [1.2, 3.3, 2.0], 7.3)

    heading(document, "11. 部署、恢復與營運")
    add_docx_table(document, ["階段", "必要控制", "回復/停止條件"], [
        ("開發與 CI", "假資料；測試不使用真實租戶；每個新 csproj 同一步加入 solution；schema/companion/spec 更新。", "不通過隔離、列 ID、付款或 lifecycle gate 不合併/不部署。"),
        ("部署前", "核對核准的環境、feature flag、資料遷移向前/向後相容、secret source、health/readiness。", "配置不完整、endpoint/簽章錯誤、migration 不可逆且無備份時停止。"),
        ("受控測試環境", "逐項授權外部連線目標與測試資料；速率/成本限額；所有交易可對帳。", "任何未知付款、租戶串資料、重複列或資源不歸零即停止擴大。"),
        ("試點決策", "使用者另核名單、日期、服務、資料範圍、支援 owner 和退出條件。", "告警率、錯誤預算、對帳或 drain 失敗時暫停寫入/新增租戶並執行回復。"),
        ("正式啟用", "需獨立書面授權；核准清單、資料保留、on-call、供應商窗口、備份和演練完成。", "本文件不構成任何正式啟用授權。"),
    ], [1.3, 3.2, 2.0], 7.4)
    heading(document, "11.1 需監控的指標", 2)
    add_docx_bullets(document, [
        "Webhook 驗簽拒絕、重放命中、處理延遲、dead-letter 數和租戶維度分布。",
        "每個 tenant/channel 的推播預扣、供應商實際用量、退回、429、熔斷狀態和成本。",
        "付款狀態未知數、同單查詢等待時間、帳單對帳差異、重送/重播衝突。",
        "匯入/批次 candidate 數、拒絕原因、發布版本和可恢復清理狀態。",
        "背景 queue 深度/最老等待、active lease/stream/request、取消/timeout、停止 drain 時間及 Dispose 完成。",
        "不以完整 Contact ID、LINE userId、電話或付款資料作 metric label。",
    ])

    heading(document, "12. 粗估方式與重估資料")
    paragraph(document, "本回合沒有可用的 GoodShepherd2 端到端完成率、團隊速度、環境佈建或供應商回覆時間資料，因此不採固定日曆週或試點日期。G0-1 可暫以 5–8 工程人日預留作為接線盤點級估算，信心低，另需同儕審查/驗收。其他工程包在 G0-1 後按已重用模組、缺失接線、測試數量、外部等候和部署限制拆成 P50/P80 人日估算。")
    add_docx_table(document, ["估算前必備輸入", "估法", "更新時機"], [
        ("逐端點接線矩陣、可重用能力、需修改專案和測試覆蓋", "每個工作包以 task breakdown 估工程人日，分開產品、共通、QA、安全、SRE。", "G0-1 完成後。"),
        ("產品決策、LINE 帳戶限制、永豐規格與測試窗口", "工程等待和外部回覆時間單列日曆風險，不混入人日。", "每次供應商/核准決策改變時。"),
        ("資料遷移/保留、試點規模、支援時段、恢復目標", "以小型、中型、大型情境提供 P50/P80 範圍和明確假設。", "Pilot 授權前及功能範圍變更時。"),
    ], [2.1, 3.0, 1.5], 7.5)

    heading(document, "13. 主要風險與應對")
    add_docx_table(document, ["風險", "後果", "預防/偵測", "停止門"], [
        ("租戶模型/Channel 拓樸未決", "資料越界、容量/成本模型重做。", "G0 固定權威 resolver、membership 和 Channel allocator contract。", "未核准前不用真實身份及正式 Channel。"),
        ("管理員身份自動提升", "未授權者可取得全教會會員/奉獻能力。", "人工教會代表核驗、雙人以外的可追溯核准流程、最小預設權限。", "無有效核驗不啟用管理角色。"),
        ("未知付款被當失敗", "銀行已扣款而系統要求重付。", "未知狀態 + 同單權威 query + 唯一 order key + reconciliation。", "未清楚前凍結新單/再扣。"),
        ("供應商限制過期", "選單/推播超限或費率估算錯誤。", "帳戶級文件和受控 probe 驗證；參數/費率 versioned config。", "未驗證限制不得批量發佈。"),
        ("靜態有模組但 Web 不可達", "交付宣稱超過實際功能。", "G0-1 route/DI/project reference/handler matrix 和 smoke tests。", "入口不可達標記未接，不算完成。"),
        ("資料清理策略未核", "違法刪除、保留過久或備份殘留。", "資料清冊、法務核准、可重入清理、可稽核例外。", "policy 核定前不做破壞性清理。"),
        ("排程多 owner 重複通知", "重複或錯誤提醒，背景資源無界增長。", "單一 owner、持久化 idempotency、bounded queue、drain。", "同一事件可重送而不重複副作用。"),
        ("匿名問卷可重識別", "牧養/健康資料暴露。", "降低時間精度、限制小群與組合查詢、隱私審查。", "匿名風險未核不得發布分群結果。"),
    ], [1.55, 1.55, 2.35, 1.55], 7.0)

    heading(document, "14. 核准清單與下一個可授權工作")
    paragraph(document, "建議在此規劃階段結束前，決策角色只確認架構/政策選項及由誰提供證據；不代表同意開始實作。當使用者另行核准時，可先授權單獨 G0-1 靜態接線盤點，明確限定為本機工作樹唯讀檢查/測試命令，不連線 LINE、正式組織、銀行或電子發票平台。")
    add_docx_table(document, ["核定項", "需要記錄的內容", "核准角色"], [
        ("拓樸與會員模型", "決策、備選原因、server authority、跨教會關係、遷移。", "使用者/產品/架構"),
        ("管理員與會員註冊", "代表資格、邀請碼、人工核准、撤權、重綁、稽核。", "產品/營運/資料治理"),
        ("Channel、Menu、Push", "帳戶文件版本、容量/費率/速率、成本分攤、故障隔離。", "產品/LINE 帳戶管理/財務"),
        ("付款與電子發票", "供應商書面規格、明確拒絕碼、權威 query、Token 生命周期、僅測試平台授權。", "財務/永豐窗口/使用者"),
        ("資料保留、問卷、差勤", "資料分類、法務意見、可刪範圍、匿名威脅模型和差勤法律值。", "資料治理/法務/產品"),
        ("開工與外部環境", "工作包 ID、允許命令/環境/資料、停止條件、退出/回復。", "使用者明確書面核准"),
    ], [1.55, 3.45, 1.8], 7.4)

    heading(document, "附錄 A. 完整來源清冊與 SHA-256")
    paragraph(document, "80 列依指定根目錄遞迴清點。SHA-256 對應來源原始位元組。Draw.io 圖頁標題在本表列出，所有節點全文和連線端點可於配套 HTML 逐頁搜尋。圖檔內嵌 raster 素材另以 HTML 原尺寸/縮圖顯示。")
    landscape = document.add_section(WD_SECTION.NEW_PAGE)
    landscape.orientation = 1
    landscape.page_width = Inches(11.69)
    landscape.page_height = Inches(8.27)
    landscape.left_margin = Inches(0.48)
    landscape.right_margin = Inches(0.48)
    landscape.top_margin = Inches(0.52)
    landscape.bottom_margin = Inches(0.52)
    landscape.header.is_linked_to_previous = True
    landscape.footer.is_linked_to_previous = True
    rows = []
    for item in sources:
        if item.get("pages"):
            page_info = "；".join(page.get("name", "未命名") for page in item["pages"])
        elif item.get("size"):
            page_info = f"圖片 {item['size'][0]} × {item['size'][1]}"
        else:
            page_info = f"{item['ext']}，抽取 {len(item.get('text', '')):,} 字元"
        rows.append((item["id"], item["path"], item["sha"], page_info))
    add_docx_table(document, ["來源 ID", "來源相對路徑", "SHA-256", "圖頁/影像/內容摘要"], rows, [0.55, 4.05, 2.45, 4.0], 6.8)

    document.core_properties.title = "好牧人 2.0 實作落地規劃書 v1.1"
    document.core_properties.subject = "80 份來源研究、現況接線、模組規格、工作包與驗收"
    document.core_properties.author = "好牧人 2.0 規劃提案"
    document.core_properties.comments = "待核定規劃文件，不授權開工或連接正式服務。"
    document.save(DOCX_PATH)
    return document


def html_table(headers, rows):
    output = ["<div class=\"table-wrap\"><table><thead><tr>"]
    output.extend(f"<th>{escape(str(value))}</th>" for value in headers)
    output.append("</tr></thead><tbody>")
    for row in rows:
        output.append("<tr>")
        output.extend(f"<td>{escape(str(value))}</td>" for value in row)
        output.append("</tr>")
    output.append("</tbody></table></div>")
    return "".join(output)


def image_data_uri(asset_name):
    path = TEMP_ROOT / asset_name
    if not path.is_file():
        raise FileNotFoundError(path)
    mime = "image/jpeg" if path.suffix.lower() in (".jpg", ".jpeg") else "image/png"
    encoded = base64.b64encode(path.read_bytes()).decode("ascii")
    return f"data:{mime};base64,{encoded}"


def html_source_record(item):
    parts = ["<details class=\"source-record\" data-source-id=\"", escape(item["id"]), "\"><summary><b>", escape(item["id"]), "</b>　", escape(item["path"]), "</summary>"]
    parts.append("<div class=\"source-meta\">")
    parts.append(f"<p><b>類型/大小</b>　{escape(item['ext'])}　{item['bytes']:,} bytes</p>")
    parts.append(f"<p><b>SHA-256</b>　<code>{item['sha']}</code></p></div>")
    if item.get("pages"):
        for page_index, page in enumerate(item["pages"], 1):
            cells = page.get("cells", [])
            labels = {cell.get("i"): cell.get("v", "") for cell in cells if not cell.get("edge")}
            nodes = [cell for cell in cells if not cell.get("edge") and cell.get("v", "").strip()]
            edges = [cell for cell in cells if cell.get("edge")]
            parts.append(f"<details class=\"diagram-page\"><summary>{escape(page.get('name', '未命名圖頁'))}　{len(cells)} 節點/連線，{len(nodes)} 個文字節點，{len(edges)} 條連線</summary>")
            parts.append("<div class=\"diagram-copy\"><h4>節點文字</h4><ol>")
            parts.extend(f"<li>{escape(node['v'])}</li>" for node in nodes)
            parts.append("</ol><h4>連線端點與標籤</h4><ol>")
            for edge in edges:
                source_label = labels.get(edge.get("s"), f"節點 {edge.get('s') or '未指定'}")
                target_label = labels.get(edge.get("t"), f"節點 {edge.get('t') or '未指定'}")
                edge_label = edge.get("v", "").strip()
                parts.append(f"<li>{escape(source_label)}　→　{escape(edge_label)}　→　{escape(target_label)} <small>({escape(edge.get('i', ''))})</small></li>")
            parts.append("</ol></div>")
            for image in page.get("images", []):
                parts.append(f"<figure><img loading=\"lazy\" src=\"{image_data_uri(image['img'])}\" alt=\"{escape(item['id'])} 圖頁 {page_index} 內嵌圖片\"><figcaption>原始 Draw.io 內嵌圖片，尺寸 {escape(str(image.get('size', '')))}</figcaption></figure>")
            parts.append("</details>")
    elif item.get("img"):
        width, height = item.get("size", [0, 0])
        parts.append(f"<figure><img loading=\"lazy\" src=\"{image_data_uri(item['img'])}\" alt=\"{escape(item['id']+' '+Path(item['path']).name)}\"><figcaption>{width} × {height} px。來源視覺候選，不代表功能或容量已核定。</figcaption></figure>")
    elif item.get("text"):
        parts.append(f"<details class=\"source-text\"><summary>抽取文字　{len(item['text']):,} 字元</summary><pre>{escape(item['text'])}</pre></details>")
    parts.append("</details>")
    return "".join(parts)


def make_html(sources):
    total_cells = sum(len(page.get("cells", [])) for item in sources for page in item.get("pages", []))
    diagram_count = sum(bool(item.get("pages")) for item in sources)
    page_count = sum(len(item.get("pages", [])) for item in sources)
    png_count = sum(item.get("ext") == ".png" for item in sources)

    chapter_sections = [
        ("summary", "決策摘要", ["先完成架構決策與 G0-1 接線盤點，再按身份隔離、Webhook、會員日常、帳務和營運能力逐步交付。現有 Core/Hosting/Web 已在方案中，但產品接線和端到端驗收仍待確認。", "本文件是待核定提案，不構成開工、Pilot 或正式外部連線授權。"], html_table(["範圍", "現在可以確認", "仍需確認"], [
            ("工作樹", "方案有 64 個專案；GoodShepherd Core、Hosting、Web 及三組測試專案存在。", "Web 未引用 Core/Hosting；未證明產品端到端完成。"),
            ("安全基線", "已有局部合成隔離、列 ID 和 drain 測試。", "本回合未重跑測試；不得宣稱所有模組已驗收。"),
            ("外部服務", "來源有 LINE、永豐、D365 與發票方案。", "實際帳戶能力、費率、付款狀態和部署條件需核准後驗證。"),
        ])),
        ("evidence", "研究範圍與證據", [f"來源清冊含 {len(sources)} 個檔案、{diagram_count} 份 Draw.io、{page_count} 圖頁、{total_cells:,} 個圖形/連線節點和 {png_count} 張 PNG。", "本索引保留節點文字和連線端點，無法取代原 Draw.io 幾何排版與完整箭頭視覺。每個來源可依 S 編號和相對路徑回到原始檔核對。", "Gemini 分析後端未完成，雙模型分析不完整。Claude 的分析聲明未逐頁檢視全數來源，只作研究輔助。"], None),
        ("baseline", "目前產品接線基線", ["Web 組合根目前可見 Foundation、Channels、Scheduling、LIFF、Assets、Observability、Approvals。初始 webhook handler/缺驗簽器採拒絕路徑；F9 handler 需完整 F3 Channel 設定才啟用。", "Program 檔首提及 F12 並不能證明邀請入口已註冊。Web 沒有 ProjectReference 到 GoodShepherd.Core/Hosting，因此既有領域能力不等於 Web 能呼叫。", "既有合成測試涵蓋部分 LIFF A/B 併發、排程 scope、stable ID 和 host drain；此次未執行測試，也未連接任何外部服務。"], html_table(["目前有檔案/註冊", "主要缺口"], [
            ("GoodShepherd Core 模組和 Hosting adapters、Web 2.0 host、多組測試專案。", "端點/handler/DI 到 Core/Hosting 的引用和可達性未閉合。"),
            ("Channels、Scheduling、LIFF、Assets、Approvals、Observability 等註冊。", "F12、支付、外部 Webhook 和實際資料來源需逐入口驗證。"),
            ("局部身份隔離和資源 drain 合成測試。", "不代表所有 endpoint、集合、真實 Dataverse/SQL 或供應商行為已驗收。"),
        ])),
        ("decisions", "核定決策", ["未決定項目可以用 Fake 或靜態盤點推進，但不可以讓未核准資料或外部能力預設生效。"], html_table(["ID", "決策", "角色", "安全基線"], [(d[0]+"　"+d[1], d[2], d[3], d[4]) for d in DECISIONS])),
        ("architecture", "目標架構與請求資料流", ["伺服器先驗證 Channel、LIFF actor、租戶 scope 和權限，再讀取資料。User/tenant/credential/correlation 等可變 request state 不跨 operation 或 singleton。", "對完整候選集合驗證權威 ID 和業務不變式後再原子發布；背景工作用有界資源與單一 owner，停止時 drain。"], html_table(["邊界", "責任與契約"], [
            ("LINE/Webhook/LIFF", "驗簽/ID Token、重放政策、可信 actor、server-owned Channel 到 tenant 解析。"),
            ("Web composition", "route/handler/authorization/DI/health；缺設定拒絕，明確配置才啟用。"),
            ("產品 Core", "純規則、狀態轉移、candidate validation、stable ID，不持有 request/session/credential。"),
            ("Hosting/worker", "外部 adapter、排程、資料 client；操作 scope、取消、timeout、drain、Dispose 有單一 owner。"),
            ("PushGateway/Payments", "唯一 LINE 出口；付款未知狀態查原單，不允許新單或重扣。"),
            ("權威資料庫", "stable ID、唯一鍵和併發交易由持久層強制；process-local lock 不替代資料庫約束。"),
        ])),
        ("flows", "主要業務流程", ["教會申請流程：代表資格核驗 → 人工核准 → 核定的付款/方案 → 原子名額配置 → 外部資源核對 → 啟用。未知狀態保留在可恢復流程。", "會員綁定流程：已驗證 actor + 一次性邀請碼 → server 校驗 scope/expiry/single use → 綁權威 Contact ID → 稽核 → 使用者選取/核准的當前教會。姓名電話只能搜尋候選。", "日常統計流程將未回報保留為未知。付款流程只有明確已驗簽拒絕可判失敗；其餘不確定情境先用同一商戶訂單號權威查詢。通知與到期工作一律唯一 owner。"], None),
        ("modules", "模組落地範圍", ["每個來源模組落地時都要分成需求、產品程式、外部依賴、權威資料、驗收和退出條件。來源編號以 S01–S80 展開。"], html_table(["編號", "模組", "關鍵契約", "決策/來源"], [(m[0]+"　"+m[1],m[2],m[3],m[4]+"　"+m[5]) for m in MODULES])),
        ("packages", "工作包與完成條件", ["工作包依賴排序，不含日曆承諾。只有使用者另行核准具體工作包才開始實作。"], html_table(["包", "主工作", "完成證據", "限制"], [(w[0]+"　"+w[1],w[2],w[3],w[4]) for w in WORK_PACKAGES])),
        ("acceptance", "驗收與安全/效能測試", ["跨租戶隔離、正式列 ID、付款未知結果、候選原子發布及 resource drain 是放行門。Fake 測試不能代替外部實機驗證。"], html_table(["案例", "注入", "通過條件"], [(a[0]+"　"+a[1],a[2],a[3]) for a in ACCEPTANCE])),
        ("privacy", "資料治理與個資", ["正式資料使用 authoritative ID；無 ID 匯入不自動更新；草稿、付款、日誌、問卷、備份採分開的保留 policy。", "匿名樣本數不是匿名證明，需檢驗 timestamp correlation 和差分查詢。機密和個資不可進例外通知。"], None),
        ("operations", "部署、操作與恢復", ["CI 使用假資料；每個新增 csproj 同步登錄方案。測試外部服務只在單獨核准的測試環境與資料範圍進行。", "試點規模、日期、波次與正式環境均需使用者另行書面核准。未知付款、隔離失敗、ID 衝突或資源未 drain 時立即停止擴大。"], None),
        ("estimation", "估算與重估", ["目前沒有可靠的產品接線完成率、團隊速度、供應商回覆期或環境時程數據，所以不固定開始日、試點規模或日曆週數。", "G0-1 暫估 5–8 工程人日，低信心。其他包等接線矩陣和核准決策後提供 P50/P80 人日與外部等待期。"], None),
    ]

    toc_links = "".join(f"<a href=\"#{anchor}\">{escape(title)}</a>" for anchor,title,*_ in chapter_sections)
    sections_html = []
    for anchor, title, paras, table in chapter_sections:
        body = [f"<section id=\"{anchor}\"><h2>{escape(title)}</h2>"]
        body.extend(f"<p>{escape(text)}</p>" for text in paras)
        if table:
            body.append(table)
        if anchor == "modules":
            body.append("<h3>視覺設計候選</h3><p>以下圖片來自來源檔案，供需求討論使用。圖中張數/流程/容量均不是核定規格。</p>")
            for source_id in ("S44", "S45", "S60", "S69", "S53"):
                item = next(s for s in sources if s["id"] == source_id)
                width,height=item["size"]
                body.append(f"<figure class=\"hero-image\"><img loading=\"lazy\" src=\"{image_data_uri(item['img'])}\" alt=\"{escape(item['id']+' '+Path(item['path']).name)}\"><figcaption>{source_id}　{escape(Path(item['path']).name)}　{width} × {height} px。候選素材，不代表採用。</figcaption></figure>")
        if anchor == "packages":
            body.append("<h3>依賴次序</h3><div class=\"dependency-flow\"><span>G0 決策</span><i>→</i><span>G0-1 接線盤點</span><i>→</i><span>G1 租戶/身份</span><i>→</i><span>G2 Webhook/管理/Menu</span><i>→</i><span>G3–G5 產品切片</span><i>→</i><span>G6 驗收</span><i>→</i><span>G7 受控試點（另授權）</span></div>")
        if anchor == "privacy":
            body.append(html_table(["資料類型", "規劃處理", "不得做"], [
                ("會員/權限", "Contact ID、tenant scope、authorization epoch。", "依姓名/電話自動合併或授權。"),
                ("付款/秘密", "事件 ID、狀態碼、UTC、operation。", "記錄 token、卡號、CVV、OTP、cookie、完整 request。"),
                ("匿名問卷", "欄位拆分、時間降精度、結果查詢限縮。", "只用最少五份樣本便宣稱不可識別。"),
                ("暫存/備份", "每個集合有 retention owner 和可驗證清理。", "未核定 policy 即不可逆刪除或無期限保存。"),
            ]))
        if anchor == "operations":
            body.append(html_table(["環境", "準入條件", "停止條件"], [
                ("離線/CI", "Fake LINE/Payments/Dataverse；假資料；測試隔離。", "身份/唯一 ID/resource drain 任一失敗。"),
                ("供應商測試環境", "使用者另行核准目標、帳戶、交易資料、速率和成本上限。", "簽章、同單查詢、對帳或 cleanup 不可證明。"),
                ("試點/正式", "獨立書面核准範圍、名單、日期、支援和退出方案。", "隔離、未知付款、資源/資料恢復或告警失效。"),
            ]))
        sections_html.append("".join(body)+"</section>")

    source_cards = "".join(html_source_record(item) for item in sources)
    document = f'''<!doctype html>
<html lang="zh-Hant"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>好牧人 2.0 實作落地規劃圖解與完整來源索引 v1.1</title>
<style>
:root{{--ink:#182622;--muted:#52645f;--green:#245f52;--green-dark:#193d36;--green-soft:#eaf2ef;--rust:#8b4f39;--gold:#a87924;--line:#d5dfdb;--paper:#fff;--bg:#edf2f0;--font:Arial,'Microsoft JhengHei',sans-serif}}
*{{box-sizing:border-box}}html{{scroll-behavior:smooth}}body{{margin:0;background:var(--bg);color:var(--ink);font:16px/1.65 var(--font)}}a{{color:#205c50;text-decoration-thickness:1px;text-underline-offset:3px}}header{{background:var(--green-dark);color:#fff;padding:2.2rem max(1.2rem,calc((100vw - 1180px)/2)) 1.7rem}}header .eyebrow{{font-size:.82rem;color:#b8d2c9}}header h1{{font-size:2.1rem;line-height:1.2;margin:.2rem 0 .5rem}}header p{{margin:.25rem 0;color:#e0ebe7}}.status-bar{{margin-top:1rem;padding:.7rem .9rem;border-left:4px solid #d0a444;background:#284c44;color:#fff}}.layout{{max-width:1180px;margin:auto;padding:1.2rem;display:grid;grid-template-columns:245px minmax(0,1fr);gap:1.4rem}}nav{{position:sticky;top:1rem;align-self:start;max-height:calc(100vh - 2rem);overflow:auto;background:#fff;border:1px solid var(--line);padding:.8rem;border-radius:4px}}nav b{{display:block;margin:.2rem .4rem .45rem;color:var(--green-dark)}}nav a{{display:block;padding:.26rem .4rem;font-size:.9rem;text-decoration:none;border-radius:3px}}nav a:hover{{background:var(--green-soft)}}main{{min-width:0}}section{{background:#fff;border:1px solid var(--line);border-radius:4px;padding:1.25rem;margin:0 0 1rem;scroll-margin-top:1rem}}h2{{font-size:1.48rem;line-height:1.3;color:var(--green-dark);margin:0 0 .7rem}}h3{{font-size:1.12rem;color:#315f56;margin:1.25rem 0 .4rem}}p{{margin:.45rem 0 .8rem}}.chips{{display:flex;gap:.5rem;flex-wrap:wrap;margin:.9rem 0}}.chip{{border:1px solid #bed0ca;background:#f6faf8;padding:.34rem .55rem;border-radius:3px;font-size:.9rem}}.table-wrap{{overflow:auto;margin:.7rem 0 1rem;border:1px solid var(--line);border-radius:3px}}table{{width:100%;border-collapse:collapse;min-width:680px;font-size:.9rem}}th,td{{text-align:left;vertical-align:top;border-bottom:1px solid var(--line);padding:.6rem .65rem;overflow-wrap:anywhere}}th{{background:var(--green-dark);color:#fff;font-weight:700}}tbody tr:nth-child(even){{background:#f1f6f4}}td:first-child{{font-weight:600}}.dependency-flow{{display:flex;flex-wrap:wrap;gap:.45rem;align-items:center;margin:.7rem 0}}.dependency-flow span{{background:var(--green-soft);border:1px solid #bfd1cb;padding:.5rem .6rem;border-radius:3px}}.dependency-flow i{{font-style:normal;color:var(--rust)}}.hero-image{{margin:1rem 0 1.5rem;text-align:center;border-top:1px solid var(--line);padding-top:1rem}}.hero-image img{{display:block;max-width:100%;max-height:600px;object-fit:contain;margin:auto}}figcaption{{color:var(--muted);font-size:.86rem;margin:.45rem auto;max-width:80ch}}#sources{{background:#f8fbfa}}.source-intro{{color:var(--muted);max-width:82ch}}.source-tools{{display:flex;gap:.5rem;flex-wrap:wrap;position:sticky;top:0;background:#f8fbfa;padding:.6rem 0;z-index:3;border-bottom:1px solid var(--line)}}input[type=search]{{flex:1 1 300px;min-width:0;padding:.65rem;border:1px solid #8ba49c;border-radius:3px;font:inherit}}button{{border:1px solid var(--green);background:#fff;color:var(--green-dark);border-radius:3px;padding:.56rem .7rem;font:inherit;cursor:pointer}}button:hover{{background:var(--green-soft)}}.source-count{{align-self:center;color:var(--muted);font-size:.9rem}}.source-record{{border-top:1px solid var(--line);padding:.7rem 0}}.source-record>summary,.diagram-page>summary,.source-text>summary{{cursor:pointer;line-height:1.5}}.source-meta{{display:grid;grid-template-columns:1fr;gap:.15rem;padding:.4rem 0}}.source-meta p{{margin:.1rem 0;overflow-wrap:anywhere}}code,pre{{font: .84rem/1.5 Consolas,monospace;white-space:pre-wrap;overflow-wrap:anywhere}}.diagram-page{{border-left:3px solid #72a694;background:#fbfdfc;margin:.55rem 0;padding:.45rem .65rem}}.diagram-copy{{padding-left:.7rem}}.diagram-copy ol{{padding-left:1.45rem}}.diagram-copy li{{margin:.18rem 0;overflow-wrap:anywhere}}.source-record figure{{margin:1rem 0;text-align:center}}.source-record img{{display:block;max-width:100%;max-height:780px;object-fit:contain;margin:auto;border:1px solid var(--line);background:#fff}}.source-text pre{{background:#f1f5f3;padding:.8rem;border-radius:3px;max-height:36rem;overflow:auto}}.source-record[hidden]{{display:none!important}}footer{{max-width:1180px;margin:auto;padding:.5rem 1.2rem 2rem;color:var(--muted);font-size:.86rem}}@media(max-width:820px){{.layout{{grid-template-columns:1fr;padding:.7rem}}nav{{position:static;max-height:none;display:grid;grid-template-columns:repeat(2,minmax(0,1fr))}}nav b{{grid-column:1/-1}}header{{padding:1.5rem 1rem}}header h1{{font-size:1.75rem}}section{{padding:.95rem}}table{{min-width:620px}}.source-tools{{position:static}}}}@media print{{body{{background:#fff}}nav,.source-tools{{display:none}}.layout{{display:block}}section{{break-inside:avoid;border:0;border-top:1px solid #aaa}}}}
</style></head><body>
<header><div class="eyebrow">全來源研究　/　實作規劃　/　v1.1</div><h1>好牧人 2.0</h1><p>實作落地規劃圖解與完整來源索引</p><div class="status-bar">待核定提案　|　不構成開工、試點或正式外部服務連線授權</div><div class="chips"><span class="chip">80 個來源檔案</span><span class="chip">25 份 Draw.io</span><span class="chip">81 個圖頁</span><span class="chip">{total_cells:,} 個圖形/連線節點</span><span class="chip">49 張來源 PNG</span></div></header>
<div class="layout"><nav aria-label="章節目錄"><b>規劃導覽</b>{toc_links}<a href="#sources">完整來源索引 S01–S80</a></nav><main>{''.join(sections_html)}
<section id="sources"><h2>完整來源索引 S01–S80</h2><p class="source-intro">共 {len(sources)} 個檔案。每個來源展開後提供相對路徑與 SHA-256。Draw.io 展示全部圖頁的文字節點及連線端點；原圖位置、形狀、方向與排版仍須用相同 S 編號開啟原始 Draw.io 檔。來源中的容量、價格、法規值和平台能力只是文件內容，不等於當前核定或外部驗證。</p><p class="source-intro">所有 49 張 standalone PNG 及 Draw.io 頁面內嵌 PNG 均以 data URI 嵌入本 HTML，沒有外部圖片、script、stylesheet、iframe 或網路請求。大檔案尺寸約 35 MB，請以桌面瀏覽器開啟。</p><div class="source-tools"><input id="source-search" type="search" placeholder="搜尋 S 編號、路徑、圖頁、節點或抽取文字" aria-label="搜尋來源"><button id="source-expand" type="button">展開目前結果</button><button id="source-collapse" type="button">收合全部</button><span class="source-count" id="source-count" aria-live="polite">顯示 {len(sources)} / {len(sources)} 個來源</span></div><div id="source-list">{source_cards}</div></section>
</main></div><footer>來源根目錄：E:\電子書籍\…\好牧人2.0實作　|　產生時間：2026-12-03 Asia/Taipei (UTC+08:00)。來源內容和規劃建議已分層，未核定的值不可直接用於正式設定。</footer>
<script>(()=>{{const records=[...document.querySelectorAll('.source-record')],input=document.getElementById('source-search'),counter=document.getElementById('source-count');function update(){{const q=input.value.trim().toLocaleLowerCase();let n=0;for(const r of records){{const show=!q||r.textContent.toLocaleLowerCase().includes(q);r.hidden=!show;if(show)n++;if(q&&show)r.open=true}}counter.textContent='顯示 '+n+' / '+records.length+' 個來源'}}input.addEventListener('input',update);document.getElementById('source-expand').addEventListener('click',()=>records.filter(x=>!x.hidden).forEach(x=>x.open=true));document.getElementById('source-collapse').addEventListener('click',()=>records.forEach(x=>x.open=false))}})();</script></body></html>'''
    HTML_PATH.write_text(document, encoding="utf-8")
    return document


def verify_manifest(sources):
    if len(sources) != 80:
        raise ValueError(f"來源檔案數量錯誤：{len(sources)}")
    if sum(len(item.get("pages", [])) for item in sources) != 81:
        raise ValueError("Draw.io 圖頁數不是 81")
    if sum(len(page.get("cells", [])) for item in sources for page in item.get("pages", [])) != 4888:
        raise ValueError("Draw.io 節點/連線數不是 4,888")
    if sum(item.get("ext") == ".png" for item in sources) != 49:
        raise ValueError("PNG 檔案數不是 49")
    for item in sources:
        source_path = SOURCE_ROOT / Path(item["path"])
        if not source_path.is_file():
            raise FileNotFoundError(source_path)
        if hashlib.sha256(source_path.read_bytes()).hexdigest() != item["sha"]:
            raise ValueError(f"來源雜湊不符：{item['id']} {item['path']}")


def main():
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    sources = json.loads(SOURCES_PATH.read_text(encoding="utf-8"))
    verify_manifest(sources)
    build_docx(sources)
    html_content = make_html(sources)
    print(json.dumps({
        "docx": str(DOCX_PATH),
        "docx_bytes": DOCX_PATH.stat().st_size,
        "html": str(HTML_PATH),
        "html_bytes": len(html_content.encode("utf-8")),
        "sources": len(sources),
        "drawio_pages": sum(len(item.get("pages", [])) for item in sources),
        "drawio_cells": sum(len(page.get("cells", [])) for item in sources for page in item.get("pages", [])),
        "png_sources": sum(item.get("ext") == ".png" for item in sources),
    }, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
