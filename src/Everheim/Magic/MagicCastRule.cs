using System;

namespace Everheim
{
    /// <summary>
    /// 魔法の撃ち方の判断だけ（ゲームの物を触らない。tools/offline_check の値の試験 MagicCastRuleCheck から呼ぶ）。2026-11-30
    /// 作者の言葉:
    ///   「どうやら、スクロールの魔法が無限に打てるみたい。そして、魔法スロットにはめて使用する機能が使えない問題がある。」
    ///   「枚数が減らないのと、消費エイトルが少なすぎてマジで無法。」
    ///   「杖の魔法巻物の魔法どちらも素手で打てる左右両方ね」
    ///   「1枚でいいよ。ただし、1枚のやつを正しく作りこめたやつだけ、単純に五倍の量作れるのも残して」
    /// </summary>
    internal static class MagicCastRule
    {
        /// <summary>枠の魔法を撃てるか: 習得済みで、手が魔法の杖か素手（剣・弓・道具を持っている間は出ない）。</summary>
        public static bool SlotUsable(bool learned, bool staffHeld, bool bareHands)
        {
            return learned && (staffHeld || bareHands);
        }

        /// <summary>枠で撃つための素手か: 手の武器が無く、右手に何も持っていない（ハンマー・鍬は武器ではないが素手でもない）。</summary>
        public static bool SlotBare(bool noWeapon, bool rightHandEmpty)
        {
            return noWeapon && rightHandEmpty;
        }

        /// <summary>本物の巻物を減らさないか: 減らない設定か、その魔法を習得済み。</summary>
        public static bool ScrollKept(bool keepConfig, bool learned)
        {
            return keepConfig || learned;
        }

        /// <summary>1発で減る巻物の枚数。本物の巻物は1枚（keep＝減らない設定なら 0）、習得済みを枠から撃つ（仮の巻物）なら 0。</summary>
        public static int ScrollCost(bool realScroll, bool keep)
        {
            return realScroll && !keep ? 1 : 0;
        }

        /// <summary>1発のエイトルの素の値。巻物を込めて撃つなら巻物の値、それ以外は武器の値。</summary>
        public static float EitrBase(bool carrier, bool haveScroll, float scrollEitr, float weaponEitr)
        {
            return carrier && haveScroll ? scrollEitr : weaponEitr;
        }

        /// <summary>
        /// 巻物のエイトルの素の値に倍率を掛ける（2026-12-06 作者「エイトルの再生がいくらなんでもおかしい」→ 見直し案を「全部のナーフ案採用」）。
        /// 召喚はコストの仕組み（SummonRule）が別にあるので掛けない。fixedValue &gt; 0 ならその値をそのまま使う（巻物ごとの決めた値・倍率は掛けない）。
        /// </summary>
        public static float ScrollBase(float scrollEitr, bool summon, float scale, float fixedValue)
        {
            if (fixedValue > 0f) return fixedValue;
            if (summon || scale <= 0f) return scrollEitr;
            return scrollEitr * scale;
        }

        /// <summary>
        /// 装備・Wisdom・EpicLoot が足すエイトルの回復の補正（GetEquipmentEitrRegenModifier の合計）に上限を掛ける（2026-12-06）。cap &lt; 0 で上限なし。
        /// </summary>
        public static float CapBonus(float bonus, float cap)
        {
            return cap < 0f || bonus <= cap ? bonus : cap;
        }

        /// <summary>スキルで縮めたエイトル（ゲーム本体 Attack.GetAttackEitr と同じ式: スキル 100 で −33%）。</summary>
        public static float Eitr(float basis, float skillFactor)
        {
            return basis <= 0f ? 0f : basis - basis * 0.33f * skillFactor;
        }

        // 攻撃の入力の読み方（ゲーム本体 Player.PlayerAttackInput の分かれ方）
        public const int KindPlain = 0;   // 押した瞬間に撃つ
        public const int KindDraw = 1;    // 押して溜め、離して撃つ（m_bowDraw）
        public const int KindLoop = 2;    // 押している間撃ち続ける（m_loopingAttack）
        public const int KindReload = 3;  // 装填してから撃つ（m_requiresReload）

        public static int Kind(bool bowDraw, bool looping, bool reload)
        {
            if (reload) return KindReload;
            if (bowDraw) return KindDraw;
            return looping ? KindLoop : KindPlain;
        }

        // 入力のこまで、今の武器を何に見せるか
        public const int ShowHeld = 0;    // 手の品のまま
        public const int ShowSpell = 1;   // 撃つ魔法の仮の品
        public const int ShowDraw = 2;    // 撃つ魔法を溜めの攻撃にした写し

        /// <summary>
        /// 枠の魔法は、手が何でも「押して溜め・離して撃つ」（溜めの割合が全部の魔法に掛かる＝ChargeRatio.cs）。
        /// 溜めの杖を持っていれば手の杖の溜めのまま。素手と溜めない杖では、溜めの魔法はその仮の品に、連射・装填・押した瞬間の魔法は溜めの写しに見せる。
        /// heldNeedsScroll: 手の杖は巻物を込める杖で、撃つのは巻物でない魔法（手の杖のままだと、ゲーム本体の StartDraw が巻物を探し、無いと溜められない）。
        /// canDraw: 溜めの写しを作れる（溜めの仕組みが切ってあれば作れない）。bareCharge: 素手で溜める設定（切ってあれば素手は押した瞬間に撃つ）。
        /// </summary>
        public static int SlotShow(bool bare, bool bareCharge, int heldKind, int spellKind, bool canDraw, bool heldNeedsScroll)
        {
            if (!bare && heldKind == KindDraw && !heldNeedsScroll) return ShowHeld;
            if (bare && !bareCharge) return spellKind == KindLoop || spellKind == KindReload ? ShowSpell : ShowHeld;
            if (spellKind == KindDraw) return ShowSpell;
            if (canDraw) return ShowDraw;
            return heldKind == spellKind ? ShowHeld : ShowSpell;
        }

        /// <summary>素手で撃つ動きを手の突き出しに替えるか（弾を撃つ1段の攻撃だけ。連撃・連射・装填は元の動き）。</summary>
        public static bool Thrust(bool bare, bool projectile, bool looping, bool reload, int chainLevels, int randomAnims)
        {
            return bare && projectile && !looping && !reload && chainLevels <= 1 && randomAnims < 2;
        }
    }

    /// <summary>巻物のレシピの判断（1枚と20枚の2つ）。</summary>
    internal static class ScrollRecipeRule
    {
        /// <summary>まとめて作る枚数。Shift の ×5 で 100 枚＝習得ぶん（2026-11-30 作者「20枚一気に作るのを残しておけば…」）。</summary>
        public const int Batch = 20;

        private static int CeilDiv(int a, int b) => a <= 0 ? 0 : (a + b - 1) / b;

        /// <summary>20枚のレシピの材料の数（元のレシピが origAmount 枚で n 個）。</summary>
        public static int BatchCost(int n, int origAmount)
        {
            return CeilDiv(Math.Max(0, n) * Batch, Math.Max(1, origAmount));
        }

        /// <summary>1枚のレシピの材料の数（20枚の20分の1を切り上げ）。</summary>
        public static int OneCost(int n, int origAmount)
        {
            return CeilDiv(BatchCost(n, origAmount), Batch);
        }

        /// <summary>元のレシピを一覧から隠して、20枚のレシピを別に足すか（元がちょうど20枚ならそのまま使う）。</summary>
        public static bool NeedsBatchClone(int origAmount) => origAmount != Batch;
    }
}
