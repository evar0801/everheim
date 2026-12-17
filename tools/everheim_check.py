"""Everheim の起動ログ自動検査ツール。

なぜ作ったか（HANDOFF/依頼の背景）:
    起動確認テストがだるい・チェック項目を覚えきれない・起動回数を減らしたい、の3つを
    まとめて潰すためのツール。「1コマンド走らせたら、確認すべき項目が全部 PASS/FAIL/SKIP で
    並ぶ」がゴール。チェック項目そのものが --list で一覧化されるので記憶に頼らなくていい。

使い方:
    python tools/everheim_check.py <LogOutput.log のパス>   全チェックを実行して表示
    python tools/everheim_check.py --list                   ログ無しでチェック項目の一覧だけ表示

exit code はそのまま FAIL の件数（0ならFAILなし）。

契約（このツール自身のルール）:
    - チェック定義は書かない。tools/checks/everheim_checks.py の CHECKS を読むだけ。
    - ログの読み込みは tools/parse_everheim_log.py の read_log() / _force_utf8_stdout() を
      流用する（車輪の再発明をしない）。parse_everheim_log.py 自体は一切書き換えない。
    - 追加の依存は入れない（標準ライブラリのみ）。
"""
import os
import re
import sys
from collections import OrderedDict

_TOOLS_DIR = os.path.dirname(os.path.abspath(__file__))
_CHECKS_DIR = os.path.join(_TOOLS_DIR, "checks")
for _p in (_TOOLS_DIR, _CHECKS_DIR):
    if _p not in sys.path:
        sys.path.insert(0, _p)

from parse_everheim_log import read_log, _force_utf8_stdout  # noqa: E402  既存ロジックを流用
from everheim_checks import CHECKS, INGAME_MARKER, INGAME_SECTIONS  # noqa: E402


STATUS_ICON = {"PASS": "✅", "FAIL": "❌", "SKIP": "⏭"}  # ✅ ❌ ⏭


def _group_by_section(checks):
    sections = OrderedDict()
    for c in checks:
        sections.setdefault(c["section"], []).append(c)
    return sections


def eval_check(check, text):
    """1件のチェックを評価する。戻り値は (status, expect_str, actual_str)。"""
    kind = check["kind"]
    pattern = check["pattern"]
    expect = check.get("expect")
    group = check.get("group", 1)

    if kind == "present":
        m = re.search(pattern, text)
        return ("PASS", "出現する", "出現した") if m else ("FAIL", "出現する", "出現しなかった")

    if kind == "absent":
        m = re.search(pattern, text)
        if not m:
            return ("PASS", "出現しない", "出現しなかった")
        return ("FAIL", "出現しない", "出現した: %s" % m.group(0)[:80])

    if kind == "capture_equals":
        m = re.search(pattern, text)
        if not m:
            return ("FAIL", str(expect), "(パターン自体が見つからない)")
        actual = m.group(group)
        status = "PASS" if str(actual) == str(expect) else "FAIL"
        return (status, str(expect), str(actual))

    if kind == "capture_int_min":
        m = re.search(pattern, text)
        if not m:
            return ("FAIL", "%s 以上" % expect, "(パターン自体が見つからない)")
        actual = int(m.group(group))
        status = "PASS" if actual >= expect else "FAIL"
        return (status, "%s 以上" % expect, str(actual))

    if kind == "count_equals":
        n = len(re.findall(pattern, text))
        status = "PASS" if n == expect else "FAIL"
        return (status, "%s 件" % expect, "%d 件" % n)

    if kind == "count_max":
        # 🔴 「0 件が理想だが、原理的に 0 にできない残りがある」ケース用（2026-09-14 追加）。
        #    absent だと永久に FAIL、count_equals だと「減ったのに FAIL」になる。
        #    上限で縛ると、減るのは歓迎・増えたら落ちる、という正しい向きになる。
        n = len(re.findall(pattern, text))
        status = "PASS" if n <= expect else "FAIL"
        return (status, "%s 件以下" % expect, "%d 件" % n)

    if kind == "info_optional":
        # 出ないこともある値。出ていなければ SKIP がそのまま「正常」を意味する。
        m = re.search(pattern, text)
        if not m:
            return ("SKIP", None, None)
        actual = m.group(group) if m.groups() else m.group(0)
        return ("PASS", "(該当があれば報告するだけ)", str(actual))

    if kind == "warn_present":
        # 検出＝即FAILではないケース。出ていたら SKIP 扱いで警告として画面に出す
        # （FAIL件数には数えないが、黙って落とさない）。
        m = re.search(pattern, text)
        if not m:
            return ("PASS", "検出されない", "検出されなかった")
        return ("SKIP", "検出されない(警告)", "検出された: %s" % m.group(0)[:80])

    raise ValueError("未知の kind です: %s（%s）" % (kind, check.get("id")))


def list_checks():
    sections = _group_by_section(CHECKS)
    for section, checks in sections.items():
        print("=" * 78)
        print(section)
        print("=" * 78)
        for c in checks:
            print("  [%s] (%s) %s" % (c["id"], c["kind"], c["desc"]))
            print("      pattern: %s" % c["pattern"])
            print("      why    : %s" % c["why"])
        print()
    print("=" * 78)
    print("合計 %d 件のチェックが定義されています。" % len(CHECKS))
    return 0


def detect_log_kind(text):
    """このログがサーバーのものかクライアントのものかを判定する（2026-09-14 追加）。

    [!] なぜ要るのか:
      同じチェックでも、片方のログでは**原理的に出ない**ものがある。
        ・SteamworksMatchmaking の例外 → クライアントでしか出ない。
          壊れた shim 3件版を検証サーバーで起動しても 0 件だった（実測）。
          サーバーログで PASS しても「安全」の根拠にならない＝**偽OK**になる。
        ・"Loading: Done. Total seconds" → サーバーでしか出ない。
          クライアントログでは必ず FAIL になり、本当の FAIL が埋もれる。
      どちらも黙って PASS/FAIL させると検査が信用できなくなるので、
      **該当しない項目は SKIP にして理由を画面に出す**。

    判定は BepInEx がログ先頭に出す実行ファイル名を見る（確実・偽装されない）:
      サーバー    : "BepInEx 5.4.23.5 - valheim_server (...)"
      クライアント: "BepInEx 5.4.23.5 - valheim (...)"
    """
    head = text[:2000]
    if re.search(r"BepInEx [0-9.]+ - valheim_server", head):
        return "server"
    if re.search(r"BepInEx [0-9.]+ - valheim" + chr(92) + "b", head):
        return "client"
    return "unknown"


# 保存済みのワールドを読んだサーバーを見分ける（2026-10-01・[V-187] のレビュー指摘の直し）。
#   "Loading: Done. Total seconds" は新規ワールドの生成が終わったときの行で、保存済みのワールドを読むと出ない。
#   本番サーバーだけでなく、verify_boot.ps1 -KeepAlive の間に保存された複製もこちらになる。
#   見分けはワールドの保存番号で行う（ログの実物から）:
#     本番  : "ZNet.LoadWorld: Everheim (Everheim), save number 22"   ← 保存済み
#     複製  : "ZNet.LoadWorld: VerifyWorld (VerifyWorld), save number 0" の直後に
#             "missing ...\_main.0.db2"                               ← 新規生成
#   🔴 保存済みのときも SKIP にしない（SKIP にすると、保存された複製で起動が止まっても見逃す）。
#      チェック定義の "pattern_existing_world" を、LoadWorld の行より後ろの部分に当てる。
_EXISTING_WORLD_RE = re.compile(r"ZNet\.LoadWorld: .*, save number ([0-9]+)")


def existing_world_tail(text):
    """保存済みのワールドを読んだログなら、LoadWorld の行より後ろの文字列を返す。新規生成なら None。"""
    m = _EXISTING_WORLD_RE.search(text)
    if m and int(m.group(1)) > 0:
        return text[m.end():]
    return None


def run(log_path):
    lines = read_log(log_path)
    text = "\n".join(lines)

    kind_of_log = detect_log_kind(text)
    in_world = INGAME_MARKER in text
    existing_tail = existing_world_tail(text) if kind_of_log == "server" else None
    print("=" * 78)
    print("このログは: %s（%s）" % (
        {"server": "検証サーバー", "client": "実機クライアント"}.get(kind_of_log, "判別できない"),
        os.path.basename(log_path)))
    print("  ワールド: %s" % ("ロード済み（全セクションを測れる）" if in_world
                              else "まだ入っていない（ゲーム内モジュールの検査は SKIP する）"))
    if existing_tail is not None:
        print("  保存済みのワールドを読んだ（save number 1 以上）。起動の完走は LoadWorld より後の行で見る")
    if kind_of_log == "unknown":
        print("  [!] 実行ファイル名の行が見つからない。片側でしか出ない項目も普通に評価する（誤判定しうる）")

    sections = _group_by_section(CHECKS)
    total = {"PASS": 0, "FAIL": 0, "SKIP": 0}

    for section, checks in sections.items():
        print("=" * 78)
        print(section)
        print("=" * 78)


        if section in INGAME_SECTIONS and not in_world:
            # [!] まだワールドに入っていないログ（メインメニューを見ているだけの実機など）。
            #     ここのモジュールは「実行されていない」だけで異常ではない。
            #     FAIL にすると本当の異常が埋もれるので、丸ごと SKIP にして理由を出す。
            total["SKIP"] += len(checks)
            print("%s このセクションの %d 件はまだ測れない" % (STATUS_ICON["SKIP"], len(checks)))
            print("     (ログに「%s」が無い＝まだワールドに入っていない。"
                  "ここのモジュールはワールドのロード後に動くので、出ていないのが正常)" % INGAME_MARKER)
            print()
            continue

        for c in checks:
            only = c.get("only")
            if only and kind_of_log != "unknown" and only != kind_of_log:
                total["SKIP"] += 1
                print("%s %s" % (STATUS_ICON["SKIP"], c["desc"]))
                print("     (このログは%sのものなので測れない。%s のログでしか意味を持たない項目)" % (
                    {"server": "検証サーバー", "client": "実機クライアント"}[kind_of_log],
                    {"server": "検証サーバー", "client": "実機クライアント"}[only]))
                continue
            if existing_tail is not None and c.get("pattern_existing_world"):
                c = dict(c, pattern=c["pattern_existing_world"],
                         desc=c["desc"] + "（保存済みのワールド: LoadWorld より後に「%s」）"
                         % c["pattern_existing_world"])
                status, expect, actual = eval_check(c, existing_tail)
            else:
                status, expect, actual = eval_check(c, text)
            total[status] += 1
            icon = STATUS_ICON[status]
            print("%s %s" % (icon, c["desc"]))

            if status == "FAIL":
                print("     期待: %s / 実際: %s" % (expect, actual))
                print("     → %s" % c["why"])  # →
            elif status == "SKIP":
                if c["kind"] == "info_optional":
                    print("     (該当なし。この値は出ないこともある＝正常)")
                else:
                    # warn_present: 警告として目立たせる（黙って落とさない）
                    print("     ⚠ 実際: %s" % actual)  # ⚠
                    print("     → %s" % c["why"])
            else:
                if actual:
                    print("     実際: %s" % actual)
        print()

    print("=" * 78)
    print("合計 %d件 / PASS %d / FAIL %d / SKIP %d" %
          (sum(total.values()), total["PASS"], total["FAIL"], total["SKIP"]))
    return total["FAIL"]


def main():
    _force_utf8_stdout()

    if len(sys.argv) >= 2 and sys.argv[1] == "--list":
        return list_checks()

    if len(sys.argv) < 2:
        print("usage: python tools/everheim_check.py <LogOutput.log のパス> | --list")
        return 2

    return run(sys.argv[1])


if __name__ == "__main__":
    sys.exit(main())
