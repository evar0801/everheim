using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 296_PickupFeed（拾いの行）の PoC を画面ごと連写する（`tools/pickup_feed_shot.py`・2026-11-23）。
    /// 技の録画はカメラの絵だけで UI が写らないので、UiShot と同じく描き終わった画面を読む。
    ///
    /// 流れ: 足元に本物の品を落として自動で拾わせる（バニラの拾い→横取りの道を通す）＋ API（PickupFeed.Show）を直に呼ぶ。
    /// 同じ品を続けて拾ったときに数が足されるか・行が積まれるか・数秒で右へ抜けて消えるかを、0.33秒おきの画面で見る。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private IEnumerator PickupFeedShot(string outDir)
        {
            Directory.CreateDirectory(outDir);
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_BEGIN pickupfeed " + outDir);
            Player p = Player.m_localPlayer;
            if (p != null)
            {
                // 録画の待ち位置は宙のことがある（1回目は幽霊を外した途端に落ちて死に、拾えなかった）。神の状態にして地面へ下ろす
                try
                {
                    p.SetGodMode(true);
                    Vector3 pos = p.transform.position;
                    float gy = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(pos) : pos.y;
                    p.transform.position = new Vector3(pos.x, gy + 0.3f, pos.z);
                    Rigidbody rb = p.GetComponent<Rigidbody>();
                    if (rb != null) { rb.position = p.transform.position; rb.velocity = Vector3.zero; }
                    p.SetGhostMode(false);
                }
                catch (Exception) { }
            }
            yield return new WaitForSecondsRealtime(1.5f);   // 着地を待つ
            p = Player.m_localPlayer;
            if (p != null)
            {
                Plugin.Log.LogInfo(T + $"pickupfeed: 立ち位置 {p.transform.position}・死んでいる={p.IsDead()}");
            }
            float step = 1f / 3f;
            int frame = 0;
            // 0.0秒: 木を3回（同じ行に足されるか）・0.7秒: 石・1.4秒: コイン・2.0秒: API で直に・以降は消えていくのを撮る
            string[][] plan =
            {
                new[] { "0.0", "Wood", "5" }, new[] { "0.3", "Wood", "5" }, new[] { "0.6", "Wood", "5" },
                new[] { "0.9", "Stone", "12" }, new[] { "1.2", "Coins", "250" }, new[] { "1.5", "Resin", "3" },
                new[] { "1.8", "api", "" }, new[] { "2.4", "Wood", "7" },
            };
            int next = 0;
            float t0 = Time.unscaledTime;
            float until = 8.5f;
            int dropped = 0, apiCalls = 0;
            while (Time.unscaledTime - t0 < until)
            {
                float el = Time.unscaledTime - t0;
                while (next < plan.Length && el >= float.Parse(plan[next][0], System.Globalization.CultureInfo.InvariantCulture))
                {
                    string[] e = plan[next++];
                    try
                    {
                        if (e[1] == "api")
                        {
                            Sprite icon = null;
                            GameObject fp = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("Flint") : null;
                            if (fp != null) icon = fp.GetComponent<ItemDrop>().m_itemData.GetIcon();
                            PickupFeed.Show("$item_flint", 2, icon);   // ほかのモジュールから呼ぶ形
                            PickupFeed.Show("$item_flint", 1, icon);
                            apiCalls += 2;
                        }
                        else if (DropAtFeet(e[1], int.Parse(e[2]))) dropped++;
                    }
                    catch (Exception ex) { Plugin.Log.LogWarning(T + "pickupfeed: 落とせなかった " + e[1] + ": " + ex.Message); }
                }
                yield return GrabScreen(Path.Combine(outDir, $"pf_{frame:000}.rgb"));
                frame++;
                yield return new WaitForSecondsRealtime(step);
            }
            Plugin.Log.LogInfo(T + $"pickupfeed: 落とした {dropped} 回・API {apiCalls} 回・撮った {frame} 枚・HUD 表示={(Hud.instance != null && Hud.instance.IsVisible())}・行の置き場={(PickupFeed.Hud != null)}");
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_DONE w=" + Screen.width + " h=" + Screen.height + " frames=" + frame);
            _busy = false;
        }

        /// <summary>自分の足元に品を1山落とす（自動で拾われる）。</summary>
        private static bool DropAtFeet(string prefab, int stack)
        {
            Player p = Player.m_localPlayer;
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            if (p == null || pf == null) return false;
            Vector3 pos = p.transform.position + Vector3.up * 0.4f + p.transform.forward * 0.3f;
            GameObject go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.identity);
            ItemDrop d = go.GetComponent<ItemDrop>();
            if (d != null)
            {
                d.SetStack(Mathf.Clamp(stack, 1, d.m_itemData.m_shared.m_maxStackSize));
            }
            return true;
        }
    }
}
