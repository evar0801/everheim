"""Everheim の検証ログ（BepInEx/LogOutput.log）から実測値だけを抜き出す。

使い方:
    python tools/parse_everheim_log.py <LogOutput.log のパス>

何を出すか:
    1. 起動の健全性      … plugins to load / 例外の件数と種類
    2. Everheim の起動   … CLLC 同居警告 / GlobalKeys 配布 / ベンチの進行
    3. ダンジョンの規模  … prefab ごとの minRooms / maxRooms / placed（拡張前後）
    4. 宝箱の中身        … prefab ごとの中身（TargetItems を決めるための実名）
    5. 鉱脈の中身        … 同上

このスクリプトは読むだけで、何も書き換えない。
"""
import re
import sys
import io
from collections import OrderedDict, Counter


def _force_utf8_stdout():
    # Windows の既定は cp932 で、日本語の見出しが化ける。UTF-8 に付け替える。
    enc = (sys.stdout.encoding or "").lower()
    if enc not in ("utf-8", "utf8"):
        try:
            sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="replace")
        except Exception:
            pass


def read_log(path):
    # BepInEx のログは UTF-8。壊れた行があっても止まらないようにする。
    with io.open(path, encoding="utf-8", errors="replace") as f:
        return f.read().splitlines()


def main():
    if len(sys.argv) < 2:
        print("usage: parse_everheim_log.py <LogOutput.log>")
        return 2

    _force_utf8_stdout()
    lines = read_log(sys.argv[1])

    plugins_to_load = None
    exceptions = Counter()
    everheim_lines = []
    scale_lines = []
    dungeons = OrderedDict()
    chests = OrderedDict()
    minerocks = OrderedDict()
    rooms = OrderedDict()

    re_dungeon = re.compile(
        r"\[Everheim/diag\] dungeon (?P<name>\S+): algorithm=(?P<algo>\S+) "
        r"minRooms=(?P<min>-?\d+) maxRooms=(?P<max>-?\d+) minRequired=(?P<req>-?\d+) "
        r"placed=(?P<placed>-?\d+).*?mineRock=(?P<mr>\d+) mineRock5=(?P<mr5>\d+) oreNode=(?P<on>\d+) "
        r"pickable=(?P<pk>\d+) chest=(?P<ch>\d+) destructible=(?P<de>\d+) oreLike=(?P<ol>\d+)")
    re_chest = re.compile(r"\[Everheim/diag\] chest (?P<name>\S+): (?P<body>.*)$")
    re_room = re.compile(r"\[Everheim/diag\] room (?P<name>\S+): (?P<body>.*)$")
    re_res = re.compile(r"mineRock=(?P<mr>\d+) mineRock5=(?P<mr5>\d+) oreNode=(?P<on>\d+) "
                        r"pickable=(?P<pk>\d+) chest=(?P<ch>\d+) destructible=(?P<de>\d+) oreLike=(?P<ol>\d+)")
    re_rock = re.compile(r"\[Everheim/diag\] minerock (?P<name>\S+): (?P<body>.*)$")
    re_scale = re.compile(r"\[Everheim\] ダンジョンを拡張: (?P<name>\S+) rooms (?P<before>\S+) -> (?P<after>\S+)")

    for line in lines:
        if plugins_to_load is None and "plugins to load" in line:
            m = re.search(r"(\d+)\s+plugins to load", line)
            if m:
                plugins_to_load = int(m.group(1))

        m = re.search(r"\b(\w*Exception)\b", line)
        if m:
            exceptions[m.group(1)] += 1

        # BepInEx のログは `[Info   :  Everheim] ...` の形。ソース名で拾う
        # （`[Everheim/データ配置]` のように本文側の接頭辞が違う行を取りこぼさないため）。
        if re.search(r"\[\s*\w+\s*:\s*Everheim[^\]]*\]", line) and "/diag]" not in line:
            everheim_lines.append(line.strip())

        m = re_scale.search(line)
        if m:
            scale_lines.append((m.group("name"), m.group("before"), m.group("after")))

        m = re_dungeon.search(line)
        if m:
            key = m.group("name")
            d = dungeons.setdefault(key, {"algo": m.group("algo"), "rows": []})
            d["rows"].append((int(m.group("min")), int(m.group("max")),
                              int(m.group("req")), int(m.group("placed")),
                              int(m.group("mr")) + int(m.group("mr5")) + int(m.group("on")),
                              int(m.group("ch")), int(m.group("pk")), int(m.group("ol"))))
            continue

        m = re_room.search(line)
        if m:
            rooms.setdefault(m.group("name"), m.group("body").strip())
            continue

        m = re_chest.search(line)
        if m:
            chests.setdefault(m.group("name"), m.group("body").strip())
            continue

        m = re_rock.search(line)
        if m:
            minerocks.setdefault(m.group("name"), m.group("body").strip())

    print("=" * 78)
    print("1. 起動の健全性")
    print("=" * 78)
    print("  plugins to load : %s" % (plugins_to_load if plugins_to_load is not None else "(見つからない)"))
    if exceptions:
        for name, n in exceptions.most_common():
            print("  例外 %-32s %d 件" % (name, n))
    else:
        print("  例外            : 0 件")

    print()
    print("=" * 78)
    print("2. Everheim の起動（[Everheim] の行・先頭40件）")
    print("=" * 78)
    if everheim_lines:
        for line in everheim_lines[:40]:
            print("  " + line)
        if len(everheim_lines) > 40:
            print("  ... 他 %d 行" % (len(everheim_lines) - 40))
    else:
        print("  (1行も無い＝Everheim がロードされていない)")

    print()
    print("=" * 78)
    print("3. ダンジョンの規模（prefab ごと）")
    print("=" * 78)
    if dungeons:
        print("  %-30s %-10s %5s %5s %6s | %6s %5s %6s %6s" %
              ("prefab", "algorithm", "min", "max", "placed", "鉱脈/塊", "宝箱", "採取", "資源破壊物"))
        for name, d in dungeons.items():
            rows = d["rows"]
            n = float(len(rows))
            avg = lambda i: sum(r[i] for r in rows) / n
            print("  %-30s %-10s %5d %5d %6.1f | %6.1f %5.1f %6.1f %6.1f  (%d件)"
                  % (name[:30], d["algo"], rows[0][0], rows[0][1], avg(3),
                     avg(4), avg(5), avg(6), avg(7), len(rows)))
    else:
        print("  (1件も無い＝ダンジョンが生成されていない。ベンチが動いたか確認する)")

    if scale_lines:
        print()
        print("  拡張の適用（先頭10件）:")
        for name, before, after in scale_lines[:10]:
            print("    %-34s %s -> %s" % (name[:34], before, after))
        print("    ... 計 %d 件" % len(scale_lines))

    print()
    print("=" * 78)
    print("3b. 部屋 prefab ごとの資源（🔴 どの部屋に鉱脈があるか＝重みを上げる対象）")
    print("=" * 78)
    if rooms:
        with_ore = []
        without_ore = []
        for name, body in rooms.items():
            m = re_res.search(body)
            ore = (int(m.group("mr")) + int(m.group("mr5")) + int(m.group("on"))) if m else 0
            (with_ore if ore > 0 else without_ore).append((name, body, ore))
        with_ore.sort(key=lambda x: -x[2])
        print("  -- 鉱脈・資源の塊を持つ部屋 (%d 件) --" % len(with_ore))
        for name, body, ore in with_ore:
            print("    %-40s %s" % (name[:40], body))
        print("  -- 鉱脈は無いが他の資源を持つ部屋: %d 件 --" % len(without_ore))
        for name, body, ore in without_ore[:15]:
            print("    %-40s %s" % (name[:40], body))
        if len(without_ore) > 15:
            print("    ... 他 %d 件" % (len(without_ore) - 15))
    else:
        print("  (1件も無い)")

    print()
    print("=" * 78)
    print("4. 宝箱の中身（TargetItems の実名はここから取る）")
    print("=" * 78)
    if chests:
        for name, body in chests.items():
            print("  %s" % name)
            print("      %s" % body)
    else:
        print("  (1件も無い)")

    print()
    print("=" * 78)
    print("5. 鉱脈の中身")
    print("=" * 78)
    if minerocks:
        for name, body in minerocks.items():
            print("  %s" % name)
            print("      %s" % body)
    else:
        print("  (1件も無い)")

    return 0


if __name__ == "__main__":
    sys.exit(main())
