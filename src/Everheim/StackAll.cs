using System;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    // 352_StackAll — 重ねられる品（重ねる数が 2〜998）を、どの mod の品でも Everheim が一番後に 999 にする（2026-11-27）
    //
    // 2026-11-18 作者「一律で999にしよう。ていうか、大体のアイテムこのスタック数にしていいよ。」（V-422）
    // 2026-11-27 作者「スタック数が魔法のやつ少ない。変えられてる。一旦、独自でスタック数変えられているすべてのmod対策をしたい。」
    //
    // 原因（段B・本番プロファイルの Items stacks and weights.txt と配っている yml を突き合わせた）:
    //   999 は ItemStacksItemWeights の yml の一覧（StackSize）で持っていた。一覧は 11/18 の mod 構成から作ったので、
    //   後から足した mod の品（Vikings_Magic の RDM_ の薬・飲み物、MagicPlugin の BMP_ の料理など 118 品）が入っておらず、10 や 20 のままだった。
    //   さらに ItemStacksItemWeights の PatchShared は、持ち物の画面が動くたびに「一覧に無い品は元の値へ戻す」。
    // 直し: 一覧に頼らず、コードで決まりを持つ。品の重ねる数が 2〜998 なら 999 にする（1 の品＝重ねられない物と、999 以上の品は触らない）。
    //   かける場所は ScrollStack と同じ（ObjectDB の読み込み・品が生まれたとき・持ち物へ入れる前・PatchShared の後・魔法 mod の設定が届いた後）に、
    //   10秒ごとの見直し（ObjectDB の全部の品と自分の持ち物）を足した。後から足す mod の品も、手で一覧を作り直さずに効く。
    //   スクロール 9999・コイン 9999 のような 999 より大きい決まりは ScrollStack と yml の側が持つ（ここは下げない）。
    internal static class StackAllConfig
    {
        internal const string Section = "352_StackAll";
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> Max;
        internal static ConfigEntry<float> SweepSec;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true にすると、重ねられる品（重ねる数が 2〜Max-1）を、どの mod の品でも Max にする。重ねられない品（1）と Max 以上の品は触らない。" +
                "ほかの mod が後から重ねる数を戻しても、Everheim がかけ直す。");
            Max = c.Bind(Section, "Max", 9999,
                new ConfigDescription("重ねる数。保存できる上限は 65535。", new AcceptableValueRange<int>(2, 65535)));
            SweepSec = c.Bind(Section, "SweepSec", 10f,
                "ほかの mod が戻した重ねる数を見直す間隔（秒）。0 で見直さない（読み込み・持ち物へ入れるときだけ）。");
        }
    }

    internal static class StackAll
    {
        internal const string Tag = "[Everheim/重ねる数]";

        internal static bool On => StackAllConfig.Enabled != null && StackAllConfig.Enabled.Value;

        /// <summary>Everheim の決まりで上げる重ねる数。上げない品は 0。</summary>
        internal static int WantOf(ItemDrop.ItemData.SharedData s)
        {
            if (s == null || !On) return 0;
            int max = StackAllConfig.Max.Value;
            int cur = s.m_maxStackSize;
            return cur >= 2 && cur < max ? max : 0;
        }

        /// <summary>自分の持ち物の品（読み込みで別の SharedData を持つ物がある）にもかける。</summary>
        internal static int ApplyInventory(Inventory inv)
        {
            if (inv == null) return 0;
            int n = 0;
            foreach (var it in inv.GetAllItems())
            {
                var s = it?.m_shared;
                if (s == null) continue;
                int before = s.m_maxStackSize;
                ScrollStack.Apply(s);
                if (s.m_maxStackSize != before) n++;
            }
            return n;
        }
    }

    internal class StackAllRunner : MonoBehaviour
    {
        private float _next;

        private void Update()
        {
            if (StackAllConfig.SweepSec == null || StackAllConfig.Enabled == null || !StackAllConfig.Enabled.Value) return;
            float sec = StackAllConfig.SweepSec.Value;
            if (sec <= 0f || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Mathf.Max(2f, sec);
            try
            {
                int n = ScrollStack.ApplyAll(ObjectDB.instance, quiet: true);
                if (Player.m_localPlayer != null) n += StackAll.ApplyInventory(Player.m_localPlayer.GetInventory());
                if (n > 0) FirstN.Log("stack_all_sweep", 5, $"{StackAll.Tag} 見直しで {n} 品の重ねる数をかけ直した（ほかの mod が戻していた）");
            }
            catch (Exception e) { FirstN.Log("stack_all_err", 3, $"{StackAll.Tag} 見直しで落ちた: {e.Message}"); }
        }
    }
}
