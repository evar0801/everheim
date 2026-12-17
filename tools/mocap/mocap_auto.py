# -*- coding: utf-8 -*-
"""pose.json を「止まっている間」で区切って動きごとに分け、焼くための spec.json を書く（2026-11-15）。

作者「簡単に自分で動かせるようになれば、完璧なんだけどな」。
時刻・握り・当たりの瞬間を人が書かなくてよいようにする（入口は mocap.py auto と mocap_cam.py）。

  python tools/mocap/mocap_auto.py <pose.json> <spec.json> --name <英小文字と数字> [--grip auto|r_top|l_top|none]
      [--face camera] [--prefab auto|<武器>|none] [--dest <置き場>] [--rest 0.4] [--min 0.3] [--track largest]

やること:
  1. 区切る: 手首と足首の速さ（胴の長さ/秒）が、しきい値より遅い時間が --rest 秒続いたら「止まり」。止まりと止まりの間が1つの動き。
     動きと動きの間で1秒止まれば確実に分かれる。連続技は止まらずに続ければ1本になる。
  2. 握り（--grip auto）: 区間の中で両手首の間が肩幅の0.75倍より狭いコマが多ければ両手持ち（右手が刃の側＝r_top）。違えば none。
  3. 当たりの合図: 手首が一番速い瞬間を OnAttackTrigger、その前後で速さが一番の4割を超えている間を剣の軌跡（TrailOn〜TrailOff）、直後に Chain。
  4. 名前は <名前>a・<名前>b…（区間の順）。bundle は everheim_pm_<名前>.bundle。置き場は既定で out/mocap/test_motions（友人への配布に入れない）。
"""
import argparse, json, os, re, sys
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mocap_clean import select  # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
_parts = HERE.split(os.sep)
MAIN = os.path.normpath(os.path.join(HERE, "..", ".."))
TEST_DEST = os.path.join(MAIN, "out", "mocap", "test_motions")


def runs(mask):
    """True が続く区間 [(i0, i1)]（i1 は含む）"""
    out, i0 = [], None
    for i, m in enumerate(mask):
        if m and i0 is None:
            i0 = i
        if not m and i0 is not None:
            out.append((i0, i - 1)); i0 = None
    if i0 is not None:
        out.append((i0, len(mask) - 1))
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("pose"); ap.add_argument("spec")
    ap.add_argument("--name", required=True)
    ap.add_argument("--grip", default="auto", choices=["auto", "r_top", "l_top", "none"])
    ap.add_argument("--face", default="camera")
    ap.add_argument("--prefab", default="auto")
    ap.add_argument("--track", default="largest")
    ap.add_argument("--dest", default=TEST_DEST)
    ap.add_argument("--rest", type=float, default=0.4, help="この秒数だけ止まっていたら区切る")
    ap.add_argument("--min", type=float, default=0.3, help="これより短い動きは捨てる（秒）")
    ap.add_argument("--thr", type=float, default=0.0, help="止まりとみなす速さ（胴の長さ/秒）。0 で自動")
    a = ap.parse_args()
    if not re.fullmatch(r"[a-z][a-z0-9]{0,15}", a.name):
        sys.exit("名前は英小文字で始まる英小文字と数字（16文字まで）にする（録画の名前の区切り _ ~ + と重ならないように）")

    d = json.load(open(a.pose, encoding="utf-8"))
    fps, w, h, frames = d["fps"], d["w"], d["h"], d["frames"]
    n = len(frames)
    if n < 10:
        sys.exit("コマが少なすぎる")
    t = np.array([f["t"] for f in frames])
    sel = select(frames, a.track)

    def px(p, k):
        return np.array([p["img"][k][0] * w, p["img"][k][1] * h])

    tl = [np.linalg.norm((px(p, 11) + px(p, 12)) / 2 - (px(p, 23) + px(p, 24)) / 2) for p in sel if p is not None]
    if not tl:
        sys.exit("人が映っていない")
    L = float(np.median(tl))
    J = (15, 16, 27, 28)   # 左右の手首・足首
    P = np.full((n, len(J), 2), np.nan)
    grip_ratio = np.full(n, np.nan)
    for i, p in enumerate(sel):
        if p is None:
            continue
        for j, k in enumerate(J):
            if p["img"][k][3] >= 0.3:
                P[i, j] = px(p, k) / L
        if p["img"][15][3] >= 0.5 and p["img"][16][3] >= 0.5:
            sw = np.linalg.norm(px(p, 11) - px(p, 12))
            if sw > 1:
                grip_ratio[i] = np.linalg.norm(px(p, 15) - px(p, 16)) / sw
    for j in range(len(J)):   # 抜けたコマを前後から線で補う
        for c in range(2):
            col = P[:, j, c]; ok = ~np.isnan(col)
            if ok.sum() >= 2:
                P[:, j, c] = np.interp(np.arange(n), np.where(ok)[0], col[ok])
            else:
                P[:, j, c] = 0.0
    v = np.zeros((n, len(J)))
    v[1:] = np.linalg.norm(np.diff(P, axis=0), axis=2) * fps
    k5 = np.ones(5) / 5
    vs = np.stack([np.convolve(v[:, j], k5, mode="same") for j in range(len(J))], axis=1)
    wrist = vs[:, :2].max(axis=1)
    speed = np.maximum(wrist, vs[:, 2:].max(axis=1) * 0.5)   # 足の踏み込みも動きに数える（半分の重み）
    thr = a.thr or max(1.2, 0.15 * float(np.percentile(speed, 95)))

    act = speed >= thr
    segs = runs(act)
    merged = []
    for s in segs:   # 止まりが rest 秒より短ければつなぐ
        if merged and (t[s[0]] - t[merged[-1][1]]) < a.rest:
            merged[-1] = (merged[-1][0], s[1])
        else:
            merged.append(s)
    merged = [s for s in merged if t[s[1]] - t[s[0]] >= a.min]
    if not merged:
        sys.exit(f"動きが見つからない（しきい値 {thr:.2f} 胴/秒・一番速いところ {speed.max():.2f}）")

    items, spans = [], []
    for k, (i0, i1) in enumerate(merged):
        lo = t[merged[k - 1][1]] if k > 0 else t[0]
        hi = t[merged[k + 1][0]] if k + 1 < len(merged) else t[-1]
        st = max(t[i0] - 0.2, (lo + t[i0]) / 2 if k > 0 else t[0])
        en = min(t[i1] + 0.25, (t[i1] + hi) / 2 if k + 1 < len(merged) else t[-1])
        idx = np.where((t >= st) & (t <= en))[0]
        seen = sum(1 for i in idx if sel[i] is not None) / max(1, len(idx))
        gr = grip_ratio[idx]; gr = gr[~np.isnan(gr)]
        two = len(gr) > 0 and float(np.mean(gr < 0.75)) >= 0.6
        grip = a.grip if a.grip != "auto" else ("r_top" if two else "none")
        pk = idx[int(np.argmax(wrist[idx]))]
        top = wrist[pk]
        on = pk
        while on > idx[0] and wrist[on - 1] >= 0.4 * top:
            on -= 1
        off = pk
        while off < idx[-1] and wrist[off + 1] >= 0.4 * top:
            off += 1
        ln = en - st
        ev = [("TrailOn", t[on] - st), ("OnAttackTrigger", t[pk] - st), ("TrailOff", t[off] - st), ("Chain", min(t[off] - st + 0.03, ln - 0.01))]
        events = ", ".join(f"{nm}@{max(0.0, x):.2f}" for nm, x in ev)
        prefab = a.prefab if a.prefab != "auto" else ("THSwordKrom" if grip != "none" else "none")
        name = a.name + chr(97 + k) if k < 26 else f"{a.name}{k}"
        it = {"name": name, "pose": os.path.abspath(a.pose).replace("\\", "/"), "start": round(float(st), 3), "end": round(float(en), 3),
              "track": a.track, "grip": grip, "face": a.face, "prefab": prefab, "events": events,
              "note": f"カメラ・動画から自動で区切った動き（mocap_auto・{os.path.basename(d['src'])} の {st:.2f}〜{en:.2f}秒）"}
        if grip != "none":
            it["fallback"] = "greatsword0"
        items.append(it)
        spans.append((name, st, en, grip, top, t[pk] - st, seen))

    out = os.path.join(os.path.dirname(os.path.abspath(a.spec)), "clips").replace("\\", "/")
    spec = {"bundle": f"everheim_pm_{a.name}.bundle", "out": out, "dest": a.dest.replace("\\", "/"), "items": items}
    json.dump(spec, open(a.spec, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print(f"区切り: 止まり＝速さ {thr:.2f} 胴/秒 未満が {a.rest:.1f}秒（胴の長さ {L:.0f}px）")
    step = max(1, int(round(fps * 0.2)))
    print("速さ（0.2秒ごと・秒:胴/秒）: " + " ".join(f"{t[i]:.1f}:{speed[i:i + step].max():.0f}" for i in range(0, n, step)))
    print(f"{'名前':<12}{'始め':>7}{'終わり':>7}{'長さ':>6} {'握り':<6}{'一番速い':>8}{'当たり':>7}{'映り':>6}")
    for name, st, en, grip, top, hit, seen in spans:
        warn = "  ← 人が映っていないコマが多い" if seen < 0.8 else ""
        print(f"{name:<12}{st:7.2f}{en:7.2f}{en - st:6.2f} {grip:<6}{top:8.1f}{hit:7.2f}{seen:6.0%}{warn}")
    print(f"書いた: {a.spec}")


if __name__ == "__main__":
    main()
