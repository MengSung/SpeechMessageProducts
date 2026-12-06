"""
檔案整體說明
目的與定位：為好牧人 2.0 G2-1 簽到經文庫建立可重現的離線種子。來源為 eBible.org 標示為
公有領域的繁體新標點和合本（CUVt），詳情見 https://ebible.org/find/details.php?id=cmn-cu89t 。
原始檔為 https://ebible.org/Scriptures/cmn-cu89t_vpl.zip 。
主要功能與流程：接受本機原始壓縮檔，驗證固定長度及 SHA-256 後，只讀取 VPL 純文字成員。
依原檔次序擷取固定的 500 節，保留正文標點、括號與空白，另加中文出處和穩定代碼。
以 UTF-8 無 BOM、CRLF 發布同目錄的 verses-cuv.json，供 D365 測試匯入流程使用。
使用邊界與維護：只處理公開經文及本機檔案，不載入組織、會友或憑證，也不連線或執行匯入。
每次執行獨立持有有界的來源快照及候選集合，來源、ZIP 成員與輸出串流離開各自區塊即關閉。
候選完整通過唯一鍵與欄位長度檢查後，才以同目錄暫存檔取代輸出，失敗時清除暫存檔。
併行重生使用各自的暫存檔，驗證過的候選位元組相同。以 --check 唯讀比較產物的完整位元組。
"""

import argparse
from hashlib import sha256
from io import BytesIO, TextIOWrapper
import json
from pathlib import Path
import re
import sys
from tempfile import NamedTemporaryFile
from zipfile import BadZipFile, ZipFile


ARCHIVE_BYTES = 4_128_782
ARCHIVE_SHA256 = "97d6c1d61539736fa90d7d990e677e1772f549fe01e4bf50ebb9842c656dcbb7"
SOURCE_MEMBER = "cmn-cu89t_vpl.txt"
VERSE_LINE = re.compile(r"([A-Z1-3]{3}) ([1-9][0-9]*):([1-9][0-9]*) (.+)")
BOOK_NAMES = {"PSA": "詩篇", "MAT": "馬太福音", "JOH": "約翰福音", "ROM": "羅馬書", "PHI": "腓立比書"}
INCLUDED_CHAPTERS = {
    "PSA": {1, 8, 16, 19, 23, 27, 29, 34, 37, 46, 62, 63, 65, 67, 84, 91, 95, 96,
            98, 100, 103, 121, 125, 127, 133, 138, 145},
    "MAT": {5, 6},
    "ROM": {8, 12, 15},
}
ADDITIONAL_VERSES = {("JOH", 3, 16), ("JOH", 14, 27), ("PHI", 4, 6)}
TRANSLATION = "CUVt"


def read_verses(archive_path: Path) -> list[dict[str, str]]:
    """從驗證過的同一份位元組快照擷取經文，數量或識別不符時拒絕發布。"""
    with archive_path.open("rb") as source:
        data = source.read(ARCHIVE_BYTES + 1)
    if len(data) != ARCHIVE_BYTES or sha256(data).hexdigest() != ARCHIVE_SHA256:
        raise ValueError("來源壓縮檔未通過大小與 SHA-256 驗證。")

    rows = []
    codes = set()
    with BytesIO(data) as snapshot, ZipFile(snapshot) as archive, archive.open(SOURCE_MEMBER) as member:
        with TextIOWrapper(member, encoding="utf-8", errors="strict") as verses:
            for line_number, line in enumerate(verses, start=1):
                verse = VERSE_LINE.fullmatch(line.removesuffix("\n"))
                if verse is None:
                    raise ValueError(f"VPL 第 {line_number} 行形狀不符。")
                book, chapter, number, text = verse.groups()
                passage = (book, int(chapter), int(number))
                if passage[1] not in INCLUDED_CHAPTERS.get(book, ()) and passage not in ADDITIONAL_VERSES:
                    continue

                # 代碼依來源卷、章、節建立，與中文標題或輸出行次無關。
                code = f"CUV89T-{book}-{chapter}-{number}"
                reference = f"{BOOK_NAMES[book]} {chapter}:{number}"
                # 以 UTF-16 code units 核對 .NET 匯入端所用的 D365 欄位長度。
                if (
                    len(code) > 20
                    or len(reference.encode("utf-16-le")) > 2 * 100
                    or not text.strip()
                    or len(text.encode("utf-16-le")) > 2 * 1000
                ):
                    raise ValueError(f"經文 {code} 不符合 D365 欄位限制。")
                if code in codes:
                    raise ValueError(f"重複的經文代碼 {code}。")
                codes.add(code)
                rows.append(dict(code=code, reference=reference, text=text, translation=TRANSLATION))
    if len(rows) != 500:
        raise ValueError(f"預期 500 節，來源選段實得 {len(rows)} 節。")
    return rows


def publish_seed(destination: Path, data: bytes) -> None:
    """先關閉已寫妥的暫存檔再取代目的檔，以免讀者取得不完整種子。"""
    temporary_path = None
    try:
        with NamedTemporaryFile(dir=destination.parent, prefix=".verses-cuv-", delete=False) as temporary:
            temporary_path = Path(temporary.name)
            temporary.write(data)
        temporary_path.replace(destination)
    finally:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)


def main() -> int:
    """重生同目錄種子，或以唯讀模式比對包含行尾在內的產物位元組。"""
    parser = argparse.ArgumentParser(description="從本機 eBible.org VPL 壓縮檔重生 G2-1 經文種子。")
    parser.add_argument("archive", type=Path, help="原始 cmn-cu89t_vpl.zip 的本機路徑")
    parser.add_argument("--check", action="store_true", help="比對版本庫的產物，差異或缺檔時傳回 1")
    arguments = parser.parse_args()
    destination = Path(__file__).with_name("verses-cuv.json")

    try:
        rows = read_verses(arguments.archive)
        data = (json.dumps(rows, ensure_ascii=False, indent=2) + "\n").replace("\n", "\r\n").encode("utf-8")
        if arguments.check:
            if not destination.is_file() or destination.read_bytes() != data:
                raise ValueError("verses-cuv.json 缺檔或與確定性產物不符。")
        else:
            publish_seed(destination, data)
    except (BadZipFile, KeyError, OSError, ValueError) as error:
        print(f"經文種子驗證或重生失敗：{error}", file=sys.stderr)
        return 1

    print(f"verses-cuv.json：{len(rows)} 節。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
