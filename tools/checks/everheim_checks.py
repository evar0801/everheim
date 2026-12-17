r"""Everheim 起動ログ自動検査ツール — チェック項目定義（このファイルはデータだけ）。

このファイルは import されるだけで、実行ロジックは持たない
（実行は tools/everheim_check.py 側）。追加の依存は入れない（標準ライブラリ前提）。

## 1件のチェックの形

    {
      "id": "48_spawners_applied",             # 一意なID
      "section": "48_Spawners 湧き場",          # 出力のセクション見出し（この単位でまとめて表示）
      "desc": "湧き場に耐性が当たった",           # チェックの説明（--list でも表示される）
      "kind": "capture_int_min",               # 下の kind 一覧のどれか
      "pattern": r"湧き場を (\d+) 種類ぶん固めた", # 正規表現（re.search / re.findall）
      "expect": 10,                            # kind に応じた期待値
      "why": "0 なら ZNetScene への当たりが外れている",  # FAIL/警告時に出す一言（必須）
    }

## kind 一覧

課題側の指定で最低5つ:
    - present        : pattern が1回以上ヒットすれば PASS
    - absent         : pattern が1回もヒットしなければ PASS
    - capture_equals : pattern の group(1)（既定。"group" キーで変更可）が
                        str(expect) と一致すれば PASS
    - capture_int_min: pattern の group(1) を int にして expect 以上なら PASS
    - count_equals   : pattern の非重複マッチ件数が expect と一致すれば PASS

このツール独自に2つ追加（5つでは表現できないケースがあったため）:
    - info_optional  : 出ないこともある値。出ていなければ SKIP（それが正常）。
                        出ていれば内容を PASS として報告する（Dセクションの除外件数用）。
    - warn_present   : 検出そのものが FAIL ではなく警告のケース。
                        出ていなければ PASS（競合なし）。出ていれば SKIP 扱いで
                        警告として画面に出す（黙って落とさない。FAIL件数には数えない）。

「増やすのは歓迎・減らさない」の指示どおり、最低ラインより多めに入れている。

## 2026-09-13 追記（コーディネーターの指示で3件の期待値を修正）

b07 / b08 / b09 は cfg に古い値が残った状態の値で焼かれていた。コード側の既定値が正であり、
古い cfg のままだと fixture では FAIL になるのが正しい（BepInEx は既存の config ファイルの値を
保持するため、dll だけ新しくしても既定値は反映されない＝ここで検出したい実際のバグ）。
"""

# ------------------------------------------------------------------------
# ワールドに入って初めて出るセクション（2026-09-14 追加）
#
# [!] なぜ要るのか:
#   実機クライアントのログは、作者がメインメニューを見ている段階では
#   ボス・湧き場・設定同期のログを1行も含まない。**まだ実行されていないから**で、
#   異常ではない。しかしそのまま検査すると FAIL が 34 件出て、
#   本当の異常がその中に埋もれる（オオカミ少年になる）。
#   ⇒ ログに「ワールドへ入った印」が無いときは、これらのセクションを SKIP にする。
#
# 印は "Zonesystem Start"（ZoneSystem が起動した ＝ ワールドがロードされた）。
# 専用サーバーは起動すれば必ずここまで来る。クライアントはワールドに入るまで来ない。
# ------------------------------------------------------------------------
INGAME_MARKER = "Zonesystem Start"

INGAME_SECTIONS = (
    "50_Bosses ボス",
    "51_Troll トロル",
    "48_Spawners 湧き場",
    "70_Config 設定の同期",
    "55_Berries ベリー栽培",
    "Z_Status モジュールの起動時状態（0ログ潰し）",
    "90_Compat 他modとの競合",
    "132_Vrykolathas ヴリコラカスの技の型",
    "210_YagluthMoves ヤグルスの単発の技",
    "220_QueenMoves 女王の単発の技",
)

CHECKS = [
    # ------------------------------------------------------------------
    # A. 起動の健全性
    # ------------------------------------------------------------------
    {
        "id": "a01_plugins_to_load",
        "section": "A_Boot 起動の健全性",
        "desc": "BepInEx がロードするプラグイン件数が取れる",
        "kind": "capture_int_min",
        "pattern": r"(\d+)\s+plugins to load",
        "expect": 1,
        "why": "この行が取れないとログのフォーマット自体が変わっている（BepInExのバージョン変化など）",
    },
    {
        "id": "a02_everheim_loaded",
        "section": "A_Boot 起動の健全性",
        "desc": "Everheim 0.1.0 loaded. が出ている",
        "kind": "present",
        "pattern": r"Everheim 0\.1\.0 loaded\.",
        "expect": True,
        "why": "これが出ていない＝Everheim 本体がロードの途中で例外を吐いて落ちている",
    },
    {
        "id": "a03_exc_typeload",
        "section": "A_Boot 起動の健全性",
        "desc": "TypeLoadException が 2 件以下（既知件数から増えていないか）",
        "kind": "count_max",
        "pattern": r"\bTypeLoadException\b",
        "expect": 2,
        "why": "fixture の既知件数は2（MonsterLabZ / SeedBed）。増えたら新しく何かが壊れた",
    },
    {
        "id": "a04_exc_missingmethod",
        "section": "A_Boot 起動の健全性",
        "desc": "MissingMethodException が 3 件以下（既知件数から増えていないか）",
        "kind": "count_max",
        "pattern": r"\bMissingMethodException\b",
        "expect": 3,
        "why": "fixture の既知件数は3（UpgradeWorld由来のConsoleCommandコンストラクタ不一致）。増えたら新規破損",
    },
    {
        "id": "a05_exc_harmony",
        "section": "A_Boot 起動の健全性",
        "desc": "HarmonyException が 4 件以下（1.0 で署名が変わった既知の4件）",
        "kind": "count_max",
        "pattern": r"\bHarmonyException\b",
        "expect": 4,
        "why": ("増えた＝Harmony パッチが新規に衝突している。\n"
                "     [!] 既知の 4 件は 1.0 が署名を変えたせいで当たり先を見失ったもので、**直さないと決めた**（DECISIONS.md [V-102追記6]）:\n"
                "       (1) Blacksmithing.UpdateDurabilityDisplay          -> ItemDrop.ItemData.GetTooltip\n"
                "       (2) Cooking.UpdateFoodDisplay                      -> 同 GetTooltip\n"
                "       (3) DualWielder.ItemDrop_ItemData_GetTooltip_Patch -> 同 GetTooltip\n"
                "       (4) Exploration.MultiplyTreasure                   -> Container.RPC_OpenRespons\n"
                "     この4件を shim で直そうとしたのが「3件版」で、Blacksmithing が IL Compile Error を起こし、"
                "起動そのものが完走しなくなった。**この4件は残すのが正解**"),
    },
    {
        "id": "a06_exc_nullref",
        "section": "A_Boot 起動の健全性",
        "desc": "NullReferenceException が 1 件以下（既知件数から増えていないか）",
        "kind": "count_max",
        "pattern": r"\bNullReferenceException\b",
        "expect": 1,
        "why": "fixture の既知件数は1。増えたら新規のnull参照が起きている",
    },

    # ------------------------------------------------------------------
    # B. 50_Bosses（ボス）
    # ------------------------------------------------------------------
    {
        "id": "b01_elder_slap_added",
        "section": "50_Bosses ボス",
        "desc": "長老に薙ぎ払いが足された",
        "kind": "present",
        "pattern": r"長老に薙ぎ払い.*?を足した: 打\d+",
        "expect": True,
        "why": "出ていない＝長老へのHarmonyパッチ自体が当たっていない",
    },
    {
        "id": "b02_elder_slap_damage",
        "section": "50_Bosses ボス",
        "desc": "長老の薙ぎ払いのダメージが期待値どおり",
        "kind": "capture_equals",
        "pattern": r"長老に薙ぎ払い.*?を足した: 打(\d+)",
        "expect": 90,
        "why": "数値がズレている＝バランス調整用の定数が意図せず変わっている",
    },
    {
        "id": "b03_elder_slap_range",
        "section": "50_Bosses ボス",
        "desc": "長老の薙ぎ払いの射程が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"長老に薙ぎ払い.*?を足した: 打\d+ 射程(\d+)",
        "expect": 5,
        "why": "射程がズレている＝当たり判定の見た目とズレる可能性がある",
    },
    {
        "id": "b04_elder_slap_threshold",
        "section": "50_Bosses ボス",
        "desc": "長老の薙ぎ払いの解禁ライン（体力%）が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"薙ぎ払い.*?体力(\d+)%以下で解禁",
        "expect": 100,
        "why": "解禁ラインがズレている＝発動タイミングの意図が変わっている",
    },
    {
        "id": "b05_elder_summon_added",
        "section": "50_Bosses ボス",
        "desc": "長老に大量召喚が足された",
        "kind": "present",
        "pattern": r"長老に大量召喚を足した(?:（[^）]*）)?: \d+種を",
        "expect": True,
        "why": "出ていない＝長老の召喚パッチが当たっていない",
    },
    {
        "id": "b06_elder_summon_kinds",
        "section": "50_Bosses ボス",
        "desc": "長老の大量召喚：呼ぶ種類数が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"長老に大量召喚を足した(?:（[^）]*）)?: (\d+)種を",
        "expect": 4,
        "why": "種類数がズレている＝召喚テーブルの中身が変わっている",
    },
    {
        "id": "b07_elder_summon_count_range",
        "section": "50_Bosses ボス",
        "desc": "長老の大量召喚：体数レンジが期待値どおり",
        "kind": "capture_equals",
        "pattern": r"長老に大量召喚を足した(?:（[^）]*）)?: \d+種を (\d+〜\d+)体",
        "expect": "8〜14",
        "why": "cfg に古い値が残っていると、ここで落ちる。BepInEx は既存 cfg の値を保持するので、"
               "dll を新しくしても既定値は届かない",
    },
    {
        "id": "b08_elder_summon_cap",
        "section": "50_Bosses ボス",
        "desc": "長老の大量召喚：同時上限が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"同時上限(\d+)",
        "expect": 24,
        "why": "cfg に古い値が残っていると、ここで落ちる。BepInEx は既存 cfg の値を保持するので、"
               "dll を新しくしても既定値は届かない",
    },
    {
        "id": "b09_elder_summon_interval",
        "section": "50_Bosses ボス",
        "desc": "長老の大量召喚：間隔（秒）が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"同時上限\d+）間隔(\d+)s",
        "expect": 9,
        "why": "cfg に古い値が残っていると、ここで落ちる。BepInEx は既存 cfg の値を保持するので、"
               "dll を新しくしても既定値は届かない",
    },
    {
        "id": "b10_elder_summon_threshold",
        "section": "50_Bosses ボス",
        "desc": "長老の大量召喚：解禁ライン（体力%）が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"）間隔\d+s 体力(\d+)%以下で解禁",
        "expect": 50,
        "why": "解禁ラインがズレている＝発動タイミングの意図が変わっている",
    },
    {
        "id": "b11_queen_slap_fix_count",
        "section": "50_Bosses ボス",
        "desc": "女王の薙ぎ払い修正が本体＋Aspectの両方に当たっている（2件）",
        "kind": "count_equals",
        "pattern": r"の薙ぎ払いを直した",
        "expect": 2,
        "why": "2件でない＝SeekerQueen か Aspect_SeekerQueen のどちらかに当たっていない"
               "（片方だけ直すと、直していない側だけ攻撃音が単調なまま残る）",
    },

    # ------------------------------------------------------------------
    # C. 51_Troll（トロル）
    # ------------------------------------------------------------------
    {
        "id": "c01_troll_throw_brake",
        "section": "51_Troll トロル",
        "desc": "Troll（通常）投石の変更後ブレ値が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll/投石 変更後: ブレ=(\S+)",
        "expect": "2/4",
        "why": "ブレ値がズレている＝投石の命中率調整が変わっている",
    },
    {
        "id": "c02_troll_throw_airange",
        "section": "51_Troll トロル",
        "desc": "Troll（通常）投石の変更後AI射程が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll/投石 変更後: ブレ=\S+ 速さ=\S+ AI射程=(\d+)",
        "expect": 50,
        "why": "AI射程がズレている＝トロルが投石を始める距離が変わっている",
    },
    {
        "id": "c03_troll_throw_rensen",
        "section": "51_Troll トロル",
        "desc": "Troll（通常）投石の変更後連投数が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll/投石 変更後:.*?連投=(\d+)",
        "expect": 1,
        "why": "連投数がズレている＝ふつうの投石で何発も飛んでくる（三連投は別の技 c03b に分けた・2026-11-14）",
    },
    {
        "id": "c03b_troll_volley_built",
        "section": "51_Troll トロル",
        "desc": "たまにしか出さない三連投（投石の複製）が作られている",
        "kind": "present",
        "pattern": r"三連投を作った（3発",
        "expect": True,
        "why": "この行が無い＝三連投が出ない（ThrowBursts が 1 か、投石が見つからなかった）",
    },
    {
        "id": "c04_troll_summoned_brake",
        "section": "51_Troll トロル",
        "desc": "Troll_Summoned 投石の変更後ブレ値が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll_Summoned/投石 変更後: ブレ=(\S+)",
        "expect": "2/4",
        "why": "召喚トロルにだけ通常トロルと違う値が入っている＝別経路のパッチ漏れ",
    },
    {
        "id": "c05_troll_summoned_airange",
        "section": "51_Troll トロル",
        "desc": "Troll_Summoned 投石の変更後AI射程が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll_Summoned/投石 変更後: ブレ=\S+ 速さ=\S+ AI射程=(\d+)",
        "expect": 50,
        "why": "召喚トロルにだけ違うAI射程が入っている＝別経路のパッチ漏れ",
    },
    {
        "id": "c06_troll_summoned_rensen",
        "section": "51_Troll トロル",
        "desc": "Troll_Summoned 投石の変更後連投数が期待値どおり",
        "kind": "capture_equals",
        "pattern": r"Troll_Summoned/投石 変更後:.*?連投=(\d+)",
        "expect": 1,
        "why": "召喚トロルにだけ違う連投数が入っている＝別経路のパッチ漏れ",
    },
    {
        "id": "c07_troll_sleeping_dedup_present",
        "section": "51_Troll トロル",
        "desc": "Troll_sleeping の投石は「共有で適用済み・飛ばす」と出ている（二重適用ガードが効いている）",
        "kind": "present",
        "pattern": r"Troll_sleeping: 投石 'troll_throw' は別のトロルと共有で適用済み。飛ばす。",
        "expect": True,
        "why": "この行が出ていないのに Troll_sleeping にも変更後の値が出ていたら、"
               "射程やブレが累積して二重適用される実際に踏んだバグの再発",
    },
    {
        "id": "c08_troll_sleeping_no_duplicate_apply",
        "section": "51_Troll トロル",
        "desc": "Troll_sleeping/投石 変更後 が出ていない（＝二重適用されていない）",
        "kind": "absent",
        "pattern": r"Troll_sleeping/投石 変更後",
        "expect": False,
        "why": "🔴 これが出ていたら二重適用のバグが再発している"
               "（Troll_sleeping は troll_throw を他のトロルと共有しており、飛ばすのが正しい）",
    },
    {
        "id": "c09_troll_attack9_count",
        "section": "51_Troll トロル",
        "desc": "「攻撃 11 種になった」が3体分（Troll / Troll_sleeping / Troll_Summoned）出ている（5種＋畳みかけ4＋突き出し蹴り＋三連投。三連投は 2026-11-14 に別の技へ分けた）",
        "kind": "count_equals",
        "pattern": r"攻撃 11 種になった（素手と丸太を1体にまとめた）",
        "expect": 3,
        "why": "3件でない＝どれかのトロル亜種で素手と丸太の統合パッチが当たっていない",
    },
    {
        "id": "c10_troll_yoritsumekake_count",
        "section": "51_Troll トロル",
        "desc": "「畳みかけを4本作った」が3体分出ている",
        "kind": "count_equals",
        "pattern": r"畳みかけを \d+ 本作った（星 1 以上の個体だけが使う。間隔 x0\.4）",
        "expect": 3,
        "why": "3件でない＝どれかのトロル亜種で畳みかけ攻撃が作られていない",
    },
    {
        "id": "c11_troll_forecast_count",
        "section": "51_Troll トロル",
        "desc": "「先読み 1〜2s → 0.6〜1.6s」が3体分出ている",
        "kind": "count_equals",
        "pattern": r"先読み 1〜2s → 0\.6〜1\.6s",
        "expect": 3,
        "why": "3件でない＝どれかのトロル亜種で先読み短縮パッチが当たっていない",
    },

    # ------------------------------------------------------------------
    # D. 48_Spawners（湧き場）
    # ------------------------------------------------------------------
    {
        "id": "d01_spawners_applied_min10",
        "section": "48_Spawners 湧き場",
        "desc": "湧き場への耐性適用が10種類以上",
        "kind": "capture_int_min",
        "pattern": r"湧き場を (\d+) 種類ぶん固めた",
        "expect": 10,
        "why": "0や少数なら ZNetScene への当たりが外れている（prefab名の変更・登録タイミングのズレ等）",
    },
    {
        "id": "d02_spawners_excluded_report",
        "section": "48_Spawners 湧き場",
        "desc": "除外された湧き場の件数（出ないこともある＝出なければSKIPが正しい）",
        "kind": "info_optional",
        "pattern": r"除外 (\d+) 種",
        "expect": None,
        "why": "ExcludeNames の設定を変えたのに件数が0のまま／想定外の件数なら設定が反映されていない",
    },

    # ------------------------------------------------------------------
    # E. 設定の同期
    # ------------------------------------------------------------------
    {
        "id": "e01_globalkeys_distributed_min50",
        "section": "70_Config 設定の同期",
        "desc": "サーバー設定のGlobalKeys配布が50項目以上",
        "kind": "capture_int_min",
        "pattern": r"サーバー設定を GlobalKeys へ配布した（(\d+) 項目",
        "expect": 50,
        "why": "50を割り込む＝設定項目の一部がGlobalKeysに配布されておらず、クライアント側に同期されない",
    },
    {
        "id": "e02_globalkeys_readback_ok",
        "section": "70_Config 設定の同期",
        "desc": "🔴 配ったサーバー設定を、クライアントと同じ経路で読み戻せた",
        "only": "server",
        "kind": "present",
        "pattern": r"サーバー設定の読み戻し OK（(\d+)/\1 項目）",
        "expect": True,
        "why": ("🔴 e01 は『送った』しか見ていない。2026-09-18 まで形式が壊れていて（everheim_cfg=... が"
                "小文字化・空白区切りのバニラの流儀に合わない）一度も届いていなかったのに、e01 は PASS だった（[V-158]）。"
                "出ていない＝クライアントに設定が届かず、各自の手元の cfg で動いている"),
    },

    # ------------------------------------------------------------------
    # F. 他modとの競合（FAILにしない。ただし黙って落とさない）
    # ------------------------------------------------------------------
    {
        "id": "f01_epicbossfights_conflict_warn",
        "section": "90_Compat 他modとの競合",
        "desc": "EpicBossFights との長老召喚の二重競合警告（入っていたら報告するだけ・FAILにしない）",
        "kind": "warn_present",
        "pattern": r"EpicBossFights（coemt\.EpicBossFights）が入っている。あちらも長老に召喚攻撃を足すので",
        "expect": False,
        "why": "EpicBossFights と Everheim の両方が長老に召喚攻撃を足すため、召喚が二重に走る。"
               "どちらか片方にする（Everheim側なら 50_Bosses.ElderRage = false）",
    },
    {
        "id": "f02_cllc_conflict_warn",
        "section": "90_Compat 他modとの競合",
        "desc": "CLLC (Creature Level and Loot Control) との競合警告（入っていたら報告するだけ・FAILにしない）",
        "kind": "warn_present",
        "pattern": r"CLLC|Creature Level and Loot Control",
        "expect": False,
        "why": "CLLC が同居していると敵の強さ・ドロップ倍率が二重にかかる可能性がある。設定の棲み分けを確認する",
    },
    # ---- 2026-09-13 追加: 敵対レビュー指摘1（0ログのモジュール）と新機能 ----
    {
        "id": "a07_patch_count",
        "section": "A_Boot 起動の健全性",
        "desc": "Harmony パッチが当たった件数（30 以上）",
        "kind": "capture_int_min",
        "pattern": r"Harmony パッチ (\d+) 件",
        "expect": 30,
        "why": "パッチが減っている＝どれかのクラスの型解決に失敗して丸ごと当たっていない",
    },
    {
        "id": "s41_loot_status",
        "section": "Z_Status モジュールの起動時状態（0ログ潰し）",
        "desc": "41_Loot の実効設定が起動時に出ている",
        "kind": "present",
        "pattern": r"41_Loot 有効=",
        "expect": True,
        "why": "出ていない＝ModuleStatus が走っていない（ZNetScene.Awake に届いていない）",
    },
    {
        "id": "s42_treasure_status",
        "section": "Z_Status モジュールの起動時状態（0ログ潰し）",
        "desc": "42_TreasureFloor の実効設定が起動時に出ている",
        "kind": "present",
        "pattern": r"42_TreasureFloor 有効=",
        "expect": True,
        "why": "同上",
    },
    {
        "id": "s44_dungeon_status",
        "section": "Z_Status モジュールの起動時状態（0ログ潰し）",
        "desc": "44_DungeonEnemies の実効設定が起動時に出ている",
        "kind": "present",
        "pattern": r"44_DungeonEnemies 有効=",
        "expect": True,
        "why": "同上",
    },
    {
        "id": "b12_roar_armed",
        "section": "50_Bosses ボス",
        "desc": "長老の咆哮に当たり判定が付いた（54_Roar）",
        "kind": "present",
        "pattern": r"長老の咆哮に当たり判定を付けた",
        "expect": True,
        "why": "出ていない＝gd_king か anim=scream の攻撃が見つからなかった",
    },
    {
        "id": "b13_roar_se",
        "section": "50_Bosses ボス",
        "desc": "咆哮のデバフ（強・弱）が ObjectDB に登録された",
        "kind": "present",
        "pattern": r"咆哮のデバフを登録した",
        "expect": True,
        "why": "出ていない＝ObjectDB.Awake/CopyOtherDB のパッチが当たっていない。SE が引けず当たっても何も起きない",
    },
    {
        "id": "e01_berries",
        "section": "55_Berries ベリー栽培",
        "desc": "ベリーの苗が2種類、耕作鍬に登録された",
        "kind": "capture_int_min",
        "pattern": r"ベリーの苗を (\d+) 種類、耕作鍬に足した",
        "expect": 2,
        "why": "2 未満＝BlueberryBush / RaspberryBush / Blueberries / Raspberry のどれかの prefab 名が違う",
    },
    {
        "id": "b14_roar_se_bound",
        "section": "50_Bosses ボス",
        "desc": "咆哮の強デバフが攻撃に結び付いた（ObjectDB が揃った後の結び直し）",
        "kind": "present",
        "pattern": r"長老の咆哮に強デバフを結び直した",
        "expect": True,
        "why": "出ていない＝ZNetScene.Awake の時点でも CopyOtherDB の後でも SE が引けていない。当たっても強デバフが付かない",
    },
    {
        "id": "b15_highroot",
        "section": "50_Bosses ボス",
        "desc": "長老に「追い上げの根」が足された（60_HighGround / E案）",
        "kind": "present",
        "pattern": "長老に「追い上げの根」を足した",
        "expect": True,
        "why": "出ていない＝gd_king_rootspawn か その飛翔体の SpawnAbility が見つからなかった。高所が安全地帯のまま",
    },
    {
        "id": "b16_spawnroots_probe",
        "section": "50_Bosses ボス",
        "desc": "バニラの spawn_roots の実値が採れている（E案の裏取りの根拠）",
        "kind": "present",
        "pattern": "バニラの spawn_roots:",
        "expect": True,
        "why": "出ていない＝実値を採らずに値を書き換えている。radius=15 という前提が崩れても気づけない",
    },
    {
        "id": "z04_remote_cmds",
        "section": "Z_Status モジュールの起動時状態（0ログ潰し）",
        "desc": "59_Remote のコンソールコマンドが5つ登録された",
        "kind": "capture_int_min",
        "pattern": "コンソールコマンドを([0-9]+)つ足した",
        "expect": 5,
        "why": "5未満＝everheim_threat などの登録に失敗している。連携・脅威度を実機で確かめる手段が無くなる",
    },

    # ------------------------------------------------------------------
    # S. 1.0互換シム（Everheim.Preloader / MethodShims）
    #
    # 🔴 なぜここが要るのか（2026-09-14 に2回壊した）:
    #   1.0 は多くの API の末尾に省略可能引数を足した。pre1.0 向けの mod は
    #   コンパイル済み dll に「呼んだ時点の引数の数」が焼かれているので解決できず、
    #   MissingMethodException を毎フレーム吐く（配備前の実測 113,829 件）。
    #   Preloader が旧形のオーバーロードを IL で足して転送することで消える。
    #
    #   🔴 ただし **足しすぎると壊れる**。実測した相関:
    #       shim 0件 → Steamworks 例外 0
    #       shim 1件 → 0
    #       shim 3件 → 11,494
    #       shim 18件 → 57,505（さらに Harmony が 128 件失敗）
    #   しかも 3件版では InvalidProgramException が 0 件のまま壊れていた。
    #   「静的に正しい」ことと「実機で安全」は別の検査だと分かったので、
    #   実機ログ側にこの5項目を置く。詳細は DECISIONS.md [V-102追記6]。
    # ------------------------------------------------------------------
    {
        "id": "s01_shim_count",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "足したオーバーロードが 1 件（増やすと Steam が壊れる）",
        "kind": "capture_equals",
        "pattern": r"古い形のオーバーロードを足した: (\d+) 件",
        "expect": "1",
        "why": "2件以上＝誰かが Targets を増やした。SteamworksMatchmaking が死んでサーバーリストが取れなくなる（実測）",
    },
    {
        "id": "s02_shim_failed",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "足せなかった対象が 0 件",
        "kind": "capture_equals",
        "pattern": r"古い形のオーバーロードを足した: \d+ 件 / もともと在った: \d+ 件 / 足せなかった: (\d+) 件",
        "expect": "0",
        "why": "0 でない＝転送先の解決に失敗している。該当 mod は MissingMethodException を出し続ける",
    },
    {
        "id": "s03_missingmethod",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "MissingMethodException が 3 件以下（配備前は 113,829 件）",
        "kind": "count_max",
        "pattern": r"MissingMethodException",
        "expect": 3,
        "why": ("増えている＝1.0 で引数が増えた API を pre1.0 の形で呼ぶ mod が新たに入った。"
                "毎フレーム出るとログが数十MBに膨らみ起動が数十秒延びる。"
                "🔴 残り 3 件は UpgradeWorld の ConsoleCommand..ctor で、"
                "1.0 が引数を末尾でなく途中（9番目）に挿しているため現行の shim 設計では直せない（DECISIONS.md [V-102追記2]）"),
    },
    {
        "id": "s04_steamworks_nre",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "🔴 SteamworksMatchmaking が例外を吐いていない",
        "only": "client",
        "kind": "absent",
        "pattern": r"SteamworksMatchmaking",
        "expect": True,
        "why": ("🔴 出ると Steam のサーバーリストが取得できず、友人の部屋に入れない（実測 shim 3件版で 53,192 件）。"
                "🔴🔴 ただし **検証サーバー（valheim_server.exe）では壊れていても 0 件のまま**＝ここは常に PASS する。"
                "クライアント側だけの症状なので、この項目を根拠に「安全だ」と言ってはいけない。"
                "サーバー側で同じ壊れを捕まえるのは s05（IL Compile Error）と s09（起動の完走）"),
    },
    {
        "id": "s05_il_compile_error",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "Harmony の IL Compile Error が出ていない",
        "kind": "absent",
        "pattern": r"IL Compile Error",
        "expect": True,
        "why": "出ている＝shim を足した結果 Harmony がパッチを焼けなくなっている（18件版で 72 件発生）",
    },
    {
        "id": "s06_ambiguous_match",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "Harmony の Ambiguous match が出ていない",
        "kind": "absent",
        "pattern": r"[Aa]mbiguous match",
        "expect": True,
        "why": "出ている＝オーバーロードを足したせいで [HarmonyPatch(typeof(X),\"Name\")] の候補が 2 つになった（18件版で 56 件発生）",
    },
    {
        "id": "s07_invalid_program",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "InvalidProgramException が出ていない",
        "kind": "absent",
        "pattern": r"InvalidProgramException",
        "expect": True,
        "why": "出ている＝IL が壊れている。🔴 ただしこれが 0 でも壊れていることがある（3件版の実例）。s04 と必ずセットで見る",
    },
    {
        "id": "s08_timing_installed",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "読み込み時間の計測器が入った",
        "kind": "present",
        "pattern": r"読み込み時間の計測を開始した",
        "expect": True,
        "why": "出ていない＝LoadTiming が Logger.Listeners に入れなかった。どの mod が遅いかを測る手段が無くなる",
    },
    {
        "id": "s09_boot_completed",
        "section": "S_Shim 1.0互換シム（Preloader）",
        "desc": "🔴 起動が完走した（ワールドのロードまで到達）",
        "only": "server",
        "kind": "present",
        "pattern": r"Loading: Done\. Total seconds",
        # 🔴 保存済みのワールド（save number 1 以上）を読んだログでは上の行が出ない（新規生成の完了の行なので）。
        #    本番サーバーも、-KeepAlive で保存された複製もこちらになる。その場合は SKIP にせず、
        #    ZNet.LoadWorld の行より後に下の行が出たかで判定する（everheim_check.py の run()・[V-187] のレビュー指摘の直し）。
        #    実物: 本番 09-15 / 09-24 / 09-25 のログで LoadWorld の約2秒後に出て、新規生成の複製でも
        #    'Loading: Done. Total seconds' の直前に出ている。
        "pattern_existing_world": r"Opened Steam server",
        "expect": True,
        "why": ("🔴 出ていない＝どこかで起動が止まっている。検証サーバーで最も強い判定。"
                "実測: shim 1件版は 164.8 秒で到達、壊れた 3件版は 300 秒でも到達しなかった（2026-09-14）。"
                "🔴 'Loading: Done, Total time' は起動直後の別の行なので、'. Total seconds' まで見ること。"
                "保存済みのワールドでは 'ZNet.LoadWorld' より後の 'Opened Steam server' を見る"),
    },
    # ------------------------------------------------------------------
    # 63_DeathPenalty 死亡ペナルティ（2026-09-15・作者の指示で実装）
    #   「死んだ全スキル-1」と「バニラの10分間のデスペナ免除タイムをなくす」。
    #   バニラは Skills::OnDeath → LowerAllSkills(割合) で、
    #   Player::HardDeath() が false のときは丸ごと飛ばす（＝猶予時間）。
    # ------------------------------------------------------------------
    {
        "id": "dp01_bound",
        "section": "63_DeathPenalty 死亡ペナルティ",
        "desc": "63_DeathPenalty の実効設定が起動時に出ている",
        "kind": "present",
        "pattern": r"63_DeathPenalty: ",
        "expect": True,
        "why": "出ていない＝モジュールが Bind されていない（Plugin.cs の登録漏れ）",
    },
    {
        "id": "dp02_levels",
        "section": "63_DeathPenalty 死亡ペナルティ",
        "desc": "死亡で下がるレベル数が 1",
        "kind": "capture_equals",
        "pattern": r"63_DeathPenalty: \S+ / 死亡で全スキル -(\S+) /",
        "expect": "1",
        "why": "作者の指示は「死んだ全スキル -1」。値が違う＝cfg が書き換わっている",
    },
    {
        "id": "dp03_nograce",
        "section": "63_DeathPenalty 死亡ペナルティ",
        "desc": "10分の免除を無くす設定が有効",
        "kind": "capture_equals",
        "pattern": r"10分の免除を無くす: (\S+)",
        "expect": "はい",
        "why": "「いいえ」＝前回の死から約10分は何度死んでもスキルが1も減らない（バニラのまま）",
    },
    {
        "id": "dp04_no_conflict",
        "section": "63_DeathPenalty 死亡ペナルティ",
        "desc": "SkillProtection と同時に有効になっていない",
        "kind": "absent",
        "pattern": r"63_DeathPenalty と SkillProtection が\*\*両方\*\*有効",
        "expect": True,
        "why": ("出ている＝方針が正反対の2つが同時に動いている。"
                "SkillProtection は「死んでも減らさない」、63_DeathPenalty は「死ぬたび -1」。"
                "meadows_design.md §1 で SkillProtection は退役と決めてあるので、Enabled = false にする"),
    },
    # ------------------------------------------------------------------
    # 71_MaxQualityLock 最大品質縛り（2026-09-22・[V-177]）
    #   装備を素材に使うレシピでは、最大品質（Q4 など）のものだけを数え、消す。
    #   🔴 CraftFromContainers が同じ2メソッドを触るので、その同居状態まで見る。
    # ------------------------------------------------------------------
    {
        "id": "mq01_bound",
        "section": "71_MaxQualityLock 最大品質縛り",
        "desc": "71_MaxQualityLock の実効設定が起動時に出ている",
        "kind": "present",
        "pattern": r"71_MaxQualityLock 有効=",
        "expect": True,
        "why": "出ていない＝モジュールが Bind されていない（Plugin.cs の登録漏れ）",
    },
    {
        "id": "mq02_active",
        "section": "71_MaxQualityLock 最大品質縛り",
        "desc": "🔴 縛りが実際に働く状態になっている",
        "kind": "capture_equals",
        "pattern": r"71_MaxQualityLock 有効=(\S+) ",
        "expect": "True",
        "why": ("False＝縛りが黙っている。原因は2つ — cfg が Enabled=false か、"
                "CraftFromContainers が居るのに GetNearbyContainers を取れず fail-open で止まったか。"
                "後者なら箱経由で縛りが素通りするので、CFC の版を確認する"),
    },
    {
        "id": "mq03_cfc",
        "section": "71_MaxQualityLock 最大品質縛り",
        "desc": "🔴 CraftFromContainers の箱まで縛れている",
        "kind": "absent",
        "pattern": r"同居だが箱を取れず縛りを停止",
        "expect": True,
        "why": ("出ている＝箱に入れた下位品質の装備がそのまま素材に使える（縛りの穴）。"
                "CFC は HaveRequirementItems を品質無視で true にし、ConsumeResources では "
                "Inventory.RemoveItem を通さず m_stack を直接削るので、箱を見ないと縛りは成立しない"),
    },
    {
        "id": "mq04_targets",
        "section": "71_MaxQualityLock 最大品質縛り",
        "desc": "対象になりうる品が1件以上ある",
        "kind": "capture_int_min",
        "pattern": r"対象になりうる品 (\d+) 件",
        "expect": 1,
        "why": "0件＝ObjectDB を読めていない。縛りは何にも掛からない",
    },
    {
        "id": "mq05_no_exception",
        "section": "71_MaxQualityLock 最大品質縛り",
        "desc": "最大品質縛りが例外を吐いていない",
        "kind": "absent",
        "pattern": r"\[Everheim/最大品質縛り\] .* で例外",
        "expect": True,
        "why": "例外＝判定か消費のどこかが落ちている。落ちた側はバニラの挙動へ抜けるので縛りが効かない",
    },

    # ------------------------------------------------------------------
    # T13. 山の武器（[V-134][V-136][V-137]・GearTweaks.cs）
    #   ObjectDB.Awake の時点で出るので、メインメニューのログでも判定できる。
    # ------------------------------------------------------------------
    {
        "id": "t13_crystal_axe_cost",
        "section": "70_GearTweaks 山の武器",
        "desc": "クリスタルの戦斧の強化コストが クリスタル 100/200/400・銀 25/50/100（バニラの GetAmount が返した値）",
        "kind": "present",
        "pattern": r"クリスタルの戦斧 強化 クリスタル 100/200/400・銀 25/50/100",
        "expect": True,
        "why": ("出ていない＝レシピ BattleaxeCrystal が見つからないか、Q4 の係数が 4 ではない"
                "（別の数字が出ていれば GetAmount の式が変わった。[V-136]）"),
    },
    {
        "id": "t13_sven_set_size",
        "section": "70_GearTweaks 山の武器",
        "desc": "スヴェンの兜・胸甲・腰甲が同じセットで、3部位そろえて効果が出る（[V-169] #17・[V-303]）",
        "kind": "present",
        "pattern": r"スヴェン 3部位でセット効果（.+） 3部位",
        "expect": True,
        "why": "出ていない＝兜 sven にセット効果が無い（southsil の更新）か、svenchest / svenlegs が ObjectDB に無い",
    },
    {
        "id": "t13_attack_speed_table",
        "section": "70_GearTweaks 山の武器",
        "desc": "攻撃速度の対象が ×1.30 7本・×1.20 9本・×1.10 2本・×0.90 3本 そろっている",
        "kind": "present",
        # ×1.10 2本 = 霧の地④ W5 のフルゴール（[V-198]）・ドヴェルグの戦槌（[V-200]）。2026-09-26 に足した
        "pattern": r"攻撃速度 ×1\.30 7本・×1\.20 9本・×1\.10 2本・×0\.90 3本",
        "expect": True,
        "why": "本数が違う＝その武器の prefab が ObjectDB に無い（mod の抜け・改名）。同じ行の「見つからない」に名前が出る",
    },
    {
        "id": "t13_attack_speed_patched",
        "section": "70_GearTweaks 山の武器",
        "desc": "攻撃速度のパッチ4本（Attack.Start/Stop/Abort・CharacterAnimEvent.Speed）が当たっている",
        "kind": "present",
        "pattern": r"Harmony パッチ \d+ 件: (?=.*\bAttack\.Start\b)(?=.*\bAttack\.Stop\b)(?=.*\bAttack\.Abort\b)(?=.*\bCharacterAnimEvent\.Speed\b)",
        "expect": True,
        "why": "欠けている＝1.0 の署名変更などで当たり先を見失った。係数が掛からないか、戻らない",
    },
    {
        "id": "t13_attack_speed_no_exception",
        "section": "70_GearTweaks 山の武器",
        "desc": "攻撃速度のパッチが例外を吐いていない",
        "kind": "absent",
        "pattern": r"\[Everheim/装備調整\] (Attack\.(Start|Stop|Abort)|CharacterAnimEvent\.Speed) で例外",
        "expect": True,
        "why": "例外＝その箇所は素通り（等倍）になる。Stop/Abort が落ちると戻しはバニラの CustomFixedUpdate 頼みになる",
    },
    {
        "id": "t13_attack_speed_used",
        "section": "70_GearTweaks 山の武器",
        "desc": "（ワールド内）対象武器で攻撃したとき係数が掛かった記録",
        "kind": "info_optional",
        "pattern": r"攻撃速度を掛けた（初回のみ記録）: (\S+ ×[\d.]+)",
        "expect": None,
        "why": "対象武器で1回振るまで出ない（出ないのは正常）",
    },

    # ------------------------------------------------------------------
    # T14. 沼のミニボス（[V-165追記] #22・BossGate.cs の 68_MiniBoss）
    #   設定の1行はプラグインの Awake で出るので、メインメニューのログでも判定できる。
    #   「出した」「品を入れた」はワールドで祭壇に近づく／捧げるまで出ない（info_optional）。
    # ------------------------------------------------------------------
    {
        "id": "t14_miniboss_config",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "68_MiniBoss が ON・対象 BossVrykolathas_TW・再召喚の品 TrophyWraith×3 で読み込まれた",
        "kind": "present",
        "pattern": r"68_MiniBoss: 有効=ON 最初から居る 対象=BossVrykolathas_TW 範囲=[\d.]+m／再召喚の品=TrophyWraith×3",
        "expect": True,
        "why": ("出ていない＝ OFF か、cfg に古い値が残っている（再召喚の品は [V-165追記] #22 の「死霊のトロフィー1個」を、"
                "2026-10-30 作者「再召喚を重くし」で3個にした）。別の値が出ていれば evar.everheim.cfg の [68_MiniBoss] を見る"),
    },
    {
        "id": "t14_miniboss_patched",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "パッチ4本（OfferingBowl.Start/UseItem・MonsterAI.Awake・CharacterDrop.GenerateDropList）が当たっている",
        "kind": "present",
        "pattern": r"Harmony パッチ \d+ 件: (?=.*\bOfferingBowl\.Start\b)(?=.*\bOfferingBowl\.UseItem\b)(?=.*\bMonsterAI\.Awake\b)(?=.*\bCharacterDrop\.GenerateDropList\b)",
        "expect": True,
        "why": "欠けている＝1.0 の署名変更などで当たり先を見失った。欠けた箇所により、出ない／品が変わらない／起きる／全部落とす",
    },
    {
        "id": "t14_miniboss_no_exception",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "最初から居る・再召喚の品の処理が例外を吐いていない",
        "kind": "absent",
        "pattern": r"\[Everheim/BossGate\] (最初から居る の判定|OfferingBowl\.UseItem )で例外",
        "expect": True,
        "why": "例外＝その祭壇では何もせずバニラ（Monstrum）の挙動へ抜ける。private の GetSpawnPosition / m_nview の名前が変わった疑い",
    },
    {
        "id": "t14_miniboss_no_ai",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "最初から居る個体に MonsterAI が無い（待機にできない）記録が無い",
        "kind": "absent",
        "pattern": r"最初から居る: .* に MonsterAI が無いので待機にできない",
        "expect": True,
        "why": "出ている＝ボスは出たが近づくと起きて襲ってくる（安全版の「攻撃されるまで待機」が成立していない）",
    },
    {
        "id": "t14_miniboss_spawned",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "（ワールド内）祭壇に近づいて最初から居る個体を出した記録",
        "kind": "info_optional",
        "pattern": r"最初から居る: (\S+) を祭壇の近くに出した",
        "expect": None,
        "why": "印の無い沼の祭壇へ近づくまで出ない（出ないのは正常）",
    },
    {
        "id": "t14_miniboss_offering",
        "section": "68_MiniBoss 沼のミニボス",
        "desc": "（ワールド内）祭壇で捧げたとき再召喚の品を入れた記録",
        "kind": "info_optional",
        "pattern": r"再召喚の品を (\S+×\d+) にした",
        "expect": None,
        "why": "沼の祭壇で品を使うまで出ない（出ないのは正常）",
    },

    # ------------------------------------------------------------------
    # T15. 沼のミニボス ヴリコラカスの技の型（SwampVrykolathas.cs の 132_Vrykolathas・2026-10-30）
    #   組み立ては ZNetScene.Awake の最後なので、ワールドに入るまで出ない（INGAME_SECTIONS に載せた）。
    # ------------------------------------------------------------------
    {
        "id": "t15_vryk_built",
        "section": "132_Vrykolathas ヴリコラカスの技の型",
        "desc": "4つの技（急降下の刈り・冥府の手招き・氷の三連・冥府の呼び声）を組み立てた",
        "kind": "present",
        "pattern": r"\[Everheim/ヴリコラカス\] 組み立てた: 急降下の刈り（右の平手.*冥府の手招き（呼び寄せの動き.*氷の三連（詠唱.*冥府の呼び声（バニラの召喚の複製",
        "expect": True,
        "why": "出ていない＝ 132_Vrykolathas が OFF か、BossVrykolathas_TW が無い（Monstrum が入っていない）か、元にするバニラの技が見つからなかった",
    },
    {
        "id": "t15_vryk_not_failed",
        "section": "132_Vrykolathas ヴリコラカスの技の型",
        "desc": "元にする技が欠けた・作れなかった技が無い",
        "kind": "absent",
        "pattern": r"\[Everheim/ヴリコラカス\] (🔴 元にするバニラの技が無い|組み立てた: .*作れなかった)",
        "expect": True,
        "why": "出ている＝ Monstrum の版が変わり、平手・詠唱・召喚のどれかの名前が変わった疑い。その技は足されない",
    },
    {
        "id": "t15_vryk_chain_se",
        "section": "132_Vrykolathas ヴリコラカスの技の型",
        "desc": "冥府の手招きの弱体（冥府の鎖）が ObjectDB に登録された",
        "kind": "present",
        "pattern": r"\[Everheim/ヴリコラカス\] 弱体を登録した: 冥府の鎖",
        "expect": True,
        "why": "出ていない＝ ObjectDB.Awake/CopyOtherDB のパッチが当たっていない。引き寄せは効くが足が鈍らない",
    },
    {
        "id": "t15_vryk_no_exception",
        "section": "132_Vrykolathas ヴリコラカスの技の型",
        "desc": "組み立て・滑り込み・手招き・門・印の処理が例外を吐いていない",
        "kind": "absent",
        "pattern": r"\[Everheim/ヴリコラカス\] .*(で例外|で落ちた)",
        "expect": True,
        "why": "出ている＝その処理は素通りになる（例: 滑り込みが落ちると急降下の刈りは遠くで空を切る）。最初の1行の中身を見る",
    },
    {
        "id": "t15_vryk_beckon_used",
        "section": "132_Vrykolathas ヴリコラカスの技の型",
        "desc": "（ワールド内）冥府の手招きで引き寄せた記録",
        "kind": "info_optional",
        "pattern": r"冥府の手招き（招く瞬間）: 扇（[^）]*）の (\d+) 人",
        "expect": None,
        "why": "ヴリコラカスの体力が5割を切り、連携で手招きを撃つまで出ない（出ないのは正常）",
    },
    # ------------------------------------------------------------------------
    # T17. ヤグルスの単発の技（BossYagluthMoves.cs の 210_YagluthMoves・YagluthRoar.cs・ボスの技の第2波 2026-11-10）
    # ------------------------------------------------------------------------
    {
        "id": "t16_yag_moves_built",
        "section": "210_YagluthMoves ヤグルスの単発の技",
        "desc": "ヤグルスに3本（星墜とし・地走り・焔の環）を足した",
        "kind": "present",
        "pattern": r"\[Everheim/ヤグルス\] 技を足した: GoblinKing:星墜とし（.*GoblinKing:地走り（.*GoblinKing:焔の環（",
        "expect": True,
        "why": "出ていない＝ 210_YagluthMoves が OFF か、GoblinKing の攻撃（動き cast1・beam・nova）が見つからなかった",
    },
    {
        "id": "t16_yag_moves_no_warn",
        "section": "210_YagluthMoves ヤグルスの単発の技",
        "desc": "ヤグルスの技の組み立て・速さ・地走りの向きで警告・例外が出ていない",
        "kind": "absent",
        "pattern": r"\[Everheim/ヤグルス\] .*(作れない|例外|見つからない)",
        "expect": False,
        "why": "出ていたら、どれかの技が足されていないか、技の間の処理が落ちている",
    },
    {
        "id": "t16_yag_roar_single",
        "section": "210_YagluthMoves ヤグルスの単発の技",
        "desc": "咆哮は「合図の1回の後は単発の技・連携は無し」で作られた（R9）",
        "kind": "present",
        "pattern": r"ヤグルスの咆哮を作った.*合図の1回の後は単発の技・連携は無し",
        "expect": True,
        "why": "出ていない＝ YagluthRoar.cs が古い（連携の中だけの咆哮）か、97_Yagluth が OFF",
    },
    {
        "id": "t16_yag_no_combo_set",
        "section": "210_YagluthMoves ヤグルスの単発の技",
        "desc": "ヤグルスの連携のセットが始まっていない（R9・段階の合図の1回は連携ではない）",
        "kind": "absent",
        "pattern": r"\[Everheim/combo\] GoblinKing[^:]*: .*セットを開始",
        "expect": False,
        "why": "出ていたら、YagluthRoar.Profile.Sets が cfg の Set1〜3 を読んでいる（R9 の直しが外れた）",
    },
    # ------------------------------------------------------------------
    # T16. 女王の単発の技（BossQueenMoves.cs の 220_QueenMoves・ボスの技の第2波・2026-11-10）
    #   組み立ては ZNetScene.Awake の最後なので、ワールドに入るまで出ない（INGAME_SECTIONS に載せた）。
    # ------------------------------------------------------------------
    {
        "id": "t16_queen_built",
        "section": "220_QueenMoves 女王の単発の技",
        "desc": "女王（本体と Aspect 版）に乱れ斬りと返し斬りを組み立てた",
        "kind": "present",
        "pattern": r"\[Everheim/女王\] 組み立てた: SeekerQueen:乱れ斬り / SeekerQueen:返し斬り / Aspect_SeekerQueen:乱れ斬り / Aspect_SeekerQueen:返し斬り",
        "expect": True,
        "why": "出ていない＝ 220_QueenMoves が OFF か、女王の薙ぎ払い（attack_slash / attack_slash1）が見つからなかった",
    },
    {
        "id": "t16_queen_no_state_missing",
        "section": "220_QueenMoves 女王の単発の技",
        "desc": "鳴らす Combo のステートが無い、という記録が無い",
        "kind": "absent",
        "pattern": r"\[Everheim/女王\] ステート '[^']+' が無い",
        "expect": True,
        "why": "出ている＝ゲームの更新で SeekerQueen_animator のステート名が変わった。乱れ斬り・返し斬りはふつうの薙ぎ払いで代わりに出る",
    },
    {
        "id": "t16_queen_no_exception",
        "section": "220_QueenMoves 女王の単発の技",
        "desc": "組み立て・トリガー・InAttack・速さの処理が例外を吐いていない",
        "kind": "absent",
        "pattern": r"\[Everheim/女王\] .*で例外",
        "expect": True,
        "why": "出ている＝その処理は素通りになる（例: トリガーで落ちると技が鳴らない）。最初の1行の中身を見る",
    },
    {
        "id": "u01_shield_deflect_replaced",
        "section": "93_Shields 盾の吹っ飛びとシールドバッシュ",
        "desc": "受けで敵を押し返す力（GetDeflectionForce）を1か所だけ置き換えた",
        "kind": "present",
        "pattern": r"\[Everheim/盾\] BlockAttack の敵の押し返し（GetDeflectionForce）を置き換えた（1 か所）",
        "expect": True,
        "why": "出ていない＝ゲームの更新か別の mod で BlockAttack の形が変わり、受けるたびに敵が吹っ飛ぶバニラのまま",
    },
    {
        "id": "u02_shield_push_settings",
        "section": "93_Shields 盾の吹っ飛びとシールドバッシュ",
        "desc": "パリィと大盾で吹っ飛ばない・受けで敵を押し返さない・シールドバッシュ有効、が起動ログに出ている",
        "kind": "present",
        "pattern": r"\[Everheim/盾\] 吹っ飛び: パリィで吹っ飛ばない=True 大盾で吹っ飛ばない=True 受けで敵を押し返す=False（置き換え 1 か所） シールドバッシュ=True",
        "expect": True,
        "why": "出ていない＝ 93_Shields の設定が既定（2026-11-14 作者）と違うか、置き換えが外れた",
    },
    {
        "id": "u03_shield_bash_no_error",
        "section": "93_Shields 盾の吹っ飛びとシールドバッシュ",
        "desc": "シールドバッシュの処理が失敗を記録していない",
        "kind": "absent",
        "pattern": r"\[Everheim/盾の押し出し\] .*失敗",
        "expect": True,
        "why": "出ている＝押し出しが出ない・押す力が戻らない、のどちらか。最初の1行の中身を見る",
    },
    {
        "id": "u04_kabutowari_settings",
        "section": "105_KabutoWari 戦斧の兜割",
        "desc": "兜割が有効で、斧のスキル 20 で開く設定が起動ログに出ている",
        "kind": "present",
        "pattern": r"\[Everheim/兜割\] 設定 有効=True 開くレベル=20 ",
        "expect": True,
        "why": "出ていない＝ 105_KabutoWari が OFF か開くレベルが既定（2026-11-14・武器の技は 20 ごと）と違う",
    },
    {
        "id": "u05_kabutowari_no_error",
        "section": "105_KabutoWari 戦斧の兜割",
        "desc": "兜割の処理が失敗を記録していない",
        "kind": "absent",
        "pattern": r"\[Everheim/兜割\] .*失敗",
        "expect": True,
        "why": "出ている＝兜割が出ず、空中ではバニラのふつうの攻撃になる。最初の1行の中身を見る",
    },
    {
        "id": "u06_player_motion_loaded",
        "section": "106_PlayerMotions プレイヤーの自作の動き",
        "desc": "プレイヤーの自作の動き（dll の中の bundle）を読めた。画面の無いサーバーでは読まずに飛ばしたと出る",
        "kind": "present",
        "pattern": r"\[Everheim/動き\] (プレイヤーの動きを [1-9]\d* 本読んだ（読めなかった 0 本）|画面の無いサーバーなので読まない)",
        "expect": True,
        "why": "出ていない＝ 106_PlayerMotions が OFF か、bundle・.pmotion が dll に入っていない／開けない。兜割は戦斧の1撃目の動きで出る",
    },
    {
        "id": "u07_player_motion_no_error",
        "section": "106_PlayerMotions プレイヤーの自作の動き",
        "desc": "プレイヤーの自作の動きの読み込み・再生が失敗を記録していない",
        "kind": "absent",
        "pattern": r"\[Everheim/動き\] .*(落ちた|開けなかった|が無い|鳴らせないので)",
        "expect": True,
        "why": "出ている＝自作の動きが鳴らず、代わりの合図（戦斧の1撃目）か何も鳴らない。最初の1行の中身を見る",
    },
]
