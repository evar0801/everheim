using System;
using System.Collections.Generic;
using UnityEngine;

namespace Everheim
{
    /// <summary>魔法の属性（属性スキル6つと同じ並び）。2属性の杖は2つ立つ。</summary>
    [Flags]
    public enum MagicElement
    {
        None = 0,
        Fire = 1,
        Frost = 2,
        Lightning = 4,
        Poison = 8,
        Spirit = 16,
        Heal = 32,
    }

    /// <summary>魔法の出どころ。杖の魔法も巻物の魔法も100回で習得（巻物は1発1枚減り、習得後は枠から巻物なしで撃てる）。</summary>
    public enum MagicSpellKind
    {
        Staff = 0,
        Scroll = 1,
    }

    /// <summary>魔法1つぶんの見せる情報（画面が読む。中身は起動のたびに品から作り直す）。</summary>
    public sealed class MagicSpellInfo
    {
        /// <summary>魔法の ID。元の品の prefab 名と同じ（セーブに残る。変えない）。</summary>
        public string Id;
        /// <summary>日本語名（今の言語でローカライズ済み）。</summary>
        public string Name;
        public Sprite Icon;
        public MagicElement Elements;
        /// <summary>元の品の prefab 名（杖か巻物）。</summary>
        public string SourcePrefab;
        public MagicSpellKind Kind;
        /// <summary>段階（草原・黒い森…）。分からなければ「不明」。</summary>
        public string Tier;
        /// <summary>攻撃の魔法（ダメージを持つ）か。</summary>
        public bool IsAttack;
    }

    /// <summary>
    /// 魔法の窓口（画面＝dev/Everheim/MagicUI/ が呼ぶ。設計 docs/design/magic_system.md の 4・5・9〜11・24）。
    ///
    /// 使い方:
    ///   ・一覧の画面: <see cref="Learned"/>（習得済み）か <see cref="All"/>（全部）＋ <see cref="Points"/>（習得点 0〜500）。
    ///   ・ホイール: <see cref="SetActive"/> で「いま撃つ魔法」を選ぶ。null か "" で外す（杖に元から付いている魔法に戻る）。
    ///   ・変わったとき: <see cref="Changed"/>（習得した・選び直した・キャラクターが入った）。習得点が増えただけのときは <see cref="PointsChanged"/>。
    /// どれも本人のキャラクター（Player.m_localPlayer）に対してだけ意味がある。保存先は Player.m_customData（キャラクターのセーブ）。
    /// </summary>
    public static class MagicApi
    {
        /// <summary>習得に要る点（設計の4）。</summary>
        public static float PointsToLearn => MagicConfig.LearnPointsNow;

        /// <summary>習得した・いま撃つ魔法を選び直した・キャラクターが入ったときに呼ばれる。</summary>
        public static event Action Changed;

        /// <summary>習得点が増えたとき（撃つたび）に呼ばれる。引数は魔法の ID。</summary>
        public static event Action<string> PointsChanged;

        /// <summary>知っている魔法の全部（未習得も含む）。品の準備がまだなら空。</summary>
        public static IReadOnlyList<MagicSpellInfo> All() => MagicSpells.All();

        /// <summary>ID から1つ。無ければ null。</summary>
        public static MagicSpellInfo Get(string spellId) => MagicSpells.Get(spellId);

        /// <summary>習得した魔法（段階の順 → 名前の順）。</summary>
        public static IReadOnlyList<MagicSpellInfo> Learned(Player p)
        {
            var list = new List<MagicSpellInfo>();
            if (p == null) return list;
            foreach (MagicSpellInfo s in MagicSpells.All())
                if (MagicBook.IsLearned(p, s.Id)) list.Add(s);
            return list;
        }

        /// <summary>習得点（0〜PointsToLearn）。</summary>
        public static float Points(Player p, string spellId) => MagicBook.Points(p, spellId);

        public static bool IsLearned(Player p, string spellId) => MagicBook.IsLearned(p, spellId);

        /// <summary>
        /// いま撃つ魔法を選ぶ。習得していない ID・知らない ID は false（何も変えない）。null か "" は「外す」で true。
        /// 選んだ魔法は、魔法の杖を持っていれば、どの杖からでも撃てる。
        /// </summary>
        public static bool SetActive(Player p, string spellId)
        {
            if (p == null) return false;
            if (string.IsNullOrEmpty(spellId))
            {
                if (MagicBook.GetActive(p).Length == 0) return true;
                MagicBook.SetActive(p, "");
                RaiseChanged();
                return true;
            }
            if (MagicSpells.Get(spellId) == null || !MagicBook.IsLearned(p, spellId)) return false;
            if (MagicBook.GetActive(p) == spellId) return true;
            MagicBook.SetActive(p, spellId);
            RaiseChanged();
            return true;
        }

        /// <summary>いま選んでいる魔法の ID。選んでいなければ ""。</summary>
        public static string GetActive(Player p) => p == null ? "" : MagicBook.GetActive(p);

        /// <summary>
        /// いま主攻撃を押したら出る魔法（選んだ魔法が撃てるならそれ、そうでなければ手の杖に元から付いている魔法）。
        /// 魔法の杖を持っておらず、素手で枠の魔法を撃てる状態でもなければ null。HUD の表示用。
        /// </summary>
        public static MagicSpellInfo Current(Player p) => MagicCast.Current(p);

        /// <summary>属性スキルのレベル（0〜100）。属性は1つだけ渡す。</summary>
        public static float ElementLevel(Player p, MagicElement element) => MagicElements.Level(p, element);

        /// <summary>属性の日本語名（炎・氷・雷・毒・霊・回復。2属性は「炎・霊」）。None は ""。</summary>
        public static string ElementLabel(MagicElement elements) => MagicElements.Label(elements);

        internal static void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception e) { FirstN.Log("magic_api_changed", 3, $"{MagicConfig.Tag} Changed の受け手で落ちた: {e.Message}"); }
        }

        internal static void RaisePointsChanged(string id)
        {
            try { PointsChanged?.Invoke(id); }
            catch (Exception e) { FirstN.Log("magic_api_points", 3, $"{MagicConfig.Tag} PointsChanged の受け手で落ちた: {e.Message}"); }
        }
    }
}
